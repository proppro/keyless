namespace Keyless.Core;

public enum DeliveryResult
{
    Preview, Inserted, FocusChanged, CannotVerify, ModifiersHeld, ManualOnly, Incomplete, Blocked
}

/// <summary>A single keyboard event batch. Never simulate Return, Tab or a clipboard shortcut.</summary>
public static class TextDelivery
{
    public static DeliveryResult Submission(uint sent, int requested) =>
        sent == 0 ? DeliveryResult.Blocked :
        sent == requested ? DeliveryResult.Inserted : DeliveryResult.Incomplete;

    private static bool ValidText(string text, bool multiline)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\u2028' or '\u2029' || char.IsControl(c) && !(multiline && c is '\r' or '\n')) return false;
            if (!char.IsSurrogate(c)) continue;
            if (!char.IsSurrogatePair(text, i)) return false;
            i++;
        }
        return true;
    }

    // CR and LF are data in a single clipboard payload, never individual key events.
    public static bool CanPaste(string text) => text.Length is > 0 and <= 16000 &&
        !string.IsNullOrWhiteSpace(text) && ValidText(text, true);

    public static bool CanType(string text) => text.Length is > 0 and <= 2048
        && !string.IsNullOrWhiteSpace(text) && ValidText(text, false);
}
