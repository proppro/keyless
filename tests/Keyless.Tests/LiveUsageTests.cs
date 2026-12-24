using System.Net;
using System.Text.Json;
using Keyless.Core;

namespace Keyless.Tests;

public class LiveUsageTests
{
    [Fact]
    public void ReadsCodexBucketAndItsResetRatherThanAnUnrelatedLimit()
    {
        using var doc = JsonDocument.Parse("""
            {"rateLimits":{"limitId":"other"},"rateLimitsByLimitId":{"codex":{
              "primary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":1798133845},
              "secondary":{"usedPercent":100,"windowDurationMins":10080}}}}
            """);
        var quota = CodexQuota.Parse(doc.RootElement);
        Assert.Equal(100, quota.Primary.Remaining);
        Assert.Equal(1798133845, quota.Primary.Reset!.Value.ToUnixTimeSeconds());
        Assert.Equal(0, quota.Secondary!.Remaining);
    }

    [Theory]
    [InlineData("""{"rateLimits":{"primary":null,"secondary":null}}""")]
    [InlineData("""{"rateLimits":{"primary":{"usedPercent":110}}}""")]
    [InlineData("""{"rateLimits":{"limitId":"enterprise","primary":{"usedPercent":30}}}""")]
    public void MissingOrInvalidQuotasDoNotBecomeFullBars(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Throws<InvalidDataException>(() => CodexQuota.Parse(doc.RootElement));
    }

    [Fact]
    public void BillingSignatureMatchesOfficialVolcenginePythonSdk()
    {
        // Reference: volcengine 1.0.233 SignerV4.sign, synthetic key pair, fixed UTC clock.
        using var request = VolcBilling.Request("TESTAK", "TESTSK", "2026-08", 0,
            new DateTimeOffset(2026, 8, 1, 2, 3, 4, TimeSpan.Zero));
        Assert.Equal("billing.volcengineapi.com", request.RequestUri!.Host);
        Assert.EndsWith("Signature=b442cd8f486268fb36f72a20094a7a02bb15942f812be703da60e78c7831f2ba",
            request.Headers.GetValues("Authorization").Single());
    }

    private sealed class FakeBilling(params string[] pages) : HttpMessageHandler
    {
        public List<int> Offsets { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            Offsets.Add(body.RootElement.GetProperty("Offset").GetInt32());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(pages[Offsets.Count - 1]) };
        }
    }

    [Fact]
    public async Task CountsOnlyMatchingPayableAmountsAcrossPages()
    {
        var handler = new FakeBilling("""
            {"Result":{"List":[
            {"BillPeriod":"2026-08","ProductZh":"豆包语音","Currency":"CNY","PayableAmount":"2.44","PaidAmount":"1.11"},
            {"BillPeriod":"2026-08","ProductZh":"云服务器","PayableAmount":"95.00"}],"Total":3,"Offset":0}}
            ""","""
            {"Result":{"List":[{"BillPeriod":"2026-08","ProductZh":"豆包大模型","PayableAmount":"3.14"}],"Total":3,"Offset":2}}
            """);
        using var client = new HttpClient(handler);
        var bill = await VolcBilling.ReadPagesAsync(client, "TESTAK", "TESTSK", "2026-08", default);
        Assert.Equal(5.58m, bill.Amount);
        Assert.Equal(2, bill.Matched);
        Assert.Equal(new[] { 0, 2 }, handler.Offsets);
    }

    [Theory]
    [InlineData("""{"Result":{"List":[],"Total":1}}""")]
    [InlineData("""{"Result":{"List":[{"BillPeriod":"2026-07","ProductZh":"豆包语音","PayableAmount":"5"}],"Total":1}}""")]
    [InlineData("""{"Result":{"List":[{"BillPeriod":"2026-08","ProductZh":"豆包语音","Currency":"USD","PayableAmount":"5"}],"Total":1}}""")]
    [InlineData("""{"ResponseMetadata":{"Error":{"Code":"Denied"}}}""")]
    public async Task NeverReportInvalidBillsAsZero(string json)
    {
        using var client = new HttpClient(new FakeBilling(json));
        await Assert.ThrowsAsync<InvalidDataException>(() => VolcBilling.ReadPagesAsync(client, "TESTAK", "TESTSK", "2026-08", default));
    }
}
