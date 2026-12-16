using System.Buffers.Binary;
using System.Threading.Channels;
using Keyless.Speech;
using NAudio.Wave;

namespace Keyless.App.Audio;

internal interface IAudioInput : IDisposable
{
    float Level { get; }
    long LastFrameTicks { get; }
    void Start();
    void Stop();
    IAsyncEnumerable<float[]> Read(CancellationToken cancellation);
}

internal sealed record MicDevice(string Id, string Title, int Number)
{
    public override string ToString() => Title;

    public static List<MicDevice> Available()
    {
        var devices = new List<MicDevice> { new("", "跟随系统默认", -1) };
        try
        {
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                var name = WaveIn.GetCapabilities(i).ProductName;
                int index = devices.Count(d => d.Id.StartsWith(name + "\u001F", StringComparison.Ordinal)) + 1;
                devices.Add(new($"{name}\u001F{index}", index == 1 ? name : $"{name} ({index})", i));
            }
        }
        catch (Exception) { /* Windows may be changing the device list. Default capture remains available. */ }
        return devices;
    }
}

/// <summary>One short-lived capture. Only the speech worker reads the bounded PCM queue.</summary>
internal sealed class Microphone : IAudioInput
{
    private readonly Channel<float[]> _frames = Channel.CreateBounded<float[]>(new BoundedChannelOptions(250)
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly WaveIn _input;
    private int _stopped;
    private float _level;
    private long _lastFrame;
    public float Level => Volatile.Read(ref _level);
    public long LastFrameTicks => Interlocked.Read(ref _lastFrame);

    public Microphone(string device)
    {
        var chosen = MicDevice.Available().Find(d => d.Id == device)
            ?? throw new InvalidOperationException("找不到所选麦克风，请在设置中重新选择。");
        _input = new WaveIn
        {
            DeviceNumber = chosen.Number,
            WaveFormat = new WaveFormat(SpeechEngine.SampleRate, 16, 1),
            BufferMilliseconds = 40,
            NumberOfBuffers = 4
        };
        _input.DataAvailable += OnAudio;
        _input.RecordingStopped += OnStopped;
    }

    public void Start()
    {
        Interlocked.Exchange(ref _lastFrame, Environment.TickCount64);
        _input.StartRecording();
    }

    private void OnAudio(object? sender, WaveInEventArgs e)
    {
        var bytes = e.BufferSpan;
        var samples = new float[bytes.Length / 2];
        if (samples.Length == 0) return;
        float power = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = BinaryPrimitives.ReadInt16LittleEndian(bytes[(2 * i)..]) / 32768f;
            samples[i] = sample;
            power += sample * sample;
        }
        float db = 10 * MathF.Log10(Math.Max(1e-9f, power / samples.Length));
        Volatile.Write(ref _level, Math.Clamp((db + 58f) / 46f, 0f, 1f));
        Interlocked.Exchange(ref _lastFrame, Environment.TickCount64);
        if (!_frames.Writer.TryWrite(samples))
            _frames.Writer.TryComplete(new InvalidOperationException("处理速度跟不上录音，请分成短句重试。"));
    }

    private void OnStopped(object? sender, StoppedEventArgs e) =>
        _frames.Writer.TryComplete(e.Exception ?? (Volatile.Read(ref _stopped) == 0
            ? new InvalidOperationException("录音中断，请检查麦克风连接。") : null));

    public IAsyncEnumerable<float[]> Read(CancellationToken cancellation) =>
        _frames.Reader.ReadAllAsync(cancellation);

    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1) return;
        try { _input.StopRecording(); }
        catch (Exception ex) { _frames.Writer.TryComplete(ex); }
    }

    public void Dispose()
    {
        Stop();
        _input.DataAvailable -= OnAudio;
        _input.RecordingStopped -= OnStopped;
        _frames.Writer.TryComplete();
        _input.Dispose();
    }
}
