namespace Keyless.Core;

public enum ReviewReason { None, Correction, List, Notes }

/// <summary>Only a single-line, non-sensitive draft is eligible for automatic submission.</summary>
public sealed record DictationPlan(string Text, ReviewReason Review)
{
    public VoiceNotes? Notes { get; init; }

    public static DictationPlan Create(Preferences prefs, Writing writer, string raw, WritingStyle style, Scene scene)
    {
        var text = prefs.Compose(writer, raw, style, scene);
        if (style == WritingStyle.Notes)
        {
            var notes = VoiceNotes.From(text);
            return new(notes.Render(), ReviewReason.Notes) { Notes = notes };
        }
        if (!prefs.CleanSpeech || style == WritingStyle.Verbatim) return new(text, ReviewReason.None);
        var corrected = Revision.Correct(text);
        if (corrected != text) return new(corrected, ReviewReason.Correction);
        if (Polish.SpokenList(text) is string list) return new(list, ReviewReason.List);
        return new(text, ReviewReason.None);
    }
}
