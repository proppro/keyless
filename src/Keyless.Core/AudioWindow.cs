namespace Keyless.Core;

/// <summary>Bounded PCM history. Keeps consonants outside a detector's speech interval.</summary>
public sealed class AudioWindow(int capacity)
{
    private readonly float[] _samples = new float[capacity];
    public long End { get; private set; }
    private long _consumed;

    public void Reset()
    {
        // Only the prefix was touched for short recordings. Clear the whole ring after a wrap.
        Array.Clear(_samples, 0, (int)Math.Min(End, _samples.Length));
        End = _consumed = 0;
    }

    public void Add(ReadOnlySpan<float> pcm)
    {
        if (pcm.Length > _samples.Length) throw new ArgumentException("Frame exceeds capacity.", nameof(pcm));
        int tail = (int)(End % _samples.Length);
        int first = Math.Min(_samples.Length - tail, pcm.Length);
        pcm[..first].CopyTo(_samples.AsSpan(tail));
        pcm[first..].CopyTo(_samples);
        End += pcm.Length;
    }

    public float[] Take(long speechStart, int length, int before, int after)
    {
        var start = Math.Max(_consumed, Math.Max(speechStart - before, End - _samples.Length));
        var end = Math.Min(End, speechStart + length + after);
        if (end <= start) return [];
        var result = new float[checked((int)(end - start))];
        int head = (int)(start % _samples.Length);
        int first = Math.Min(_samples.Length - head, result.Length);
        Array.Copy(_samples, head, result, 0, first);
        Array.Copy(_samples, 0, result, first, result.Length - first);
        _consumed = end;
        return result;
    }
}
