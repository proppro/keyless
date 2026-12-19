namespace Keyless.Core;

/// <summary>Capture, local processing and permission to type have independent deadlines.</summary>
public static class DictationTiming
{
    public const int SampleRate = 16000;
    public const int FrameMilliseconds = 40;
    public const int RecordingSeconds = 300;
    public const int CaptureFrames = (RecordingSeconds + 1) * 1000 / FrameMilliseconds;

    // Short, fluent replies do not need an extra network round trip. Manual polish stays available.
    public static bool ShouldPolish(string text) =>
        text.Length > 12 || text.Contains("不对", StringComparison.Ordinal) ||
        text.Contains("那个", StringComparison.Ordinal) || text.Contains("就是", StringComparison.Ordinal) ||
        text.IndexOfAny(['嗯', '呃', '啊']) >= 0;

    public static bool CanInsert(TimeSpan sinceStop) => sinceStop < TimeSpan.FromSeconds(10);

    public static string? Timeout(bool captureEnded, TimeSpan sinceStop, TimeSpan sinceProgress)
    {
        if (!captureEnded && sinceStop >= TimeSpan.FromSeconds(10))
            return "录音设备没有正常结束，请检查麦克风。";
        if (captureEnded && sinceProgress >= TimeSpan.FromMinutes(1))
            return "本机识别长时间没有响应，请分成短句，或使用轻量版。";
        return null;
    }
}
