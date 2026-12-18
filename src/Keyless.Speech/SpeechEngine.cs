using System.Text;
using Keyless.Core;
using SherpaOnnx;

namespace Keyless.Speech;

public sealed record Transcript(string Raw, string Punctuated, bool FellBack = false);

/// <summary>One warmed model per application. Only the audio worker may use the native objects.</summary>
public sealed partial class SpeechEngine : IDisposable
{
    public const int SampleRate = 16_000;
    public const int FrameSamples = 512;
    private const int MaxContinuousFrames = 18 * SampleRate / FrameSamples;
    private readonly OfflineRecognizer _recognizer;
    private readonly VoiceActivityDetector _vad;
    private int _busy;
    private readonly string _modelDirectory;
    private readonly LocalInference? _local;
    private OfflinePunctuation? _punctuation;
    public bool PunctuationUnavailable { get; private set; }
    public bool Enhanced { get; }
    // The single-consumer gate protects the ring across calls, including cancellation.
    private readonly AudioWindow _history = new(22 * SampleRate);

    public SpeechEngine(string modelDirectory, int threads = 0, string language = "zh", bool usePrecision = true)
    {
        _modelDirectory = modelDirectory;
        ModelFiles.VerifyRecognizer(modelDirectory);
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = 80;
        var enhanced = Path.Combine(modelDirectory, "funasr");
        Enhanced = Directory.Exists(enhanced);
        if (Enhanced)
        {
            ref var nano = ref config.ModelConfig.FunAsrNano;
            nano.EncoderAdaptor = Path.Combine(enhanced, "encoder_adaptor.int8.onnx");
            nano.LLM = Path.Combine(enhanced, "llm.int8.onnx");
            nano.Embedding = Path.Combine(enhanced, "embedding.int8.onnx");
            nano.Tokenizer = Path.Combine(enhanced, "Qwen3-0.6B");
            nano.Language = language == "zh" ? "中文" : "";
            nano.Itn = 1;
            nano.MaxNewTokens = 192;
        }
        else
        {
            config.ModelConfig.SenseVoice.Model = Path.Combine(modelDirectory, "model.int8.onnx");
            config.ModelConfig.SenseVoice.Language = language;
            config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
            config.ModelConfig.Tokens = Path.Combine(modelDirectory, "tokens.txt");
        }
        // Leave a third of logical CPUs for the foreground app. More than eight workers
        // showed little benefit on this model and can increase scheduling overhead.
        config.ModelConfig.NumThreads = threads > 0 ? threads : Math.Clamp(Environment.ProcessorCount * 2 / 3, 1, 8);
        config.ModelConfig.Provider = "cpu";
        _recognizer = new OfflineRecognizer(config);

        var vadConfig = new VadModelConfig();
        vadConfig.SileroVad.Model = Path.Combine(modelDirectory, "silero_vad.onnx");
        vadConfig.SileroVad.Threshold = .32f;
        // Do not split short pauses inside a bilingual phrase. Releasing the
        // shortcut flushes immediately, without waiting out this interval.
        vadConfig.SileroVad.MinSilenceDuration = .75f;
        vadConfig.SileroVad.MinSpeechDuration = .08f;
        vadConfig.SileroVad.MaxSpeechDuration = 12f;
        vadConfig.SileroVad.WindowSize = FrameSamples;
        try { _vad = new VoiceActivityDetector(vadConfig, 30); }
        catch
        {
            _recognizer.Dispose();
            throw;
        }
        if (usePrecision)
        {
            _local = new LocalInference(Path.Combine(modelDirectory, "precision"));
            _local.PrepareAsync().GetAwaiter().GetResult();
        }
    }

    // Most short utterances already have punctuation. Load the optional network
    // only on the audio worker when there is an eligible sentence to repair.
    private string PredictPunctuation(string text)
    {
        if (_punctuation is null)
        {
            var config = new OfflinePunctuationConfig();
            config.Model.CtTransformer = ModelFiles.VerifyPunctuation(_modelDirectory);
            config.Model.NumThreads = 1;
            _punctuation = new OfflinePunctuation(config);
        }
        return _punctuation.AddPunct(text);
    }

    private string Punctuate(string raw)
    {
        if (PunctuationUnavailable) return raw;
        try { return DictationPunctuation.Restore(raw, PredictPunctuation); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            PunctuationUnavailable = true;
            return raw;
        }
    }

    public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> audio,
        Action<string>? onPhrase = null, CancellationToken cancellation = default) =>
        (await TranscribeDraftAsync(audio, "", false, onPhrase, cancellation).ConfigureAwait(false)).Raw;

    public async Task<Transcript> TranscribeDraftAsync(IAsyncEnumerable<float[]> audio, string hotwords,
        bool restorePunctuation, Action<string>? onPhrase = null, CancellationToken cancellation = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("模型正在处理另一段语音。");
        var text = new StringBuilder();
        bool fallback = PrecisionUnavailable;
        var history = _history;
        var pending = new List<float[]>(32);
        var frame = new float[FrameSamples];
        try
        {
            _vad.Reset();
            var level = new QuietSpeech();
            // Establish the microphone level before changing even the first VAD frame.
            // Stop buffering at the first normal sample, after ~1 s, or on key-up.
            bool calibrated = false, quiet = false;
            int offset = 0, active = 0;
            await foreach (var samples in audio.WithCancellation(cancellation).ConfigureAwait(false))
            {
                cancellation.ThrowIfCancellationRequested();
                for (int pos = 0; pos < samples.Length;)
                {
                    var count = Math.Min(frame.Length - offset, samples.Length - pos);
                    Array.Copy(samples, pos, frame, offset, count);
                    offset += count;
                    pos += count;
                    if (offset != frame.Length) continue;
                    offset = 0;
                    history.Add(frame);
                    if (!calibrated)
                    {
                        quiet = !QuietSpeech.Normal(frame);
                        if (quiet && pending.Count < 31)
                        {
                            pending.Add((float[])frame.Clone());
                            continue;
                        }
                        Calibrate();
                    }
                    Accept(frame);
                    if (!_vad.IsEmpty()) await DrainAsync().ConfigureAwait(false);
                }
            }
            if (!calibrated)
            {
                quiet = !QuietSpeech.Normal(frame.AsSpan(0, offset));
                Calibrate();
            }
            if (offset > 0)
            {
                history.Add(frame.AsSpan(0, offset));
                if (quiet) level.PrepareDetectorFrame(frame.AsSpan(0, offset));
                _vad.AcceptWaveform(frame[..offset]);
            }
            _vad.Flush();
            await DrainAsync().ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            string raw = text.ToString();
            string punctuated = restorePunctuation
                ? Punctuate(raw) : raw;
            cancellation.ThrowIfCancellationRequested();
            return new Transcript(raw, punctuated, fallback);

            void Calibrate()
            {
                foreach (var saved in pending)
                {
                    Accept(saved);
                    Array.Clear(saved);
                }
                pending.Clear();
                calibrated = true;
            }

            void Accept(float[] pcm)
            {
                if (quiet) level.PrepareDetectorFrame(pcm);
                _vad.AcceptWaveform(pcm);
                active = _vad.IsSpeechDetected() ? active + 1 : 0;
                // Silero's max duration only changes the threshold.
                if (active < MaxContinuousFrames) return;
                _vad.Flush();
                active = 0;
            }
        }
        finally
        {
            Array.Clear(frame);
            foreach (var saved in pending) Array.Clear(saved);
            history.Reset();
            _vad.Reset();
            Volatile.Write(ref _busy, 0);
        }

        async Task DrainAsync()
        {
            while (!_vad.IsEmpty())
            {
                cancellation.ThrowIfCancellationRequested();
                var segment = _vad.Front();
                var clip = history.Take(segment.Start, segment.Samples.Length, SampleRate / 2, SampleRate / 2);
                _vad.Pop();
                if (clip.Length == 0) continue;
                QuietSpeech.LiftClip(clip);
                string? result = null;
                if (Precision && !fallback)
                {
                    result = await RecognizeAsync(clip, hotwords, cancellation).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    fallback = string.IsNullOrWhiteSpace(result);
                }
                if (string.IsNullOrWhiteSpace(result)) result = Decode(clip, hotwords);
                cancellation.ThrowIfCancellationRequested();
                // A biased decode can return no text even on a voiced segment.
                // Retry that segment alone, once, without prompting. Never retry silence.
                if (result.Length == 0 && Enhanced && hotwords.Length > 0)
                {
                    result = Decode(clip, "");
                    cancellation.ThrowIfCancellationRequested();
                }
                if (result.Length == 0) continue;
                if (text.Length > 0 && char.IsAsciiLetterOrDigit(result[0])
                    && (char.IsAsciiLetterOrDigit(text[^1]) || ".,!?".Contains(text[^1])))
                    text.Append(' ');
                text.Append(result);
                onPhrase?.Invoke(text.ToString());
            }
        }
    }

    private string Decode(float[] samples, string hotwords)
    {
        if (samples.Length < SampleRate / 2) Array.Resize(ref samples, SampleRate / 2);
        using var stream = _recognizer.CreateStream();
        if (stream.Handle == IntPtr.Zero) throw new InvalidOperationException("语音模型初始化失败。");
        if (Enhanced && hotwords.Length > 0) stream.SetOption("hotwords", hotwords);
        stream.AcceptWaveform(SampleRate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text.Trim();
    }

    public void Dispose()
    {
        int state = Interlocked.CompareExchange(ref _busy, -1, 0);
        if (state == -1) return;
        if (state == 1) throw new InvalidOperationException("请先结束录音。");
        _punctuation?.Dispose();
        _local?.Dispose();
        _vad.Dispose();
        _recognizer.Dispose();
    }
}
