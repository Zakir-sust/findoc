using Microsoft.Extensions.AI;

namespace FinDoc.Core.Usage;

/// <summary>
/// What one model deployment charges, in US dollars per 1 million tokens (C19). Lives in config next to the
/// deployment (Chat:AzureOpenAI:Price), because the price belongs to the deployment, not to the code.
/// </summary>
public sealed class ModelPrice
{
    /// <summary>A local model (Ollama): no bill, so every call costs 0.</summary>
    public static readonly ModelPrice Free = new();

    public decimal InputPerMillion { get; set; }

    /// <summary>Input tokens the provider served from its prompt cache (Azure OpenAI: a quarter of the input price for gpt-4.1-mini).</summary>
    public decimal CachedInputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }

    /// <summary>
    /// The cost of one model call. The provider's input count already includes the cached tokens
    /// (OpenAI's prompt_tokens contains cached_tokens), so they are taken out of the input before each part is priced.
    /// </summary>
    public decimal CostOf(UsageDetails? usage)
    {
        if (usage is null)
            return 0m;

        var input = usage.InputTokenCount ?? 0;
        var cached = Math.Min(usage.CachedInputTokenCount ?? 0, input);
        var output = usage.OutputTokenCount ?? 0;

        return ((input - cached) * InputPerMillion
              + cached * CachedInputPerMillion
              + output * OutputPerMillion) / 1_000_000m;
    }
}
