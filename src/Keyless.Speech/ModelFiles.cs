using System.Security.Cryptography;
using System.Text.Json;

namespace Keyless.Speech;

public static class ModelFiles
{
    public static void Verify(string folder)
    {
        using var stream = typeof(ModelFiles).Assembly.GetManifestResourceStream("models.lock.json")!;
        using var manifest = JsonDocument.Parse(stream);
        foreach (var item in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            using var file = File.OpenRead(Path.Combine(folder, name));
            var digest = Convert.ToHexString(SHA256.HashData(file));
            if (digest != item.GetProperty("sha256").GetString())
                throw new InvalidDataException($"模型校验失败，文件 {name} 不完整。");
        }
    }
}
