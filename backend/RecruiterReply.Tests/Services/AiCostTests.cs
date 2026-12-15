using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RecruiterReply.Services;
using RecruiterReply.Tests.Testing;

namespace RecruiterReply.Tests.Services;

public class AiCostTests
{
    [Fact]
    public void DefaultPriceTableCostsGpt41MiniInMicroUsd()
    {
        var prices = new AiModelPrices();
        // 1,000 input tokens at $0.40/M + 500 output tokens at $1.60/M = $0.0012.
        Assert.Equal(1200, prices.CostMicroUsd("gpt-4.1-mini", 1000, 500));
        Assert.Equal(AiModelPrices.DefaultVersion, prices.Version);
        Assert.Null(prices.CostMicroUsd("unpriced-model", 1000, 500));
    }

    [Fact]
    public void ConfiguredPricesOverrideDefaultsAndVersion()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AiCost:PriceVersion"] = "custom-1",
            ["AiCost:Prices:other-model:InputUsdPerMillion"] = "2",
            ["AiCost:Prices:other-model:OutputUsdPerMillion"] = "8",
        }).Build();
        var prices = new AiModelPrices(config);
        Assert.Equal("custom-1", prices.Version);
        Assert.Equal(2 * 100 + 8 * 10, prices.CostMicroUsd("other-model", 100, 10));
    }

    [Fact]
    public async Task AttributionFlowsThroughAsyncCallsAndIsRestored()
    {
        var user = Guid.NewGuid();
        Assert.Null(AiUsageAttribution.UserId);
        using (AiUsageAttribution.Begin(user))
        {
            await Task.Yield();
            Assert.Equal(user, await Task.Run(() => AiUsageAttribution.UserId));
        }
        Assert.Null(AiUsageAttribution.UserId);
    }

    [Fact]
    public async Task OpenAIServiceRecordsBilledTokensPerFeature()
    {
        var recorder = new Mock<IAiUsageRecorder>();
        var sut = new OpenAIService("sk-proj-real-test-key", NullLogger<OpenAIService>.Instance,
            new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    { "choices": [ { "message": { "role": "assistant", "content": "{\"summary\":\"ok\"}" } } ],
                      "usage": { "prompt_tokens": 321, "completion_tokens": 45, "total_tokens": 366 } }
                    """, System.Text.Encoding.UTF8, "application/json"),
            }), usageRecorder: recorder.Object);

        await Record.ExceptionAsync(() => sut.AnalyzeRecruiterMessageAsync("hello", null, null));

        recorder.Verify(r => r.RecordAsync("gpt-4.1-mini", "AnalyzeRecruiterMessage", 321, 45, It.IsAny<CancellationToken>()), Times.Once);
    }
}
