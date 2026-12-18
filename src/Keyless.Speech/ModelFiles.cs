using System.Security.Cryptography;
using System.Text.Json;

namespace Keyless.Speech;

public static class ModelFiles
{
    public static void Verify(string folder)
    {
        VerifyRecognizer(folder);
        VerifyPunctuation(folder);
    }

    internal static void VerifyRecognizer(string folder)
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
    }

    internal static string VerifyPunctuation(string folder)
    {
        using var stream = typeof(ModelFiles).Assembly.GetManifestResourceStream("models.lock.json")!;
        using var manifest = JsonDocument.Parse(stream);
        const string name = "punctuation.onnx";
        Check(folder, name, manifest.RootElement.GetProperty("punctuation").GetProperty("fileSha256"));
        return Path.Combine(folder, name);
    }

    private static void Check(string folder, string name, JsonElement hash)
    {
        using var file = File.OpenRead(Path.Combine(folder, name));
        if (!SHA256.HashData(file).AsSpan().SequenceEqual(Convert.FromHexString(hash.GetString()!)))
            throw new InvalidDataException($"模型校验失败，文件 {name} 不完整。");
    }
}
