using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keyless.Core;

public sealed record QuotaWindow(int Minutes, double Remaining, DateTimeOffset? Reset);
public sealed record CodexQuota(QuotaWindow Primary, QuotaWindow? Secondary, DateTimeOffset ReadAt)
{
    // Used only to distinguish the two signed-in accounts in the settings view.
    public string? AccountEmail { get; init; }

    internal static CodexQuota Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object &&
            byId.TryGetProperty("codex", out var codex)) limits = codex;
        if (limits.TryGetProperty("limitId", out var id) && id.GetString() is not (null or "codex"))
            throw new InvalidDataException("Unexpected quota provider.");

        QuotaWindow? Window(string key)
        {
            if (!limits.TryGetProperty(key, out var window) || window.ValueKind == JsonValueKind.Null) return null;
            double used = window.GetProperty("usedPercent").GetDouble();
            if (!(used is >= 0 and <= 100)) throw new InvalidDataException();
            var duration = window.TryGetProperty("windowDurationMins", out var minutes) && minutes.ValueKind == JsonValueKind.Number
                ? minutes.GetInt32() : 0;
            DateTimeOffset? reset = window.TryGetProperty("resetsAt", out var unix) && unix.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeSeconds(unix.GetInt64()) : null;
            return new(duration, 100 - used, reset);
        }
        var first = Window("primary");
        var second = Window("secondary");
        return new(first ?? second ?? throw new InvalidDataException(), first == null ? null : second, DateTimeOffset.UtcNow);
    }

    // The official CLI owns authentication. Do not read token files or start a conversation.
    public static async Task<CodexQuota> ReadAsync(string executable, CancellationToken ct)
    {
        using var child = Process.Start(new ProcessStartInfo(executable, "app-server --listen stdio://")
        {
            WorkingDirectory = Path.GetTempPath(), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        }) ?? throw new InvalidOperationException();
        var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        async Task<JsonElement> Receive(int id)
        {
            while (await child.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (!root.TryGetProperty("id", out var n) || n.ValueKind != JsonValueKind.Number || n.GetInt32() != id) continue;
                if (!root.TryGetProperty("result", out var result)) throw new InvalidDataException();
                return result.Clone();
            }
            throw new EndOfStreamException();
        }
        try
        {
            child.StandardInput.AutoFlush = true;
            await child.StandardInput.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"keyless","version":"1","title":"Keyless"}}}""");
            await Receive(1);
            await child.StandardInput.WriteLineAsync("""{"method":"initialized"}""");
            await child.StandardInput.WriteLineAsync("""{"id":2,"method":"account/rateLimits/read","params":{}}""");
            var quota = Parse(await Receive(2));
            try
            {
                await child.StandardInput.WriteLineAsync("""{"id":3,"method":"account/read","params":{"refreshToken":false}}""");
                var identity = await Receive(3).WaitAsync(TimeSpan.FromSeconds(2), ct);
                if (identity.TryGetProperty("account", out var owner) && owner.ValueKind == JsonValueKind.Object &&
                    owner.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.String)
                    return quota with { AccountEmail = email.GetString() };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or JsonException) { }
            return quota;
        }
        finally
        {
            try { child.StandardInput.Close(); } catch (IOException) { }
            using var grace = new CancellationTokenSource(1000);
            try { await child.WaitForExitAsync(grace.Token); }
            catch (OperationCanceledException) { if (!child.HasExited) child.Kill(true); }
            try { await drain; } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }
}

public sealed record DoubaoBill(string Period, decimal Voice, decimal Text, int Matched, DateTimeOffset ReadAt)
{
    public decimal Amount => Voice + Text;
}

public static class VolcBilling
{
    private const string Host = "billing.volcengineapi.com";
    private const string Query = "Action=ListBillOverviewByProd&Version=2022-01-01";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal static HttpRequestMessage Request(string access, string secret, string period, int offset, DateTimeOffset time)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { BillPeriod = period, Offset = offset, Limit = 300, NeedRecordNum = 1 });
        var date = time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = date[..8] + "/cn-north-1/billing/request";
        const string signed = "content-type;host;x-content-sha256;x-date";
        static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
        var hash = Hash(body);
        var headers = $"content-type:application/json\nhost:{Host}\nx-content-sha256:{hash}\nx-date:{date}\n";
        var canonical = $"POST\n/\n{Query}\n{headers}\n{signed}\n{hash}";
        var toSign = $"HMAC-SHA256\n{date}\n{scope}\n{Hash(Encoding.UTF8.GetBytes(canonical))}";
        byte[] key = Encoding.UTF8.GetBytes(secret);
        string signature;
        try
        {
            foreach (var part in scope.Split('/'))
            {
                byte[] next = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
                CryptographicOperations.ZeroMemory(key);
                key = next;
            }
            signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
        }
        finally { CryptographicOperations.ZeroMemory(key); }

        var request = new HttpRequestMessage(HttpMethod.Post, $"https://{Host}/?{Query}") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("X-Date", date);
        request.Headers.Add("X-Content-Sha256", hash);
        // Volcengine uses a semicolon-delimited SignedHeaders attribute outside the generic .NET auth grammar.
        if (access.Length == 0 || !access.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            !request.Headers.TryAddWithoutValidation("Authorization", $"HMAC-SHA256 Credential={access}/{scope}, SignedHeaders={signed}, Signature={signature}"))
            throw new InvalidDataException();
        return request;
    }

    public static string CurrentPeriod => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static Task<DoubaoBill> ReadAsync(string access, string secret, CancellationToken ct) =>
        ReadPagesAsync(Client, access, secret, CurrentPeriod, ct);

    internal static async Task<DoubaoBill> ReadPagesAsync(HttpClient client, string access, string secret, string period, CancellationToken ct)
    {
        int offset = 0, matched = 0;
        decimal voice = 0, text = 0;
        while (true)
        {
            using var request = Request(access, secret, period, offset, DateTimeOffset.UtcNow);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var root = json.RootElement;
            if (root.TryGetProperty("ResponseMetadata", out var meta) && meta.TryGetProperty("Error", out var error) &&
                error.ValueKind == JsonValueKind.Object) throw new InvalidDataException();
            var result = root.GetProperty("Result");
            var list = result.GetProperty("List");
            int total = result.GetProperty("Total").GetInt32();
            if (total < 0 || result.TryGetProperty("Offset", out var start) && start.GetInt32() != offset)
                throw new InvalidDataException();
            foreach (var item in list.EnumerateArray())
            {
                if (item.GetProperty("BillPeriod").GetString() != period) throw new InvalidDataException();
                string name = item.GetProperty("ProductZh").GetString() ?? "";
                bool speech = name.Contains("豆包语音") || name is "语音技术" or "语音技术服务" or "语音识别";
                bool model = name.Contains("豆包大模型") || name.Contains("豆包语言模型") || name.StartsWith("豆包文本")
                    || name.StartsWith("豆包-Seed", StringComparison.OrdinalIgnoreCase);
                if (!speech && !model) continue;
                if (item.TryGetProperty("Currency", out var currency) && currency.GetString() is not ("CNY" or "RMB"))
                    throw new InvalidDataException();
                var amount = decimal.Parse(item.GetProperty("PayableAmount").ToString(),
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                if (speech) voice += amount;
                else text += amount;
                matched++;
            }
            offset += list.GetArrayLength();
            if (offset == total) return new(period, voice, text, matched, DateTimeOffset.UtcNow);
            if (offset > total || list.GetArrayLength() == 0) throw new InvalidDataException();
            await Task.Delay(225, ct);
        }
    }
}
