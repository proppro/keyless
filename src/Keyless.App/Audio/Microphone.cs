using Keyless.Core;
using NAudio.Wave;

namespace Keyless.App.Audio;

internal interface IAudioInput : IDisposable
{
    float Level { get; }
    long LastFrameTicks { get; }
    bool CaptureEnded { get; }
    void Start();
    void Stop();
    IAsyncEnumerable<float[]> Read(CancellationToken cancellation);
}

internal sealed class MissingMicrophoneException() : InvalidOperationException("找不到所选麦克风，可切换到系统默认设备。");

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
    // Allocate frames only as they arrive. A slow model may still be decoding the
    // previous phrase while the user continues the same five-minute dictation.
    private readonly PcmQueue _frames;
    private volatile bool _captureEnded;
    public bool CaptureEnded => _captureEnded;
    private readonly WaveIn _input;
    private int _stopped;
    private float _level;
    private long _lastFrame;
    public float Level => Volatile.Read(ref _level);
    public long LastFrameTicks => Interlocked.Read(ref _lastFrame);

    public Microphone(string device, int capacity = DictationTiming.CaptureFrames)
    {
        _frames = new PcmQueue(capacity);
        // WAVE_MAPPER already follows the system default. Enumerating all device names
        // on every key press delays the first captured sample on some audio drivers.
        int number = device.Length == 0 ? -1 : MicDevice.Available().Find(d => d.Id == device)?.Number
            ?? throw new MissingMicrophoneException();
        _input = new WaveIn
        {
            DeviceNumber = number,
            WaveFormat = new WaveFormat(DictationTiming.SampleRate, 16, 1),
            BufferMilliseconds = DictationTiming.FrameMilliseconds,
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
        if (bytes.Length < 2) return;
        Volatile.Write(ref _level, _frames.Push(bytes));
        Interlocked.Exchange(ref _lastFrame, Environment.TickCount64);
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        _captureEnded = true;
        _frames.Complete(e.Exception ?? (Volatile.Read(ref _stopped) == 0
            ? new InvalidOperationException("录音中断，请检查麦克风连接。") : null));
    }

    public IAsyncEnumerable<float[]> Read(CancellationToken cancellation) =>
        _frames.Read(cancellation);

    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1) return;
        try { _input.StopRecording(); }
        catch (Exception ex) { _captureEnded = true; _frames.Complete(ex); }
    }

    public void Dispose()
    {
        Stop();
        _input.DataAvailable -= OnAudio;
        _input.RecordingStopped -= OnStopped;
        _frames.DiscardPending();
        _input.Dispose();
    }
}
