using System.Text;
using Keyless.Core;
using SherpaOnnx;

namespace Keyless.Speech;

/// <summary>One warmed model per application. Only the audio worker may use the native objects.</summary>
public sealed class SpeechEngine : IDisposable
{
    public const int SampleRate = 16_000;
    public const int FrameSamples = 512;
    private const int MaxContinuousFrames = 18 * SampleRate / FrameSamples;
    private readonly OfflineRecognizer _recognizer;
    private readonly VoiceActivityDetector _vad;
    private int _busy;
    // The single-consumer gate protects the ring across calls, including cancellation.
    private readonly AudioWindow _history = new(22 * SampleRate);

    public SpeechEngine(string modelDirectory, int threads = 0, string language = "zh")
    {
        ModelFiles.Verify(modelDirectory);
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.SenseVoice.Model = Path.Combine(modelDirectory, "model.int8.onnx");
        config.ModelConfig.SenseVoice.Language = language;
        config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
        config.ModelConfig.Tokens = Path.Combine(modelDirectory, "tokens.txt");
        // Leave a third of logical CPUs for the foreground app. More than eight workers
        // showed little benefit on this model and can increase scheduling overhead.
        config.ModelConfig.NumThreads = threads > 0 ? threads : Math.Clamp(Environment.ProcessorCount * 2 / 3, 1, 8);
        config.ModelConfig.Provider = "cpu";
        _recognizer = new OfflineRecognizer(config);

        var vadConfig = new VadModelConfig();
        vadConfig.SileroVad.Model = Path.Combine(modelDirectory, "silero_vad.onnx");
        vadConfig.SileroVad.Threshold = .32f;
        vadConfig.SileroVad.MinSilenceDuration = .50f;
        vadConfig.SileroVad.MinSpeechDuration = .08f;
        vadConfig.SileroVad.MaxSpeechDuration = 12f;
        vadConfig.SileroVad.WindowSize = FrameSamples;
        _vad = new VoiceActivityDetector(vadConfig, 30);
    }

    public async Task<string> TranscribeAsync(IAsyncEnumerable<float[]> audio,
        Action<string>? onPhrase = null, CancellationToken cancellation = default)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("模型正在处理另一段语音。");
        var text = new StringBuilder();
        var history = _history;
        try
        {
            _vad.Reset();
            var frame = new float[FrameSamples];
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
                    _vad.AcceptWaveform(frame);
                    active = _vad.IsSpeechDetected() ? active + 1 : 0;
                    // Silero's max duration only changes the threshold. Bound continuous speech too.
                    if (active >= MaxContinuousFrames)
                    {
                        _vad.Flush();
                        active = 0;
                    }
                    Drain();
                }
            }
            if (offset > 0)
            {
                history.Add(frame.AsSpan(0, offset));
                _vad.AcceptWaveform(frame[..offset]);
            }
            _vad.Flush();
            Drain();
            cancellation.ThrowIfCancellationRequested();
            return text.ToString();
        }
        finally
        {
            history.Reset();
            _vad.Reset();
            Volatile.Write(ref _busy, 0);
        }

        void Drain()
        {
            while (!_vad.IsEmpty())
            {
                cancellation.ThrowIfCancellationRequested();
                var segment = _vad.Front();
                var clip = history.Take(segment.Start, segment.Samples.Length, SampleRate / 2, SampleRate / 2);
                _vad.Pop();
                if (clip.Length == 0) continue;
                var result = Decode(clip);
                cancellation.ThrowIfCancellationRequested();
                if (result.Length == 0) continue;
                if (text.Length > 0 && char.IsAsciiLetterOrDigit(result[0])
                    && (char.IsAsciiLetterOrDigit(text[^1]) || ".,!?".Contains(text[^1])))
                    text.Append(' ');
                text.Append(result);
                onPhrase?.Invoke(text.ToString());
            }
        }
    }

    private string Decode(float[] samples)
    {
        if (samples.Length < SampleRate / 2) Array.Resize(ref samples, SampleRate / 2);
        using var stream = _recognizer.CreateStream();
        if (stream.Handle == IntPtr.Zero) throw new InvalidOperationException("语音模型初始化失败。");
        stream.AcceptWaveform(SampleRate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text.Trim();
    }

    public void Dispose()
    {
        int state = Interlocked.CompareExchange(ref _busy, -1, 0);
        if (state == -1) return;
        if (state == 1) throw new InvalidOperationException("请先结束录音。");
        _vad.Dispose();
        _recognizer.Dispose();
    }
}
