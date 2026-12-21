using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keyless.Core;

namespace Keyless.App;

internal sealed class ProtectedStore<T>(string path) where T : class
{
    public T? Read()
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 4_000_000) throw new InvalidDataException();
        var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public void Save(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            if (encrypted.Length > 4_000_000) throw new InvalidDataException();
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

internal sealed class PersonalSpace(string root)
{
    private ChatPlan? _plan;
    public ChatPlan Plan
    {
        get
        {
            if (_plan != null) return _plan;
            var file = new ProtectedStore<PlanProfiles>(Path.Combine(root, "chatgpt.dat"));
            return _plan = new ChatPlan(file.Read() ?? new(), file.Save);
        }
    }

    private static string AccountId(PlanAccount active) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(active.ClientId + "\n" + active.Subject)));

    internal ProtectedStore<SharedVocabulary> Vocabulary()
    {
        string id = Plan.Profiles.Active is { } active ? AccountId(active) : "local";
        return new(Path.Combine(root, "memory", id + ".learned.dat"));
    }

    public PersonalAI? Open()
    {
        if (Plan.Profiles.Active is not { Allowed: true } active) return null;
        var id = AccountId(active);
        var file = new ProtectedStore<PersonalNote[]>(Path.Combine(root, "memory", id + ".dat"));
        return new PersonalAI(Plan, new MemoryBook(file.Read() ?? [], file.Save));
    }
}
