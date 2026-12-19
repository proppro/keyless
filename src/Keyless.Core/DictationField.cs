namespace Keyless.Core;

// Missing accessibility metadata is common in Chromium, Qt and custom chat editors.
// "Unknown" is never positive proof of an editable field.
public enum FieldKind { Unavailable, Password, ReadOnly, Opaque, Editable }

public readonly record struct DictationField(FieldKind Kind, int[]? Id)
{
    public bool AllowsSpeech => Kind is FieldKind.Editable or FieldKind.Opaque or FieldKind.ReadOnly;
    public bool DifferentId(int[]? current) =>
        Id is { Length: > 0 } && current is { Length: > 0 } && !Id.AsSpan().SequenceEqual(current);

    public bool CanDeliver(DictationField next, bool paste)
    {
        if (DifferentId(next.Id) || (Id == null) != (next.Id == null)) return false;
        if (Kind == FieldKind.Editable && next.Kind == FieldKind.Editable) return true;
        // Opt-in compatibility mode can paste into a stable, opaque keyboard target.
        return paste && Kind == FieldKind.Opaque && next.Kind == FieldKind.Opaque;
    }
}
