using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keyless.Core;

// Public native client. The listener is ephemeral, IPv4 loopback only, and never logs the URL.
internal sealed class PlanLogin
{
    internal const string Issuer = "https://auth.openai.com";
    internal const string Resource = "https://api.openai.com/v1";
    internal const string Permission = "chatgpt.tokens.use.direct";
    internal const string Register = "dynamic_agent_client";
    internal static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Random() => Encode(RandomNumberGenerator.GetBytes(32));
    private static byte[] Decode(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));

    internal string State { get; } = Random();
    internal string Nonce { get; } = Random();
    internal string Verifier { get; } = Random();

    internal Uri Authorize(string callback, string hostId, PlanAccount? existing)
    {
        var args = new Dictionary<string, string>
        {
            ["client_id"] = existing?.ClientId ?? Register,
            ["ext_agent_host_id"] = hostId, ["response_type"] = "code", ["redirect_uri"] = callback,
            ["scope"] = "openid profile email offline_access resource.invoke " + Permission,
            ["resource"] = Resource, ["state"] = State, ["nonce"] = Nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)))
        };
        if (existing == null) args["agent_name_hint"] = "Keyless";
        else if (!existing.Allowed) args["prompt"] = "consent";
        return new Uri(Issuer + "/api/accounts/authorize?" +
            string.Join("&", args.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value))));
    }

    internal (string Code, string Client) Callback(string query, string? expected)
    {
        var values = new Dictionary<string, string>();
        foreach (string item in query.TrimStart('?').Split('&'))
        {
            var pair = item.Split('=', 2);
            if (pair.Length != 2 || !values.TryAdd(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair[1])))
                throw new InvalidDataException();
        }
        if (values.GetValueOrDefault("state") != State) throw new InvalidDataException();
        if (values.ContainsKey("error")) throw new PlanException("授权未完成。请在浏览器中允许使用 ChatGPT 订阅。");
        var client = values.GetValueOrDefault("client_id") ?? expected;
        if (string.IsNullOrWhiteSpace(client) || client == Register || client.Length > 300 ||
            expected != null && client != expected || !values.TryGetValue("code", out string? code) ||
            string.IsNullOrWhiteSpace(code)) throw new InvalidDataException();
        return (code, client);
    }

    internal async Task<(string Code, string Client, string Redirect)> BrowserAsync(
        string hostId, PlanAccount? existing, Action<Uri> open, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Server.ExclusiveAddressUse = true;
        listener.Start();
        string host = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        string callback = $"http://{host}/auth/callback";
        open(Authorize(callback, hostId, existing));
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                using var stream = client.GetStream();
                var bytes = new byte[16384];
                int n = 0;
                while (n < bytes.Length && bytes.AsSpan(0, n).IndexOf("\r\n\r\n"u8) < 0)
                {
                    int read = await stream.ReadAsync(bytes.AsMemory(n), timeout.Token);
                    if (read == 0) break;
                    n += read;
                }
                var lines = Encoding.ASCII.GetString(bytes, 0, n).Split("\r\n");
                var request = lines[0].Split(' ');
                if (n == bytes.Length || request.Length != 3 || request[0] != "GET" ||
                    !request[1].StartsWith("/auth/callback?", StringComparison.Ordinal) ||
                    !lines.Contains("Host: " + host, StringComparer.OrdinalIgnoreCase)) continue;
                var result = Callback(request[1][14..], existing?.ClientId);
                try
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n<!doctype html><title>Keyless</title><p>请返回 Keyless 查看登录结果。您可以关闭此页面。</p>"), ct);
                }
                catch (IOException) { }
                return (result.Code, result.Client, callback);
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }

    internal static (string Subject, string Email) Verify(string token, JsonElement keys,
        string client, string? nonce, string? expectedSubject)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) throw new InvalidDataException();
        using var header = JsonDocument.Parse(Decode(parts[0]));
        string? kid = header.RootElement.GetProperty("kid").GetString();
        if (string.IsNullOrEmpty(kid) || header.RootElement.GetProperty("alg").GetString() != "RS256")
            throw new InvalidDataException();
        var key = keys.GetProperty("keys").EnumerateArray().Single(k => k.GetProperty("kid").GetString() == kid);
        if (key.GetProperty("kty").GetString() != "RSA" ||
            key.TryGetProperty("use", out var use) && use.GetString() != "sig" ||
            key.TryGetProperty("alg", out var alg) && alg.GetString() != "RS256") throw new InvalidDataException();
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = Decode(key.GetProperty("n").GetString()!),
            Exponent = Decode(key.GetProperty("e").GetString()!)
        });
        if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
            Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw new InvalidDataException();
        using var body = JsonDocument.Parse(Decode(parts[1]));
        var claims = body.RootElement;
        var audience = claims.GetProperty("aud");
        bool matches = audience.ValueKind == JsonValueKind.Array ?
            audience.EnumerateArray().Any(a => a.GetString() == client) : audience.GetString() == client;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string? subject = claims.GetProperty("sub").GetString();
        if (!matches || string.IsNullOrWhiteSpace(subject) || expectedSubject != null && subject != expectedSubject ||
            claims.GetProperty("iss").GetString() != Issuer || claims.GetProperty("exp").GetInt64() <= now ||
            claims.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now + 60 ||
            claims.TryGetProperty("azp", out var azp) && azp.GetString() != client ||
            audience.ValueKind == JsonValueKind.Array && audience.GetArrayLength() > 1 && !claims.TryGetProperty("azp", out _) ||
            nonce != null && claims.GetProperty("nonce").GetString() != nonce)
            throw new PlanException("无法确认登录身份，请重试或添加其他账户。");
        return (subject, claims.TryGetProperty("email", out var email) ? email.GetString() ?? "" : "");
    }
}
