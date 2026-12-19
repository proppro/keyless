using System.Text.Json.Serialization;

namespace Keyless.Core;

public sealed record PersonalNote(string Kind, string Name, string Value, string Scope = "全部")
{
    public static readonly string[] Kinds = ["专名", "纠错", "风格", "项目", "偏好"];
    public static readonly string[] Scopes = ["全部", "聊天", "开发", "文档"];
    [JsonIgnore] public string Label => $"{Kind} · {Scope}";
    [JsonIgnore] public string Description => Name == Value ? Name : $"{Name} → {Value}";
    [JsonIgnore] public bool Valid =>
        Kinds.Contains(Kind) && Scopes.Contains(Scope) && !string.IsNullOrWhiteSpace(Name)
        && !string.IsNullOrWhiteSpace(Value) && Name.Length <= 48 && Value.Length <= 160 &&
        Name.Trim() == Name && Value.Trim() == Value && TextDelivery.CanType(Name) && TextDelivery.CanType(Value) &&
        (Kind is not ("专名" or "纠错") || Name.Length >= 2 && Value.Length <= 64) &&
        !PersonalAI.Sensitive(Name + " " + Value);
    public bool SameKey(PersonalNote item) => Scope == item.Scope && Kind == item.Kind &&
        Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase);
}

public sealed class MemoryBook
{
    private readonly Action<PersonalNote[]> _save;
    private PersonalNote[]? _previous;
    public PersonalNote[] Notes { get; private set; }
    public MemoryBook(PersonalNote[] notes, Action<PersonalNote[]> save)
    {
        Validate(notes);
        Notes = notes;
        _save = save;
    }

    public static void Validate(PersonalNote[] items)
    {
        if (items == null || items.Length > 500 || items.Any(n => n == null || !n.Valid))
            throw new InvalidDataException();
    }

    public void Remember(IEnumerable<PersonalNote> items, PersonalNote? remove = null)
    {
        var next = Notes.Where(n => n != remove).ToList();
        foreach (var item in items)
        {
            next.RemoveAll(n => n.SameKey(item));
            next.Insert(0, item);
        }
        Replace([.. next]);
    }

    public void Replace(PersonalNote[] items)
    {
        Validate(items);
        _save(items);
        _previous = Notes;
        Notes = items;
    }

    public bool Undo()
    {
        if (_previous == null) return false;
        _save(_previous);
        Notes = _previous;
        _previous = null;
        return true;
    }

    public string Scope(Scene scene) => scene switch
    {
        Scene.Chat => "聊天", Scene.Editor => "开发", Scene.Document => "文档", _ => "通用"
    };

    public PersonalNote[] Relevant(string input, Scene scene, bool chat = false)
    {
        string scope = Scope(scene);
        int Rank(PersonalNote note)
        {
            if (!chat && note.Scope != "全部" && note.Scope != scope) return 0;
            if (input.Contains(note.Name, StringComparison.OrdinalIgnoreCase) ||
                input.Contains(note.Value, StringComparison.OrdinalIgnoreCase)) return 10;
            if (note.Kind is "风格" or "偏好") return note.Scope == scope ? 6 : 4;
            if (note.Kind == "项目" && (chat || scene == Scene.Editor)) return 3;
            if (note.Kind == "专名" && (chat || note.Scope == scope)) return 2;
            return 0;
        }
        return Notes.Select(n => (Note: n, Rank: Rank(n))).Where(x => x.Rank > 0)
            .OrderByDescending(x => x.Rank).Take(12).Select(x => x.Note).ToArray();
    }

    public string Ending(string text, Scene scene, Preferences prefs)
    {
        var scope = Scope(scene);
        var preference = Notes.Where(n => n is { Kind: "偏好", Name: "句尾" } && (n.Scope == "全部" || n.Scope == scope))
            .OrderByDescending(n => n.Scope == scope).FirstOrDefault();
        bool omit = preference?.Value switch
        {
            "省略句号" => true,
            "保留句号" => false,
            _ => prefs.OmitDictationPeriod || prefs.OmitChatPeriod && scene == Scene.Chat
        };
        return omit && text.Length > 1 && text.EndsWith('。') ? text[..^1] : text;
    }

    public string Apply(string raw, Scene scene, Preferences prefs, Writing baseline)
    {
        string scope = Scope(scene);
        var rules = Notes.Where(n => n.Kind is "专名" or "纠错" && (n.Scope == "全部" || n.Scope == scope))
            .OrderByDescending(n => n.Scope == scope)
            .Where(n => raw.Contains(n.Name, StringComparison.OrdinalIgnoreCase))
            .Select(n => new WordRule(n.Name, n.Value)).ToArray();
        if (rules.Length == 0) return Ending(baseline.ApplyDictionary(raw, prefs.CompactMixedText), scene, prefs);
        var combined = prefs.Words.Concat(rules).DistinctBy(w => w.Heard, StringComparer.OrdinalIgnoreCase)
            .Take(Writing.MaxRules);
        return Ending(new Writing(combined, true).ApplyDictionary(raw, prefs.CompactMixedText), scene, prefs);
    }
}
