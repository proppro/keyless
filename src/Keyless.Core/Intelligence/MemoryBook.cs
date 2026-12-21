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
    // Retain only one compiled rule set per book. Never cache the user's utterance.
    private sealed record Compiled(WordRule[] Words, PersonalNote[] Matches, Writing Writer);
    private Compiled? _last;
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
        _last = null;
        _previous = Notes;
        Notes = items;
    }

    public bool Undo()
    {
        if (_previous == null) return false;
        _save(_previous);
        _last = null;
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
                note.Name != note.Value && input.Contains(note.Value, StringComparison.OrdinalIgnoreCase)) return 10;
            if (note.Kind is "风格" or "偏好") return note.Scope == scope ? 6 : 4;
            if (note.Kind == "项目" && (chat || scene == Scene.Editor)) return 3;
            if (note.Kind == "专名" && (chat || note.Scope == scope)) return 2;
            return 0;
        }
        // Bounded, stable top twelve. Earlier notes win ties, as with OrderByDescending.
        Span<(int Index, int Rank)> best = stackalloc (int, int)[12];
        int count = 0;
        for (int i = 0; i < Notes.Length; i++)
        {
            int rank = Rank(Notes[i]);
            if (rank == 0 || count == best.Length && best[^1].Rank >= rank) continue;
            int pos = Math.Min(count, best.Length - 1);
            while (pos > 0 && best[pos - 1].Rank < rank)
            {
                best[pos] = best[pos - 1];
                pos--;
            }
            best[pos] = (i, rank);
            if (count < best.Length) count++;
        }
        var result = new PersonalNote[count];
        for (int i = 0; i < count; i++) result[i] = Notes[best[i].Index];
        return result;
    }

    public string Ending(string text, Scene scene, Preferences prefs)
    {
        var scope = Scope(scene);
        PersonalNote? preference = null;
        foreach (var note in Notes)
        {
            if (note is not { Kind: "偏好", Name: "句尾" }) continue;
            if (note.Scope == scope) { preference = note; break; }
            if (note.Scope == "全部") preference ??= note;
        }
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
        // Match first. Building all rules up front would change alias generation,
        // scene priority and which entries survive the dictionary size limit.
        Span<int> hits = stackalloc int[Notes.Length];
        int count = 0;
        for (int i = 0; i < Notes.Length; i++)
        {
            var note = Notes[i];
            if (note.Kind is "专名" or "纠错" && (note.Scope == "全部" || note.Scope == scope)
                && raw.Contains(note.Name, StringComparison.OrdinalIgnoreCase)) hits[count++] = i;
        }
        var writer = count == 0 ? baseline : Compile(hits[..count], scope, prefs.Words);
        return Ending(writer.ApplyDictionary(raw, prefs.CompactMixedText), scene, prefs);
    }

    private Writing Compile(ReadOnlySpan<int> hits, string scope, WordRule[] words)
    {
        var last = _last;
        bool reuse = last != null && last.Matches.Length == hits.Length &&
            last.Words.AsSpan().SequenceEqual(words);
        int index = 0;
        Span<int> ordered = stackalloc int[hits.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (int hit in hits)
            {
                if ((Notes[hit].Scope == scope) != (pass == 0)) continue;
                if (reuse && last!.Matches[index] != Notes[hit]) reuse = false;
                ordered[index++] = hit;
            }
        }
        if (reuse) return last!.Writer;
        var matches = new PersonalNote[index];
        for (int i = 0; i < index; i++) matches[i] = Notes[ordered[i]];
        var combined = words.Concat(matches.Select(n => new WordRule(n.Name, n.Value)))
            .DistinctBy(w => w.Heard, StringComparer.OrdinalIgnoreCase).Take(Writing.MaxRules);
        var writer = new Writing(combined, true);
        _last = new((WordRule[])words.Clone(), matches, writer);
        return writer;
    }
}
