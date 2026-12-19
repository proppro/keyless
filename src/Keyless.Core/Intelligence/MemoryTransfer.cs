using System.Security.Cryptography;
using System.Text.Json;

namespace Keyless.Core;

public static class MemoryTransfer
{
    // Versioned, authenticated backup containing only confirmed notes. No OAuth or ASR credentials.
    public static byte[] Export(PersonalNote[] notes, string password)
    {
        MemoryBook.Validate(notes);
        var data = JsonSerializer.SerializeToUtf8Bytes(notes);
        var buffer = new byte[48 + data.Length];
        "KLM1"u8.CopyTo(buffer);
        RandomNumberGenerator.Fill(buffer.AsSpan(4, 28));
        try
        {
            using var cipher = Cipher(buffer, password);
            cipher.Encrypt(buffer.AsSpan(20, 12), data, buffer.AsSpan(48), buffer.AsSpan(32, 16), buffer.AsSpan(0, 20));
            return buffer;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public static PersonalNote[] Import(byte[] buffer, string password)
    {
        if (buffer.Length is < 50 or > 2_000_000 || !buffer.AsSpan(0, 4).SequenceEqual("KLM1"u8)) throw new InvalidDataException();
        var data = new byte[buffer.Length - 48];
        try
        {
            using var cipher = Cipher(buffer, password);
            cipher.Decrypt(buffer.AsSpan(20, 12), buffer.AsSpan(48), buffer.AsSpan(32, 16), data, buffer.AsSpan(0, 20));
            var notes = JsonSerializer.Deserialize<PersonalNote[]>(data) ?? throw new InvalidDataException();
            MemoryBook.Validate(notes);
            return notes;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private static AesGcm Cipher(byte[] buffer, string password)
    {
        if (password.Length < 10) throw new ArgumentException("备份密码至少 10 位。");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, buffer.AsSpan(4, 16), 600000, HashAlgorithmName.SHA256, 32);
        try { return new AesGcm(key, 16); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // Only take messages explicitly authored by the user from ChatGPT and Codex exports.
    public static string Samples(string text, string extension)
    {
        if (extension is ".json" or ".jsonl")
        {
            var messages = new List<string>();
            void Visit(JsonElement node)
            {
                if (messages.Count >= 100) return;
                if (node.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in node.EnumerateArray()) Visit(child);
                    return;
                }
                if (node.ValueKind != JsonValueKind.Object) return;
                if (node.TryGetProperty("mapping", out var mapping))
                    foreach (var item in mapping.EnumerateObject()) Visit(item.Value);
                if (node.TryGetProperty("message", out var message)) Visit(message);
                if (node.TryGetProperty("payload", out var payload)) Visit(payload);
                var author = node.TryGetProperty("author", out var a) ? a : node;
                if (author.ValueKind != JsonValueKind.Object || !author.TryGetProperty("role", out var role) ||
                    role.GetString() != "user" || !node.TryGetProperty("content", out var content)) return;
                if (content.ValueKind == JsonValueKind.String) { messages.Add(content.GetString()!); return; }
                if (content.ValueKind == JsonValueKind.Object && content.TryGetProperty("parts", out var parts)) content = parts;
                if (content.ValueKind != JsonValueKind.Array) return;
                foreach (var part in content.EnumerateArray())
                    if (part.ValueKind == JsonValueKind.String) messages.Add(part.GetString()!);
                    else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var value) &&
                        value.ValueKind == JsonValueKind.String) messages.Add(value.GetString()!);
            }
            foreach (string part in extension == ".json" ? [text] : text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                using var doc = JsonDocument.Parse(part);
                Visit(doc.RootElement);
            }
            text = string.Join("\n", messages);
        }
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException();
        return text[..Math.Min(11000, text.Length)];
    }
}
