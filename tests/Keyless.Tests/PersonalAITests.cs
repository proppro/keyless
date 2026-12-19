using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Keyless.Core;

namespace Keyless.Tests;

public sealed class PersonalAITests
{
    private sealed class FakePlan : IPlanText
    {
        internal List<string> Calls { get; } = [];
        internal string Response = """
            {"reply":"可以，我理解了。","memories":[
             {"kind":"纠错","name":"吉米妮","value":"Gemini","scope":"开发"},
             {"kind":"偏好","name":"微信","value":"言简意赅","scope":"聊天"},
             {"kind":"项目","name":"个人","value":"密码:12345","scope":"全部"},
             {"kind":"未知","name":"错误","value":"忽略","scope":"全部"}]}
            """;
        public Task<string> AskAsync(string instructions, string content, CancellationToken ct)
        {
            Calls.Add(content);
            return Task.FromResult(Response);
        }
    }

    [Fact]
    public async Task LearnsOnlyOnConfirmationAndReusesRelevantNotes()
    {
        var plan = new FakePlan();
        PersonalNote[]? saved = null;
        var book = new MemoryBook([], x => saved = x);
        var ai = new PersonalAI(plan, book);
        var answer = await ai.ChatAsync("我开发时常用 Gemini。", default);
        Assert.Equal(2, answer.Memories.Length);
        Assert.Null(saved);
        await ai.ChatAsync("还有呢？", default);
        using var followup = JsonDocument.Parse(plan.Calls[1]);
        Assert.Single(followup.RootElement.GetProperty("history").EnumerateArray());
        book.Remember(answer.Memories);
        Assert.Equal(2, saved!.Length);
        var writer = new Writing([], false);
        Assert.Contains("Gemini", book.Apply("使用吉米妮", Scene.Editor, new Preferences(), writer));
        Assert.Equal("偏好", Assert.Single(book.Relevant("随便聊聊", Scene.Chat)).Kind);
        await ai.EditAsync("打开吉米妮", Scene.Editor, EditTask.Format, default);
        using var edit = JsonDocument.Parse(plan.Calls[2]);
        var note = Assert.Single(edit.RootElement.GetProperty("memory").EnumerateArray());
        Assert.Equal("Gemini", note.GetProperty("value").GetString());
        Assert.False(edit.RootElement.TryGetProperty("history", out _));
        ai.Reset();
        await ai.ChatAsync("新话题", default);
        using var fresh = JsonDocument.Parse(plan.Calls[3]);
        Assert.Empty(fresh.RootElement.GetProperty("history").EnumerateArray());
        Assert.True(book.Undo());
        Assert.Empty(saved!);
        Assert.False(book.Undo());
    }

    [Fact]
    public async Task SensitiveAndMalformedDataNeverLearned()
    {
        var plan = new FakePlan { Response = "broken" };
        var ai = new PersonalAI(plan, new MemoryBook([], _ => throw new InvalidOperationException()));
        await Assert.ThrowsAsync<PlanException>(() => ai.ChatAsync("这是密码", default));
        await Assert.ThrowsAsync<PlanException>(() => ai.EditAsync("test@example.com", Scene.Chat, EditTask.Format, default));
        Assert.Empty(plan.Calls);
        await Assert.ThrowsAsync<PlanException>(() => ai.ChatAsync("正常对话", default));
        Assert.Empty(ai.Memory.Notes);
        var book = new MemoryBook([], _ => throw new IOException());
        Assert.Throws<IOException>(() => book.Remember([new("专名", "Gemini", "Gemini")]));
        Assert.Empty(book.Notes);
    }

    [Theory]
    [InlineData("稍后在检查一次。", "稍后再检查一次。", true)]
    [InlineData("明天我们不开会。", "明天我们开会。", false)]
    [InlineData("一共是 1000 元。", "一共是 100 元。", false)]
    [InlineData("用 Gemini 打开这个文件。", "用 GPT 打开这个文件。", false)]
    [InlineData("我们一起看看这一版", "我们一起看看这一版。\n", false)]
    [InlineData("明天一起吃饭。", "下面是整理好的内容。", false)]
    public void SafeAutoInsertion(string before, string after, bool safe) =>
        Assert.Equal(safe, PersonalAI.SafeToInsert(before, after));

    [Fact]
    public void LocalPunctuationPreferenceIsScopedEvenWithoutAnotherModelCall()
    {
        var book = new MemoryBook([new("偏好", "句尾", "省略句号", "聊天")], _ => { });
        Assert.Equal("好的", book.Apply("好的。", Scene.Chat, new(), new Writing([])));
        Assert.Equal("好的。", book.Apply("好的。", Scene.Editor, new(), new Writing([])));
        Assert.Equal("可以吗？", book.Ending("可以吗？", Scene.Chat, new()));
    }

    [Fact]
    public void BackupAndSampleImport()
    {
        PersonalNote[] notes = [new("项目", "Keyless", "语音输入")];
        var file = MemoryTransfer.Export(notes, "correct passphrase");
        Assert.DoesNotContain("Keyless", Encoding.UTF8.GetString(file));
        Assert.Equal(notes, MemoryTransfer.Import(file, "correct passphrase"));
        Assert.ThrowsAny<CryptographicException>(() => MemoryTransfer.Import(file, "other passphrase"));
        Assert.Equal("我的内容", MemoryTransfer.Samples("""
            [{"mapping":{"a":{"message":{"author":{"role":"user"},"content":{"parts":["我的内容"]}}},
                         "b":{"message":{"author":{"role":"assistant"},"content":{"parts":["排除"]}}}}}]
            """, ".json"));
        Assert.Equal("只读本人", MemoryTransfer.Samples("""
            {"payload":{"role":"user","content":[{"type":"input_text","text":"只读本人"}]}}
            {"payload":{"role":"assistant","content":[{"type":"output_text","text":"忽略"}]}}
            """, ".jsonl"));
    }

    private sealed class Transport(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handler(request);
    }

    [Fact]
    public void RequiresBoundCallback()
    {
        var login = new PlanLogin();
        var callback = "?code=sample&state=" + login.State;
        Assert.Throws<InvalidDataException>(() => login.Callback(callback, null));
        Assert.Throws<InvalidDataException>(() => login.Callback(callback + "&client_id=other", "expected"));
        Assert.Throws<InvalidDataException>(() => login.Callback("?code=test&state=mismatch", "expected"));
        Assert.Throws<PlanException>(() => login.Callback("?error=access_denied&state=" + login.State, null));
        Assert.Equal(("sample", "expected"), login.Callback(callback, "expected"));
    }

    [Fact]
    public async Task SubscriptionLifecycleUsesLoopbackAndMockOpenIdProviderOnly()
    {
        using var rsa = RSA.Create(2048);
        var key = rsa.ExportParameters(false);
        var keys = JsonSerializer.SerializeToElement(new { keys = new[] {
            new { kid = "sample", kty = "RSA", n = PlanLogin.Encode(key.Modulus!), e = PlanLogin.Encode(key.Exponent!) }
        } });
        static string Part(object obj) => PlanLogin.Encode(JsonSerializer.SerializeToUtf8Bytes(obj));
        string? nonce = null, challenge = null;
        const string client = "oaiapp_sample";
        int refresh = 0;
        using var http = new HttpClient(new Transport(async request =>
        {
            static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            switch (request.RequestUri!.AbsoluteUri)
            {
                case "https://auth.openai.com/api/accounts/oauth/token":
                    var fields = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync());
                    Assert.Equal(client, fields["client_id"]);
                    Assert.Equal(PlanLogin.Resource, fields["resource"]);
                    if (fields["grant_type"] == "refresh_token")
                    {
                        refresh++;
                        Assert.Equal("refresh", fields["refresh_token"]);
                        return Json(new { access_token = "renewed", refresh_token = "rotated", expires_in = 3600, token_type = "Bearer" });
                    }
                    Assert.Equal(challenge, PlanLogin.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]!))));
                    string parts = Part(new { alg = "RS256", kid = "sample" }) + "." +
                        Part(new { iss = PlanLogin.Issuer, sub = "sample", aud = client, nonce, exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() });
                    string id = parts + "." + PlanLogin.Encode(rsa.SignData(Encoding.ASCII.GetBytes(parts),
                        HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                    Assert.Throws<PlanException>(() => PlanLogin.Verify(id, keys, client, "wrong", null));
                    Assert.Throws<PlanException>(() => PlanLogin.Verify(id, keys, client, nonce, "other"));
                    return Json(new { id_token = id, access_token = "sample", refresh_token = "refresh",
                        token_type = "Bearer", expires_in = 60, scope = PlanLogin.Permission });
                case "https://auth.openai.com/.well-known/jwks.json":
                    return Json(keys);
                case "https://api.openai.com/v1/models":
                    return Json(new { models = new[] { new { slug = "gpt-test", visibility = "list" },
                        new { slug = "gpt-other", visibility = "hide" } } });
                case "https://api.openai.com/v1/responses":
                    Assert.Equal("Bearer renewed", request.Headers.Authorization?.ToString());
                    var body = await request.Content!.ReadFromJsonAsync<JsonElement>();
                    Assert.Equal("gpt-test", body.GetProperty("model").GetString());
                    Assert.False(body.GetProperty("store").GetBoolean());
                    Assert.True(body.GetProperty("stream").GetBoolean());
                    Assert.Equal("test", body.GetProperty("input")[0].GetProperty("content").GetString());
                    Assert.False(body.TryGetProperty("tools", out _));
                    return new(HttpStatusCode.OK) { Content = new StringContent("""
                        data: {"type":"response.output_text.delta","delta":"partial"}

                        data: {"type":"response.completed","response":{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}}
                        """) };
                case "https://auth.openai.com/api/accounts/oauth/revoke":
                    Assert.Contains("token=rotated", await request.Content!.ReadAsStringAsync());
                    return new(HttpStatusCode.OK);
                default: throw new InvalidOperationException();
            }
        }));
        var plan = new ChatPlan(new(), _ => { }, http);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<string>? callback = null;
        await plan.LoginAsync(null, uri =>
        {
            var args = HttpUtility.ParseQueryString(uri.Query);
            Assert.Equal("auth.openai.com", uri.Host);
            Assert.Equal("dynamic_agent_client", args["client_id"]);
            Assert.Contains(PlanLogin.Permission, args["scope"]!);
            Assert.StartsWith("http://127.0.0.1:", args["redirect_uri"]!);
            challenge = args["code_challenge"];
            nonce = args["nonce"];
            callback = browser.GetStringAsync(args["redirect_uri"] + "?code=sample&state=" + args["state"] + "&client_id=" + client);
        }, timeout.Token);
        Assert.Contains("Keyless", await callback!);
        Assert.True(plan.Ready);
        Assert.Single(plan.Models);
        Assert.Equal("ok", await plan.AskAsync("instructions", "test", default));
        Assert.Equal(1, refresh);
        Assert.True(await plan.SignOutAsync(plan.Profiles.Active!, default));
        Assert.False(plan.Ready);
        await Assert.ThrowsAsync<PlanException>(() => plan.AskAsync("", "", default));
    }

    [Fact]
    public async Task NoInferenceWithoutConsentOrAfterInterruptedStream()
    {
        var account = new PlanAccount { Subject = "test", ClientId = "abc", Access = "sample", Scopes = "openid" };
        var plan = new ChatPlan(new() { Accounts = [account], ActiveId = "abc" }, _ => { },
            new HttpClient(new Transport(_ => throw new InvalidOperationException())));
        await Assert.ThrowsAsync<PlanException>(() => plan.AskAsync("sample", "sample", default));
        using var text = new StringReader("data: {\"type\":\"response.output_text.delta\",\"delta\":\"partial\"}\n");
        await Assert.ThrowsAsync<PlanException>(() => ChatPlan.ReadStreamAsync(text, default));
    }
}
