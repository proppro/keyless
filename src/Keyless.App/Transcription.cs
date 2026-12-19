using Keyless.Core;
using Keyless.Speech;

namespace Keyless.App;

public partial class MainWindow
{
    private static async Task<(Transcript Draft, bool Fallback)> TranscribeAsync(
        IAsyncEnumerable<float[]> frames, SpeechEngine? local, QwenRealtime? online, Preferences prefs,
        WritingStyle style, bool punctuation, Action<string> preview, CancellationToken token)
    {
        Task<Transcript> Offline(IAsyncEnumerable<float[]> input) => local!.TranscribeDraftAsync(input,
            local.Enhanced ? SpeechVocabulary.Hotwords(prefs, style) : "", punctuation, preview, token);

        if (online == null) return (await Offline(frames), false);
        if (local == null)
        {
            var only = await online.TranscribeAsync(frames, prefs, style, preview, token);
            return (new Transcript(only, only), false);
        }

        await using var backup = new ReplayCapture(frames, token);
        try
        {
            var text = await online.TranscribeAsync(backup.Live(), prefs, style, preview, token);
            if (text.Length > 0) return (new Transcript(text, text), false);
        }
        catch (OnlineSpeechException) when (backup.CanRetry) { }
        token.ThrowIfCancellationRequested();
        preview("千问未完成，正在本机识别…");
        return (await Offline(backup.Replay()), true);
    }
}
