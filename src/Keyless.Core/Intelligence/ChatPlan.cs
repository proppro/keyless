using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keyless.Core;

public sealed class PlanException(string message) : Exception(message)
{
    public static string Explain(Exception error) => error switch
    {
        PlanException known => known.Message,
        OperationCanceledException => "ChatGPT 请求已取消或超时。",
        HttpRequestException => "无法连接 ChatGPT，请检查网络。",
        _ => "无法完成 ChatGPT 请求，请检查登录和本机存储。"
    };
}

public sealed class PlanAccount
{
    public required string ClientId { get; init; }
    public required string Subject { get; init; }
    public string Email { get; init; } = "";
    public string Identity { get; init; } = "";
    public string Access { get; init; } = "";
    public string Refresh { get; init; } = "";
    public string Scopes { get; init; } = "";
    public DateTimeOffset Expires { get; init; }
    public string Model { get; set; } = "";
    [JsonIgnore] public bool Allowed => Access.Length != 0 && Scopes.Split(' ').Contains(PlanLogin.Permission);
    [JsonIgnore] public string Label => (Email.Length > 0 ? Email : "ChatGPT") + " · " + ClientId[^Math.Min(ClientId.Length, 6)..];
}

public sealed class PlanProfiles
{
    public string Host { get; init; } = "urn:uuid:" + Guid.NewGuid().ToString();
    public PlanAccount[] Accounts { get; init; } = [];
    public string? ActiveId { get; init; }
    [JsonIgnore] public PlanAccount? Active => Accounts.SingleOrDefault(a => a.ClientId == ActiveId);
}

public interface IPlanText
{
    Task<string> AskAsync(string instructions, string content, CancellationToken ct);
}

// Each credential set belongs to one issued client ID and one validated OpenID subject.
// There is deliberately no API-key path, shell, Codex credential reader or provider fallback.
public sealed class ChatPlan : IPlanText
{
    private readonly HttpClient _http;
    private readonly Action<PlanProfiles> _save;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly HashSet<string> _noReasoningModels = new(StringComparer.OrdinalIgnoreCase);
    private string _reasoningEffort = "low";
    public string ReasoningEffort
    {
        get => _reasoningEffort;
        set => _reasoningEffort = NormalizeReasoningEffort(value);
    }
    public static string NormalizeReasoningEffort(string? effort) => effort?.Trim().ToLowerInvariant() switch
    {
        "medium" => "medium",
        "high" => "high",
        _ => "low"
    };
    public PlanProfiles Profiles { get; private set; }
    public event Action<string, long, double?>? UsageReceived;
    public bool Ready => Profiles.Active is { Allowed: true, Model.Length: > 0 };
    private const string Token = PlanLogin.Issuer + "/api/accounts/oauth/token";
    private static readonly HttpClient Transport = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 4_000_000
    };

    public ChatPlan(PlanProfiles profiles, Action<PlanProfiles> save) : this(profiles, save, Transport) { }
    internal ChatPlan(PlanProfiles profiles, Action<PlanProfiles> save, HttpClient http)
    {
        Profiles = profiles;
        _save = save;
        _http = http;
    }

    private void Commit(PlanAccount account, bool active = true)
    {
        var next = new PlanProfiles
        {
            Host = Profiles.Host,
            Accounts = [.. Profiles.Accounts.Where(a => a.ClientId != account.ClientId), account],
            ActiveId = active ? account.ClientId : Profiles.ActiveId == account.ClientId ? null : Profiles.ActiveId
        };
        _save(next);
        Profiles = next;
    }

    public async Task LoginAsync(PlanAccount? previous, Action<Uri> open, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _save(Profiles);
            var login = new PlanLogin();
            var callback = await login.BrowserAsync(Profiles.Host, previous, open, ct);
            var prior = Profiles.Accounts.SingleOrDefault(p => p.ClientId == callback.Client);
            var account = await ExchangeAsync(new()
            {
                ["grant_type"] = "authorization_code", ["code"] = callback.Code,
                ["code_verifier"] = login.Verifier, ["redirect_uri"] = callback.Redirect,
                ["client_id"] = callback.Client
            }, login.Nonce, prior, ct);
            ct.ThrowIfCancellationRequested();
            Models = [];
            Commit(account);
            if (!account.Allowed) throw new PlanException("已登录，但未授权订阅用量。请重新授权。");
            await DiscoverAsync(account, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<PlanAccount> ExchangeAsync(Dictionary<string, string> form, string? nonce, PlanAccount? prior, CancellationToken ct)
    {
        form["resource"] = PlanLogin.Resource;
        using var response = await _http.PostAsync(Token, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode) throw new PlanException("登录已失效或授权失败，请重新登录。");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        string Read(string name, string fallback = "") => body.TryGetProperty(name, out var item) ? item.GetString() ?? fallback : fallback;
        var client = form["client_id"];
        var identity = Read("id_token");
        string subject = prior?.Subject ?? "", email = prior?.Email ?? "";
        if (nonce != null || identity.Length > 0)
        {
            var jwks = await _http.GetFromJsonAsync<JsonElement>(PlanLogin.Issuer + "/.well-known/jwks.json", ct);
            (subject, email) = PlanLogin.Verify(identity, jwks, client, nonce, prior?.Subject);
        }
        int duration = body.GetProperty("expires_in").GetInt32();
        if (string.IsNullOrWhiteSpace(subject) || !Read("token_type").Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || duration <= 0 || string.IsNullOrWhiteSpace(Read("access_token"))) throw new InvalidDataException();
        return new PlanAccount
        {
            ClientId = client, Subject = subject, Email = email,
            Access = Read("access_token"), Identity = identity.Length > 0 ? identity : prior?.Identity ?? "",
            Refresh = Read("refresh_token", nonce == null ? prior?.Refresh ?? "" : ""),
            Scopes = Read("scope", nonce == null ? prior?.Scopes ?? "" : ""),
            Expires = DateTimeOffset.UtcNow.AddSeconds(duration),
            Model = nonce == null ? prior?.Model ?? "" : ""
        };
    }

    private async Task<PlanAccount> ActiveAsync(CancellationToken ct)
    {
        var account = Profiles.Active;
        if (account?.Allowed != true) throw new PlanException("请先授权使用 ChatGPT 订阅。");
        if (account.Expires <= DateTimeOffset.UtcNow.AddMinutes(2))
        {
            if (account.Refresh.Length == 0) throw new PlanException("请重新登录 ChatGPT。");
            account = await ExchangeAsync(new()
            {
                ["grant_type"] = "refresh_token", ["client_id"] = account.ClientId, ["refresh_token"] = account.Refresh
            }, null, account, ct);
            Commit(account);
            if (!account.Allowed) throw new PlanException("请重新授权使用 ChatGPT 订阅。");
        }
        return account;
    }

    private static HttpRequestMessage Request(PlanAccount account, string path, HttpMethod method)
    {
        var request = new HttpRequestMessage(method, PlanLogin.Resource + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Access);
        return request;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw new PlanException((int)response.StatusCode switch
        {
            401 => "请重新登录并授权 ChatGPT。",
            403 => "当前账户、工作区或地区不允许此请求。",
            429 => "订阅用量受限，请在 ChatGPT 查看用量。",
            503 => "ChatGPT 订阅服务暂不可用。",
            _ => $"ChatGPT 请求未完成（{(int)response.StatusCode}）。"
        });
    }

    public string[] Models { get; private set; } = [];
    private async Task DiscoverAsync(PlanAccount account, CancellationToken ct)
    {
        Models = [];
        using var request = Request(account, "/models", HttpMethod.Get);
        using var response = await _http.SendAsync(request, ct);
        Check(response);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var items = data.TryGetProperty("models", out var list) ? list : data.GetProperty("data");
        Models = items.EnumerateArray().Where(m =>
            !m.TryGetProperty("visibility", out var v) || v.GetString() == "list")
            .Select(m => (m.TryGetProperty("slug", out var value) ? value : m.GetProperty("id")).GetString() ?? "")
            .Where(s => s.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) &&
                !new[] { "audio", "image", "realtime", "transcribe", "tts" }.Any(t => s.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Distinct().ToArray();
        if (Models.Length == 0) throw new PlanException("当前订阅没有可用的 GPT 文字模型。");
        if (!Models.Contains(account.Model)) Choose(PreferredDefaultModel(Models));
    }

    internal static string PreferredDefaultModel(string[] models)
    {
        // For interactive voice dictation polishing, prefer fast mini/nano/instant variants when auto-picking initial default.
        string? fast = models.FirstOrDefault(m =>
            m.Contains("mini", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("nano", StringComparison.OrdinalIgnoreCase) ||
            m.Contains("instant", StringComparison.OrdinalIgnoreCase));
        return fast ?? models[0];
    }

    public void Choose(string model)
    {
        if (!Models.Contains(model) || Profiles.Active is not { Allowed: true } account) throw new InvalidDataException();
        var previous = account.Model;
        account.Model = model;
        try { Commit(account); }
        catch { account.Model = previous; throw; }
    }

    public async Task ReloadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { await DiscoverAsync(await ActiveAsync(ct), ct); }
        finally { _gate.Release(); }
    }

    public async Task SwitchAsync(PlanAccount account, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var saved = Profiles.Accounts.SingleOrDefault(a => a.ClientId == account.ClientId)
                ?? throw new PlanException("找不到该账户，请重新登录。");
            if (!saved.Allowed) throw new PlanException("该账户需要重新授权。");
            Models = [];
            Commit(saved, active: true);
            await DiscoverAsync(await ActiveAsync(ct), ct);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> SignOutAsync(PlanAccount account, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        bool revoked = false;
        try
        {
            for (int i = 0; i < 2 && account.Refresh.Length > 0; i++)
            {
                try
                {
                    if (i > 0) await Task.Delay(450, ct);
                    using var res = await _http.PostAsync(PlanLogin.Issuer + "/api/accounts/oauth/revoke",
                        new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["token"] = account.Refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = account.ClientId
                        }), ct);
                    revoked = res.StatusCode == System.Net.HttpStatusCode.OK;
                    if (revoked || (int)res.StatusCode < 500) break;
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { break; }
            }
            if (Profiles.ActiveId == account.ClientId) Models = [];
            Commit(new() { ClientId = account.ClientId, Email = account.Email, Subject = account.Subject }, false);
            return revoked;
        }
        finally { _gate.Release(); }
    }

    public async Task<string> AskAsync(string instructions, string content, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var account = await ActiveAsync(ct);
            if (account.Model.Length == 0) await DiscoverAsync(account, ct);
            bool useLowReasoning = !_noReasoningModels.Contains(account.Model);
            var response = await SendResponsesAsync(account, instructions, content, useLowReasoning, ct);
            try
            {
                if (useLowReasoning && response.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    response.Dispose();
                    _noReasoningModels.Add(account.Model);
                    response = await SendResponsesAsync(account, instructions, content, useLowReasoning: false, ct);
                }
                Check(response);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
                double? left = null;
                if (response.Headers.TryGetValues("x-codex-primary-used-percent", out var values) &&
                    double.TryParse(values.FirstOrDefault(), System.Globalization.CultureInfo.InvariantCulture, out var used) &&
                    used is >= 0 and <= 100) left = 100 - used;
                return await ReadStreamAsync(reader, ct, tokens => UsageReceived?.Invoke(account.ClientId, tokens, left));
            }
            finally { response.Dispose(); }
        }
        finally { _gate.Release(); }
    }

    private async Task<HttpResponseMessage> SendResponsesAsync(
        PlanAccount account,
        string instructions,
        string content,
        bool useLowReasoning,
        CancellationToken ct)
    {
        using var request = Request(account, "/responses", HttpMethod.Post);
        request.Headers.Accept.Add(new("text/event-stream"));
        var input = new[] { new { role = "user", content } };
        request.Content = useLowReasoning
            ? JsonContent.Create(new
            {
                model = account.Model, instructions, input,
                reasoning = new { effort = _reasoningEffort },
                stream = true, store = false
            })
            : JsonContent.Create(new
            {
                model = account.Model, instructions, input,
                stream = true, store = false
            });
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    internal static async Task<string> ReadStreamAsync(TextReader reader, CancellationToken ct, Action<long>? observe = null)
    {
        var delta = new StringBuilder();
        int total = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            total += line.Length;
            if (total > 4_000_000 || delta.Length > 64000) throw new InvalidDataException();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string json = line[5..].Trim();
            if (json == "[DONE]") break;
            using var doc = JsonDocument.Parse(json);
            var evt = doc.RootElement;
            switch (evt.GetProperty("type").GetString())
            {
                case "response.output_text.delta": delta.Append(evt.GetProperty("delta").GetString()); break;
                case "response.completed":
                    var result = evt.GetProperty("response");
                    if (result.GetProperty("status").GetString() != "completed") throw new InvalidDataException();
                    long tokens = 0;
                    if (result.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                        usage.TryGetProperty("total_tokens", out var count) && count.ValueKind == JsonValueKind.Number)
                        count.TryGetInt64(out tokens);
                    observe?.Invoke(Math.Max(0, tokens));
                    var final = new StringBuilder();
                    if (result.TryGetProperty("output", out var output))
                        foreach (var item in output.EnumerateArray())
                        {
                            if (item.GetProperty("type").GetString() != "message") continue;
                            if (item.TryGetProperty("phase", out var phase) && phase.GetString() == "commentary") continue;
                            foreach (var piece in item.GetProperty("content").EnumerateArray())
                                if (piece.GetProperty("type").GetString() == "output_text") final.Append(piece.GetProperty("text").GetString());
                                else throw new PlanException("ChatGPT 未返回可用文本。");
                        }
                    var text = (final.Length > 0 ? final : delta).ToString().Trim();
                    if (text.Length is 0 or > 64000) throw new InvalidDataException();
                    return text;
                case "response.failed": case "response.incomplete": case "error":
                    throw new PlanException("ChatGPT 未完成处理，请检查订阅用量。");
            }
        }
        throw new PlanException("ChatGPT 响应中断，已丢弃不完整内容。");
    }
}
