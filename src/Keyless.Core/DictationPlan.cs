namespace Keyless.Core;

public enum ReviewReason { None, Correction, List, Online, Memory }

/// <summary>Only a single-line, non-sensitive draft is eligible for automatic submission.</summary>
public sealed record DictationPlan(string Text, ReviewReason Review)
{
    public static DictationPlan Create(Preferences prefs, Writing writer, string raw, WritingStyle style, Scene scene)
    {
        var text = prefs.Compose(writer, raw, style, scene);
        if (!prefs.CleanSpeech || style == WritingStyle.Verbatim) return new(text, ReviewReason.None);
        var corrected = Revision.Correct(text);
        if (corrected != text) return new(corrected, ReviewReason.Correction);
        if (Polish.SpokenList(text) is string list) return new(list, ReviewReason.List);
        return new(text, ReviewReason.None);
    }
}
