using Microsoft.EntityFrameworkCore;
using RecruiterReply.Data;

namespace RecruiterReply.Services;

public interface IAiUsageRecorder
{
    /// <summary>Records one model call's tokens and cost. Never throws: cost tracking must not break a feature.</summary>
    Task RecordAsync(string model, string feature, int inputTokens, int outputTokens, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores per-call model usage with the caller's plan at call time. No prompt, response, or user
/// content is stored.
/// </summary>
public sealed class AiUsageRecorder : IAiUsageRecorder
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AiModelPrices _prices;
    private readonly ILogger<AiUsageRecorder> _logger;

    public AiUsageRecorder(IServiceScopeFactory scopeFactory, AiModelPrices prices, ILogger<AiUsageRecorder> logger)
    {
        _scopeFactory = scopeFactory;
        _prices = prices;
        _logger = logger;
    }

    public async Task RecordAsync(string model, string feature, int inputTokens, int outputTokens, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RecruiterReplyDbContext>();
            var userId = AiUsageAttribution.UserId;
            var plan = userId is null
                ? null
                : await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.SubscriptionTier).FirstOrDefaultAsync(cancellationToken);
            var cost = _prices.CostMicroUsd(model, inputTokens, outputTokens);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ai_usage_costs
                    (id, occurred_at, user_id, plan, feature, model, input_tokens, output_tokens, cost_micro_usd, price_version)
                VALUES
                    ({Guid.NewGuid()}, {TimeProvider.System.GetUtcNow().UtcDateTime}, {userId}, {plan ?? "unknown"}, {feature}, {model},
                     {inputTokens}, {outputTokens}, {cost}, {_prices.Version})
                """, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record AI usage cost for feature {Feature}", feature);
        }
    }
}
