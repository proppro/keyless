using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keyless.Core;

public enum Shortcut { CtrlAltSpace, CtrlAltV, CtrlShiftSpace, F8, F9 }
public enum ActivationMode { Toggle, Hold }
public enum SpeechLanguage { Mandarin, Auto }

public sealed record Preferences
{
    public WritingStyle Style { get; init; } = WritingStyle.Natural;
    public Shortcut Shortcut { get; init; } = Shortcut.CtrlAltSpace;
    public ActivationMode Trigger { get; init; } = ActivationMode.Toggle;
    public SpeechLanguage Language { get; init; } = SpeechLanguage.Mandarin;
    public bool InsertAtCursor { get; init; } = true;
    public string Device { get; init; } = "";
    public bool TechnicalTerms { get; init; } = true;
    public bool WeChatStyle { get; init; }
    public bool WordStyle { get; init; }
    public bool EditorStyle { get; init; }

    public WritingStyle StyleFor(string processName)
    {
        if (Style == WritingStyle.Verbatim) return Style;
        return processName.ToLowerInvariant() switch
        {
            "wechat" or "weixin" when WeChatStyle => WritingStyle.Chat,
            "winword" when WordStyle => WritingStyle.Natural,
            "code" or "code - insiders" or "devenv" or "cursor" when EditorStyle => WritingStyle.Verbatim,
            _ => Style
        };
    }

    public WordRule[] Words { get; init; } = [];

    public void Validate()
    {
        if (!Enum.IsDefined(Style) || !Enum.IsDefined(Shortcut) || !Enum.IsDefined(Trigger)
            || !Enum.IsDefined(Language) || Device is null || Device.Length > 256 || Words is null)
            throw new ArgumentException("设置格式无效。");
        _ = new Writing(Words);
    }
}

/// <summary>The only persistent application data. No transcript or recording fields.</summary>
public sealed class PreferencesStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public Preferences Load(out bool recoveredDefaults)
    {
        recoveredDefaults = false;
        if (!File.Exists(path)) return new Preferences();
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
