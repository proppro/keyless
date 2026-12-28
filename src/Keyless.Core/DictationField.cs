namespace Keyless.Core;

// Missing accessibility metadata is common in Chromium, Qt and custom chat editors.
// "Unknown" is never positive proof of an editable field.
public enum FieldKind { Unavailable, Password, ReadOnly, Opaque, Editable }

public enum FieldFocus { Unknown, UnfocusedContainer, Focused }

public readonly record struct DictationField(FieldKind Kind, int[]? Id, FieldFocus Focus = FieldFocus.Unknown)
{
    public bool Pending => Kind == FieldKind.Opaque && Focus == FieldFocus.UnfocusedContainer;
    public bool AllowsSpeech => Kind is FieldKind.Editable or FieldKind.Opaque or FieldKind.ReadOnly;
    public bool DifferentId(int[]? current) =>
        Id is { Length: > 0 } && current is { Length: > 0 } && !Id.AsSpan().SequenceEqual(current);

    // Prefer one paste in apps that discard VK_PACKET. Never guess at a generic
    // host, an unfocused pane, or a different virtual control in the same window.
    public bool SupportsAutoPaste(DictationField next, string processName)
    {
        if (!CanDeliver(next, true)) return false;
        if (Kind == FieldKind.Editable) return true;
        return Focus == FieldFocus.Focused && next.Focus == FieldFocus.Focused && Id is { Length: > 0 } &&
            PrefersPaste(processName);
    }

    public static bool PrefersPaste(string processName) => processName.ToLowerInvariant() is
        "wechat" or "weixin" or "wecom" or "wxwork" or "qq" or "qqnt" or
        "feishu" or "lark" or "dingtalk" or "slack" or "discord" or
        "codex" or "chatgpt" or "cursor" or "code" or "code - insiders" or "windsurf" or
        "chrome" or "msedge" or "firefox" or "arc" or "brave" or "notion" or "obsidian";

    public bool CanDeliver(DictationField next, bool paste)
    {
        if (DifferentId(next.Id) || (Id == null) != (next.Id == null)) return false;
        if (Kind == FieldKind.Editable && next.Kind == FieldKind.Editable) return true;
        // Opt-in or verified modern app paste into a stable, opaque keyboard target.
        return paste && Kind == FieldKind.Opaque && next.Kind == FieldKind.Opaque;
    }
}

// While a renderer builds its accessibility tree, the first UIA result may be
// an unfocused host pane. Only during acquisition can a real editor replace it.
// Once a candidate exists its identity is pinned, even if another pane appears.
public sealed class InitialField
{
    private DictationField? _candidate;
    public bool Changed { get; private set; }
    public DictationField? Resolved { get; private set; }

    public void Observe(DictationField sample)
    {
        if (Resolved.HasValue || Changed) return;
        if (sample.Kind is FieldKind.Password or FieldKind.ReadOnly or FieldKind.Unavailable)
        {
            Resolved = sample;
            return;
        }
        if (sample.Pending) return;
        if (sample is not { Kind: FieldKind.Editable, Focus: FieldFocus.Focused, Id.Length: > 0 })
        {
            Changed = true;
            return;
        }
        if (_candidate is not { } first) _candidate = sample;
        else if (first.DifferentId(sample.Id)) Changed = true;
        else Resolved = sample;
    }
}
