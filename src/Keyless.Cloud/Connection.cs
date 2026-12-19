using System.Security.Cryptography;
using System.Text.Json;
using Keyless.Core;

namespace Keyless.App;

internal sealed class Connection
{
    public required string Workspace { get; init; }
    public required string SpeechKey { get; init; }

    public QwenRealtime CreateSpeech()
    {
        if (Workspace == null || SpeechKey == null) throw new InvalidDataException();
        return new QwenRealtime(Workspace, SpeechKey, shareWords: false, cleanSpeech: true);
    }
}

internal sealed class ConnectionStore(string path)
{
    public static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or InvalidDataException or ArgumentException or JsonException;
    private static byte[] Protect(byte[] bytes) =>
        ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(byte[] bytes) =>
        ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);

    public Connection? Read()
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException();
        var bytes = Unprotect(File.ReadAllBytes(path));
        try
        {
            var value = JsonSerializer.Deserialize<Connection>(bytes) ?? throw new InvalidDataException();
            _ = value.CreateSpeech();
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
        _ = value.CreateSpeech();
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
