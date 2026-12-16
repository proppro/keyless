namespace Keyless.Core;

public enum DeliveryResult
{
    Preview, Inserted, FocusChanged, CannotVerify, ModifiersHeld, ManualOnly, Incomplete
}

/// <summary>A single keyboard event batch. Never simulate Return, Tab or a clipboard shortcut.</summary>
public static class TextDelivery
{
    public static bool CanType(string text) => text.Length is > 0 and <= 2048
        && !string.IsNullOrWhiteSpace(text) && !text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');
}
