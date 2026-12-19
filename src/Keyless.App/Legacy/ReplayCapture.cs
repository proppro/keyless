using System.Runtime.CompilerServices;

namespace Keyless.Core;

/// <summary>
/// A single capture reader. Retain only frames already handed to the network
/// so a local retry can replay them once, then drain the still-live microphone.
/// PcmQueue clears its frames as the reader advances, so the copies must be owned.
/// </summary>
public sealed class ReplayCapture(IAsyncEnumerable<float[]> frames, CancellationToken token) : IAsyncDisposable
{
    private readonly IAsyncEnumerator<float[]> _source = frames.GetAsyncEnumerator(token);
    private readonly List<float[]> _history = [];
    private bool _ended, _failed;

    private async ValueTask<bool> Advance()
    {
        if (_ended) return false;
        try
        {
            _ended = !await _source.MoveNextAsync().ConfigureAwait(false);
            return !_ended;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    public bool CanRetry => !_failed && !token.IsCancellationRequested;

    public async IAsyncEnumerable<float[]> Live([EnumeratorCancellation] CancellationToken cancellation = default)
    {
        while (await Advance().ConfigureAwait(false))
        {
            if (_history.Count >= DictationTiming.CaptureFrames)
            {
                _failed = true;
                throw new InvalidDataException("听写超过录音上限。");
            }
            _history.Add((float[])_source.Current.Clone());
            cancellation.ThrowIfCancellationRequested();
            yield return _source.Current;
        }
    }

    public async IAsyncEnumerable<float[]> Replay([EnumeratorCancellation] CancellationToken cancellation = default)
    {
        foreach (var frame in _history)
        {
            cancellation.ThrowIfCancellationRequested();
            yield return frame;
        }
        while (await Advance().ConfigureAwait(false))
        {
            cancellation.ThrowIfCancellationRequested();
            yield return _source.Current;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var frame in _history) Array.Clear(frame);
        _history.Clear();
        await _source.DisposeAsync().ConfigureAwait(false);
    }
}
