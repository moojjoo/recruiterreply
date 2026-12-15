namespace RecruiterReply.Services;

/// <summary>
/// Versioned model price table in micro-USD per token (USD per 1M tokens). Change Version whenever a
/// price changes so every stored cost row says which prices produced it. Deployments may override a
/// model with AiCost:Prices:{model}:InputUsdPerMillion and :OutputUsdPerMillion.
/// </summary>
public sealed class AiModelPrices
{
    /// <summary>OpenAI standard (non-batch, uncached) text prices, checked 2026-12-14.</summary>
    public const string DefaultVersion = "openai-2026-12-14";

    private static readonly Dictionary<string, (decimal Input, decimal Output)> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-4.1-mini"] = (0.40m, 1.60m),
    };

    private readonly IConfiguration? _configuration;

    public AiModelPrices(IConfiguration? configuration = null)
    {
        _configuration = configuration;
    }

    public string Version => _configuration?["AiCost:PriceVersion"] is { Length: > 0 } configured ? configured : DefaultVersion;

    /// <summary>Cost in micro-USD, or null when the model has no known price.</summary>
    public long? CostMicroUsd(string model, int inputTokens, int outputTokens)
    {
        var configuredInput = _configuration?[$"AiCost:Prices:{model}:InputUsdPerMillion"];
        var configuredOutput = _configuration?[$"AiCost:Prices:{model}:OutputUsdPerMillion"];
        (decimal Input, decimal Output) price;
        if (decimal.TryParse(configuredInput, System.Globalization.CultureInfo.InvariantCulture, out var input)
            && decimal.TryParse(configuredOutput, System.Globalization.CultureInfo.InvariantCulture, out var output))
            price = (input, output);
        else if (!Defaults.TryGetValue(model, out price))
            return null;

        // USD per 1M tokens equals micro-USD per token.
        return (long)Math.Round(inputTokens * price.Input + outputTokens * price.Output, MidpointRounding.AwayFromZero);
    }
}
