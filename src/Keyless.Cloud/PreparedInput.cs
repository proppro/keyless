using System.Runtime.InteropServices;
using Keyless.App.Audio;
using Keyless.Core;

namespace Keyless.App;

// Opening an MME endpoint and preparing its buffers does not call waveInStart.
// Each instance owns a single utterance. Only the capture worker recycles headers.
internal sealed class PreparedInput : IAudioInput
{
    private const int Bytes = 640; // 20 ms at 16 kHz, signed mono PCM
    private static readonly int HeaderSize = Marshal.SizeOf<Header>();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Lock _lifecycle = new();
    private readonly List<nint> _buffers = new(12);
    private static readonly byte[] Silence = new byte[Bytes];
    private readonly PcmQueue _frames = new(1000);
    private nint _device;
    private volatile bool _stop;
    private bool _disposed;
    private volatile Task? _reader;
    private volatile float _level;
    private long _last, _firstPacket;
    internal long StartedAt { get; private set; }
    internal long SamplesCaptured { get; private set; }
    internal long FirstPacket => Interlocked.Read(ref _firstPacket);
    public long LastFrameTicks => Interlocked.Read(ref _last);
    public float Level => _level;
    public bool CaptureEnded => _reader?.IsCompleted == true;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Align, Bits, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }

    public PreparedInput(string device)
    {
        try
        {
            int index = device.Length == 0 ? -1 : MicDevice.Available().Find(d => d.Id == device)?.Number
                ?? throw new MissingMicrophoneException();
            var format = new Format { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, Align = 2, Bits = 16 };
            Check(waveInOpen(out _device, index, ref format, _signal.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000));
            for (int i = 0; i < 12; i++)
            {
                nint p = Marshal.AllocHGlobal(HeaderSize + Bytes);
                Marshal.StructureToPtr(new Header { Data = p + HeaderSize, Length = Bytes }, p, false);
                int status = waveInPrepareHeader(_device, p, HeaderSize);
                if (status != 0) { Marshal.FreeHGlobal(p); Check(status); }
                _buffers.Add(p);
                Check(waveInAddBuffer(_device, p, HeaderSize));
            }
        }
        catch { Dispose(); throw; }
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stop || _reader != null) throw new InvalidOperationException("录音设备只能启动一次。");
            Interlocked.Exchange(ref _last, Environment.TickCount64);
            Check(waveInStart(_device));
            StartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _reader = Task.Factory.StartNew(Pump, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private void Pump()
    {
        var data = new byte[Bytes];
        int next = 0;
        try
        {
            while (true)
            {
                _signal.WaitOne(100);
                bool ending = _stop;
                if (ending) Check(waveInReset(_device));
                for (int i = 0; i < _buffers.Count; i++)
                {
                    nint p = _buffers[next];
                    var header = Marshal.PtrToStructure<Header>(p);
                    if ((header.Flags & 1) == 0) break;
                    if (header.Recorded is > 0 and <= Bytes)
                    {
                        Marshal.Copy(header.Data, data, 0, (int)header.Recorded);
                        if (_firstPacket == 0) Interlocked.Exchange(ref _firstPacket, System.Diagnostics.Stopwatch.GetTimestamp());
                        SamplesCaptured += header.Recorded / 2;
                        _level = _frames.Push(data.AsSpan(0, (int)header.Recorded));
                        Interlocked.Exchange(ref _last, Environment.TickCount64);
                    }
                    if (!ending) Check(waveInAddBuffer(_device, p, HeaderSize));
                    next = (next + 1) % _buffers.Count;
                }
                if (ending) break;
            }
            _frames.Complete();
        }
        catch (Exception ex) { _frames.Complete(ex); }
        finally { Array.Clear(data); }
    }

    public IAsyncEnumerable<float[]> Read(CancellationToken token) => _frames.Read(token);
    public void Stop()
    {
        lock (_lifecycle) RequestStop();
    }

    private void RequestStop()
    {
        if (_stop) return;
        _stop = true;
        _signal.Set();
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed) return;
            _disposed = true;
            RequestStop();
        }
        // No new reader can start. Join without holding the lifecycle lock.
        _reader?.GetAwaiter().GetResult();
        _frames.DiscardPending();
        if (_device != 0)
        {
            waveInReset(_device);
            foreach (var p in _buffers)
                if (waveInUnprepareHeader(_device, p, HeaderSize) == 0)
                {
                    Marshal.Copy(Silence, 0, p + HeaderSize, Bytes);
                    Marshal.FreeHGlobal(p);
                }
            waveInClose(_device);
        }
        _signal.Dispose();
    }

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"麦克风不可用 ({status})");
    }
    [DllImport("winmm.dll")] private static extern int waveInOpen(out nint handle, int id, ref Format format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInStart(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(nint handle, nint buffer, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(nint handle, nint buffer, int size);
    [DllImport("winmm.dll")] private static extern int waveInReset(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(nint handle, nint buffer, int size);
    [DllImport("winmm.dll")] private static extern int waveInClose(nint handle);
}
