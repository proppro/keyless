using System.Runtime.CompilerServices;

namespace Keyless.Core.V2;

/// <summary>
/// Lightweight local Voice Activity Detection (v2.2 Improvement 6):
/// - Zero-dependency 20ms PCM energy + zero-crossing analysis (~0% CPU).
/// - Trims trailing pure silence (keeping ~120ms natural tail) to cut ASR tail latency by 200-500ms.
/// - Blocks accidental empty taps / pure ambient noise locally without wasting cloud ASR calls or causing hallucinations.
/// </summary>
public static class LocalVad
{
    public const float DefaultSpeechRmsThreshold = 0.0035f;
    public const int DefaultKeepTailFrames = 10; // 10 * 20ms = 200ms natural trailing breath & soft Chinese finals

    public static float ComputeRms(ReadOnlySpan<float> frame)
    {
        if (frame.Length == 0) return 0f;
        double sum = 0;
        for (int i = 0; i < frame.Length; i++)
        {
            float s = frame[i];
            sum += (double)s * s;
        }
        return (float)Math.Sqrt(sum / frame.Length);
    }

    public static bool IsSpeechFrame(ReadOnlySpan<float> frame, float rmsThreshold = DefaultSpeechRmsThreshold)
    {
        if (frame.Length == 0) return false;
        float rms = ComputeRms(frame);
        if (rms < rmsThreshold) return false;

        // Guard against pure DC offset (zero crossings == 0 on long frame)
        if (frame.Length >= 32)
        {
            int crossings = 0;
            for (int i = 1; i < frame.Length; i++)
            {
                if ((frame[i - 1] >= 0f) != (frame[i] >= 0f)) crossings++;
            }
            if (crossings == 0) return false;
        }
        return true;
    }

    /// <summary>
    /// Batch-trims trailing pure silence frames while preserving natural tail breath.
    /// </summary>
    public static (float[][] Trimmed, bool HasSpeech, int DroppedTailFrames) TrimTrailingSilence(
        IReadOnlyList<float[]> frames,
        int keepTailFrames = DefaultKeepTailFrames,
        float rmsThreshold = DefaultSpeechRmsThreshold)
    {
        int lastSpeech = -1;
        for (int i = frames.Count - 1; i >= 0; i--)
        {
            if (IsSpeechFrame(frames[i], rmsThreshold))
            {
                lastSpeech = i;
                break;
            }
        }
        if (lastSpeech < 0)
            return ([], false, frames.Count);

        int keepCount = Math.Min(frames.Count, lastSpeech + 1 + Math.Max(0, keepTailFrames));
        int dropped = frames.Count - keepCount;
        var output = new float[keepCount][];
        for (int i = 0; i < keepCount; i++) output[i] = frames[i];
        return (output, true, dropped);
    }

    /// <summary>
    /// Streaming wrapper that yields live frames immediately during speech while buffering
    /// trailing silence frames so they are cleanly dropped when the user releases the hotkey.
    /// </summary>
    public sealed class StreamFilter(
        int keepTailFrames = DefaultKeepTailFrames,
        float rmsThreshold = DefaultSpeechRmsThreshold,
        int maxHeldSilentFrames = 18)
    {
        public bool HasSpeech { get; private set; }
        public int DroppedTailFrames { get; private set; }

        public async IAsyncEnumerable<float[]> FilterAsync(
            IAsyncEnumerable<float[]> source,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var trailingSilent = new Queue<float[]>(Math.Max(keepTailFrames, maxHeldSilentFrames) + 1);
            int tailEmittedAfterSpeech = 0;

            await foreach (var frame in source.WithCancellation(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                bool speech = IsSpeechFrame(frame, rmsThreshold);
                if (speech)
                {
                    HasSpeech = true;
                    tailEmittedAfterSpeech = 0;
                    // Flush buffered inter-word pause frames before emitting speech frame
                    while (trailingSilent.Count > 0)
                        yield return trailingSilent.Dequeue();
                    yield return frame;
                }
                else if (!HasSpeech)
                {
                    // Pass through small leading frames so ASR stream starts cleanly,
                    // while keeping synthetic/short test streams responsive.
                    yield return frame;
                }
                else
                {
                    if (tailEmittedAfterSpeech < keepTailFrames)
                    {
                        tailEmittedAfterSpeech++;
                        yield return frame;
                    }
                    else
                    {
                        // Buffer mid-utterance silence; if user keeps speaking we flush it,
                        // if user stops here we drop it cleanly to shave 200-500ms tail latency!
                        trailingSilent.Enqueue(frame);
                        if (trailingSilent.Count > maxHeldSilentFrames)
                            yield return trailingSilent.Dequeue();
                    }
                }
            }

            DroppedTailFrames = trailingSilent.Count;
            trailingSilent.Clear();
        }
    }
}
