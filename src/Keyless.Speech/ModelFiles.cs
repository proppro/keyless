using System.Security.Cryptography;
using System.Text.Json;

namespace Keyless.Speech;

public static class ModelFiles
{
    public static void Verify(string folder)
    {
        using var stream = typeof(ModelFiles).Assembly.GetManifestResourceStream("models.lock.json")!;
        using var manifest = JsonDocument.Parse(stream);
        var root = manifest.RootElement;
        var enhanced = Path.Combine(folder, "funasr");
        bool useNano = Directory.Exists(enhanced);
        foreach (var item in root.GetProperty("files").EnumerateArray())
        {
            if (useNano && item.GetProperty("inArchive").GetBoolean()) continue;
            Check(folder, item.GetProperty("name").GetString()!, item.GetProperty("sha256"));
        }
        if (useNano)
            foreach (var item in root.GetProperty("enhanced").GetProperty("files").EnumerateArray())
                Check(enhanced, item.GetProperty("name").GetString()!, item.GetProperty("sha256"));

        Check(folder, "punctuation.onnx", root.GetProperty("punctuation").GetProperty("fileSha256"));
    }

    private static void Check(string folder, string name, JsonElement hash)
    {
        using var file = File.OpenRead(Path.Combine(folder, name));
        if (!SHA256.HashData(file).AsSpan().SequenceEqual(Convert.FromHexString(hash.GetString()!)))
            throw new InvalidDataException($"模型校验失败，文件 {name} 不完整。");
    }
}
