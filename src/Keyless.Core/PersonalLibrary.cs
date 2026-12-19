using System.Text;
using System.Text.Json;

namespace Keyless.Core;

/// <summary>One explicitly confirmed example, scoped to the scene and writing mode.</summary>
public sealed record PersonalPhrase(string Source, string Preferred, Scene Scene, WritingStyle Style, DateTimeOffset Created)
{
    public string Scope => PersonalLibrary.Scope(Scene, Style);
}

public sealed record HistoryEntry(string Source, string Text, Scene Scene, WritingStyle Style, DateTimeOffset Created)
{
    public string Scope => PersonalLibrary.Scope(Scene, Style);
}

/// <summary>Immutable snapshots. No global fuzzy matching of personal phrases.</summary>
public sealed record PersonalLibrary
{
    public const int PhraseLimit = 200;
    public const int HistoryLimit = 50;
    public const int PhraseLength = 512;
    public const int HistoryLength = 8000;

    public bool Paused { get; init; }
    public bool KeepHistory { get; init; }
    public PersonalPhrase[] Phrases { get; init; } = [];
    public HistoryEntry[] History { get; init; } = [];

    public static string Scope(Scene scene, WritingStyle style)
    {
        string label = scene switch
        {
            Scene.Chat => "聊天软件", Scene.Document => "文档", Scene.Editor => "编辑器", _ => "普通听写"
        };
        return label + " · " + (style switch
        {
            WritingStyle.Chat => "聊天", WritingStyle.Verbatim => "原话", _ => "自然"
        });
    }

    // Trim outer whitespace only. Even punctuation, case or a single digit can change meaning.
    private static string Key(string source) => source.Trim().Normalize(NormalizationForm.FormC);

    public PersonalLibrary Remember(string source, string preferred, Scene scene, WritingStyle style)
    {
        source = Key(source);
        preferred = preferred.Trim();
        if (style == WritingStyle.Verbatim || !Enum.IsDefined(scene) || !Enum.IsDefined(style))
            throw new ArgumentException("请在自然或聊天模式中记住写法。");
        if (source.Length is < 2 or > PhraseLength || preferred.Length is < 1 or > PhraseLength ||
            !TextDelivery.CanType(source) || !TextDelivery.CanType(preferred))
            throw new ArgumentException("请使用单行文字，原话至少两个字符，每栏最多 512 字。");
        if (source == preferred) throw new ArgumentException("请先把原话改为想记住的写法。");
        var retained = Phrases.Where(p => p.Scene != scene || p.Style != style || p.Source != source).ToArray();
        if (retained.Length >= PhraseLimit) throw new ArgumentException("记忆已满。请先删除不再需要的写法。");
        return this with { Phrases = [new(source, preferred, scene, style, DateTimeOffset.UtcNow), .. retained] };
    }

    public DictationPlan Recall(DictationPlan plan, string source, Scene scene, WritingStyle style)
    {
        if (Paused || style == WritingStyle.Verbatim || plan.Review != ReviewReason.None ||
            source.Length > PhraseLength || !TextDelivery.CanType(source) || Phrases.Length == 0) return plan;
        var key = Key(source);
        var found = Phrases.FirstOrDefault(p => p.Scene == scene && p.Style == style && p.Source == key);
        return found == null ? plan : new(found.Preferred, ReviewReason.Memory);
    }

    public PersonalLibrary Record(string source, string text, Scene scene, WritingStyle style)
    {
        if (!KeepHistory || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(text) ||
            source.Length > HistoryLength || text.Length > HistoryLength) return this;
        return this with { History = [new(source, text, scene, style, DateTimeOffset.UtcNow), .. History.Take(HistoryLimit - 1)] };
    }

    public PersonalLibrary WithHistory(bool enabled) => this with
    {
        KeepHistory = enabled, History = enabled ? History : []
    };

    public void Validate()
    {
        if (Phrases is null || History is null || Phrases.Length > PhraseLimit || History.Length > HistoryLimit ||
            !KeepHistory && History.Length != 0) throw new InvalidDataException();
        var seen = new HashSet<(Scene, WritingStyle, string)>();
        foreach (var p in Phrases)
        {
            if (p == null || p.Source == null || p.Preferred == null || !Enum.IsDefined(p.Scene) ||
                p.Style is not (WritingStyle.Chat or WritingStyle.Natural) || p.Source.Length is < 2 or > PhraseLength ||
                p.Preferred.Length > PhraseLength || !TextDelivery.CanType(p.Source) || !TextDelivery.CanType(p.Preferred) ||
                !seen.Add((p.Scene, p.Style, p.Source))) throw new InvalidDataException();
        }
        if (History.Any(h => h == null || !Enum.IsDefined(h.Scene) || !Enum.IsDefined(h.Style) ||
            string.IsNullOrWhiteSpace(h.Source) || string.IsNullOrWhiteSpace(h.Text) ||
            h.Source.Length > HistoryLength || h.Text.Length > HistoryLength)) throw new InvalidDataException();
    }

    // History is intentionally excluded from export.
    public IEnumerable<string> ExportExamples() => Phrases.Select(p => JsonSerializer.Serialize(new
    {
        input = p.Source, output = p.Preferred, scene = p.Scene.ToString(), style = p.Style.ToString()
    }));
}

/// <summary>Only encrypted bytes enter the staging file. The Windows host supplies DPAPI.</summary>
public sealed class LibraryStore(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    public PersonalLibrary Load()
    {
        if (!File.Exists(path)) return new();
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException();
        var data = unprotect(File.ReadAllBytes(path));
        try
        {
            var book = JsonSerializer.Deserialize<PersonalLibrary>(data, Json) ?? throw new InvalidDataException();
            book.Validate();
            return book;
        }
        finally { Array.Clear(data); }
    }

    public void Save(PersonalLibrary book)
    {
        book.Validate();
        if (book.Phrases.Length == 0 && !book.KeepHistory && !book.Paused)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var data = JsonSerializer.SerializeToUtf8Bytes(book, Json);
        try
        {
            var encrypted = protect(data);
            if (encrypted.Length > MaxBytes) throw new InvalidDataException();
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally
        {
            Array.Clear(data);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
