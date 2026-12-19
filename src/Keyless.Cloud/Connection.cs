using System.Security.Cryptography;
using System.Text.Json;
using Keyless.Core;

namespace Keyless.App;

internal sealed class Connection
{
    public bool Qwen { get; init; }
    public string Workspace { get; init; } = "";
    public string SpeechKey { get; init; } = "";
    public TextProvider Text { get; init; }
    public string TextKey { get; init; } = "";
    public bool Automatic { get; init; }

    public ISpeechApi CreateSpeech() => Qwen ? new QwenRealtime(Workspace, SpeechKey, false) : new OpenAiSpeech(SpeechKey);
    public OnlinePolish? CreatePolish() => Text == TextProvider.None ? null :
        new OnlinePolish(Text, !Qwen && Text == TextProvider.OpenAI ? SpeechKey : TextKey);

    public void Validate()
    {
        if (Workspace == null || SpeechKey == null || TextKey == null || !Enum.IsDefined(Text) ||
            Text == TextProvider.None && Automatic) throw new InvalidDataException();
        _ = CreateSpeech();
        _ = CreatePolish();
    }
}

internal sealed class ConnectionStore(string path)
{
    public static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or InvalidDataException or ArgumentException or JsonException;
    internal static byte[] Protect(byte[] bytes) =>
        ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
    internal static byte[] Unprotect(byte[] bytes) =>
        ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);

    public Connection? Read()
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException();
        var bytes = Unprotect(File.ReadAllBytes(path));
        try
        {
            var value = JsonSerializer.Deserialize<Connection>(bytes) ?? throw new InvalidDataException();
            value.Validate();
            return value;
        }
        finally { Array.Clear(bytes); }
    }

    public void Write(Connection? value)
    {
        if (value == null)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        value.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            File.WriteAllBytes(temporary, Protect(bytes));
            File.Move(temporary, path, true);
        }
        finally
        {
            Array.Clear(bytes);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
