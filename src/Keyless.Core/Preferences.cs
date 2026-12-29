using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keyless.Core;

public enum Shortcut { CtrlAltSpace, CtrlAltV, CtrlShiftSpace, F8, F9 }
public enum ActivationMode { Toggle, Hold }
public enum SpeechLanguage { Mandarin, Auto }

public enum DictationKey { RightControl, F8, Mouse4, Mouse5 }
public enum DictationMode { Smart, Original, Structured }
public enum Scene { General, Chat, Document, Editor }
public enum SentenceEnd { Default, KeepPeriod, OmitPeriod }
public enum AppTheme { Light, Dark, Warm }
public enum CapsuleStyle { Porcelain01, Ribbon02, Frosted06, Slim08, Companion }
public enum CapsuleColor { White, Black }

public sealed record Preferences
{
    public WritingStyle Style { get; init; } = WritingStyle.Natural;
    public Shortcut Shortcut { get; init; } = Shortcut.CtrlAltSpace;
    public ActivationMode Trigger { get; init; } = ActivationMode.Toggle;
    public SpeechLanguage Language { get; init; } = SpeechLanguage.Mandarin;
    public bool InsertAtCursor { get; init; } = true;
    public DictationMode Mode { get; init; }
    public bool SimplifySpeech { get; init; } = true;
    public bool GroupLists { get; init; } = true;
    public bool SplitParagraphs { get; init; } = true;
    public DictationKey CloudKey { get; init; }
    public bool CollectStats { get; init; } = true;
    // Zero follows the window size. Dragging the divider saves a preferred width in DIPs.
    public int SidebarWidth { get; init; }
    public bool CompactSidebar { get; init; }
    public bool ReduceMotion { get; init; }
    public bool StartExpanded { get; init; }
    public bool VoiceCommands { get; init; }
    public bool UsePaste { get; init; }
    [JsonIgnore] public IReadOnlyDictionary<string, int>? SessionWeights { get; init; }
    public string[] SharedNames { get; init; } = [];
    public bool OmitDictationPeriod { get; init; }
    public bool OmitChatPeriod { get; init; }
    public bool CompactMixedText { get; init; }
    public bool PrepareInput { get; init; } = true;
    public string Device { get; init; } = "";
    public bool TechnicalTerms { get; init; } = true;
    public bool CleanSpeech { get; init; } = true;
    public bool LearnSelection { get; init; }
    public SentenceEnd GeneralEnd { get; init; }
    public SentenceEnd ChatEnd { get; init; }
    public SentenceEnd DocumentEnd { get; init; }
    public SentenceEnd EditorEnd { get; init; }
    public bool WeChatStyle { get; init; }
    public bool WordStyle { get; init; }
    public bool EditorStyle { get; init; }
    public AppTheme Theme { get; init; } = AppTheme.Light;
    public CapsuleStyle Capsule { get; init; } = CapsuleStyle.Porcelain01;
    public CapsuleColor CapsuleTone { get; init; } = CapsuleColor.White;
    public bool AutoStyleLearning { get; init; } = true;
    public bool LocalVadTrim { get; init; } = true;
    public int HistoryRetentionDays { get; init; } = 30;
    public int ContextMode { get; init; } = 0;
    public string GptReasoningEffort { get; init; } = "low";
    public bool GlobalSelectionPill { get; init; } = true;
    public bool EnableCursorContextL2 { get; init; } = false;
    public string RememberShortcut { get; init; } = "Ctrl+Alt+Shift+R";

    public static Scene SceneFor(string processName) => processName.ToLowerInvariant() switch
    {
        "wechat" or "weixin" or "wecom" or "wxwork" or "qq" or "qqnt" or "telegram" or "slack" => Scene.Chat,
        "winword" or "wps" => Scene.Document,
        "codex" or "antigravity" or "code" or "code - insiders" or "devenv" or "cursor" or "windsurf" => Scene.Editor,
        _ => Scene.General
    };

    public WritingStyle StyleFor(string processName) => StyleFor(SceneFor(processName));

    public WritingStyle StyleFor(Scene scene) => Style == WritingStyle.Verbatim ? Style : scene switch
    {
        Scene.Chat when WeChatStyle => WritingStyle.Chat,
        Scene.Document when WordStyle => WritingStyle.Natural,
        Scene.Editor when EditorStyle => WritingStyle.Verbatim,
        _ => Style
    };

    public SentenceEnd Ending(Scene scene) => scene switch
    {
        Scene.Chat => ChatEnd, Scene.Document => DocumentEnd, Scene.Editor => EditorEnd, _ => GeneralEnd
    };

    public Preferences WithEnding(Scene scene, SentenceEnd end) => scene switch
    {
        Scene.Chat => this with { ChatEnd = end }, Scene.Document => this with { DocumentEnd = end },
        Scene.Editor => this with { EditorEnd = end }, _ => this with { GeneralEnd = end }
    };

    public string Compose(Writing writer, string raw, WritingStyle style, Scene scene)
    {
        var effective = style == WritingStyle.Chat && Ending(scene) == SentenceEnd.KeepPeriod
            ? WritingStyle.Natural : style;
        var text = writer.Format(raw, effective, CleanSpeech, spaceTerms: TechnicalTerms);
        if (style == WritingStyle.Verbatim || text.Length == 0) return text;
        return Ending(scene) switch
        {
            SentenceEnd.OmitPeriod when text.Length > 1 && text.EndsWith('。') => text[..^1],
            SentenceEnd.KeepPeriod when text[^1] is >= '一' and <= '鿿' => text + "。",
            _ => text
        };
    }

    public WordRule[] Words { get; init; } = [];

    public Preferences WithWords(WordRule[] words) => this with
    {
        Words = words,
        SharedNames = SharedNames.Where(name => words.Any(w => w.Written == name)).ToArray()
    };

    public string FinalizeDictation(Writing writer, string raw, Scene scene)
    {
        string text = writer.ApplyDictionary(raw, CompactMixedText);
        return (OmitDictationPeriod || OmitChatPeriod && scene == Scene.Chat) &&
            text.Length > 1 && text.EndsWith('。') ? text[..^1] : text;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(CloudKey) || !Enum.IsDefined(Mode) || !Enum.IsDefined(Style) || !Enum.IsDefined(Shortcut) || !Enum.IsDefined(Trigger)
            || !Enum.IsDefined(Language) || Device is null || Device.Length > 256 || Words is null)
            throw new ArgumentException("设置格式无效。");
        if (!Enum.IsDefined(GeneralEnd) || !Enum.IsDefined(ChatEnd) ||
            !Enum.IsDefined(DocumentEnd) || !Enum.IsDefined(EditorEnd))
            throw new ArgumentException("句号偏好无效。");
        if (!Enum.IsDefined(Theme) || !Enum.IsDefined(Capsule) || !Enum.IsDefined(CapsuleTone))
            throw new ArgumentException("界面与胶囊外观设置无效。");
        Writing.ValidateRules(Words);
        if (SharedNames is null || SharedNames.Length > Writing.MaxRules)
            throw new ArgumentException("热词无效，请核对词典。");
        if (SharedNames.Length == 0) return;
        var spellings = Words.Select(rule => rule.Written).ToHashSet(StringComparer.Ordinal);
        if (SharedNames.Any(name => !QwenRealtime.ValidName(name) || !spellings.Contains(name)))
            throw new ArgumentException("热词无效，请核对词典。");
    }
}

/// <summary>Preferences and vocabulary only. Personal samples use a separate protected store.</summary>
public sealed class PreferencesStore(string path)
{
    public string LibraryPath => Path.ChangeExtension(path, ".personal.dat");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public Preferences Load(out bool recoveredDefaults)
    {
        recoveredDefaults = false;
        // A saved opt-out in an earlier release must survive upgrades.
        if (!File.Exists(path)) return new Preferences { WeChatStyle = true, WordStyle = true, EditorStyle = true };
        try
        {
            if (new FileInfo(path).Length > 512 * 1024) throw new JsonException();
            var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path), Json)
                ?? throw new JsonException();
            settings.Validate();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            recoveredDefaults = true;
            return new Preferences();
        }
    }

    public void Save(Preferences settings)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(settings, Json));
            File.Move(staging, path, true);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }
}
