using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Keyless.Core;

/// <summary>Single-reader 16-bit mono capture queue. A frame is valid until the reader advances.</summary>
public sealed class PcmQueue(int capacity = 250)
{
    private readonly Channel<float[]> _frames = Channel.CreateBounded<float[]>(new BoundedChannelOptions(capacity)
    {
        SingleReader = true,
        SingleWriter = false
    });
    private float[]? _spare;

    // Never wait on the audio driver thread. Reuse one exact-length frame in steady state.
    public float Push(ReadOnlySpan<byte> bytes)
    {
        int count = bytes.Length / 2;
        if (count == 0) return 0;
        var samples = Interlocked.Exchange(ref _spare, null);
        if (samples is null || samples.Length != count) samples = new float[count];
        float power = 0;
        for (int i = 0; i < count; i++)
        {
            float sample = BinaryPrimitives.ReadInt16LittleEndian(bytes[(2 * i)..]) / 32768f;
            samples[i] = sample;
            power += sample * sample;
        }
        float db = 10 * MathF.Log10(Math.Max(1e-9f, power / count));
        if (!_frames.Writer.TryWrite(samples))
        {
            Array.Clear(samples);
            Complete(new InvalidOperationException("处理速度跟不上录音，请分成短句重试。"));
        }
        return Math.Clamp((db + 58f) / 46f, 0f, 1f);
    }

    public async IAsyncEnumerable<float[]> Read([EnumeratorCancellation] CancellationToken cancellation = default)
    {
        await foreach (var frame in _frames.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
        {
            try { yield return frame; }
            finally
            {
                Array.Clear(frame);
                Interlocked.Exchange(ref _spare, frame);
            }
        }
    }

    public void Complete(Exception? error = null) => _frames.Writer.TryComplete(error);

    // Call only once the speech worker has exited, including cancellation and device errors.
    public void DiscardPending()
    {
        Complete();
        while (_frames.Reader.TryRead(out var frame)) Array.Clear(frame);
    }
}
