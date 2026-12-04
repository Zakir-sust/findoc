using FinDoc.Core.Usage;
using Microsoft.Extensions.AI;

namespace FinDoc.Tests.Usage;

public class ModelPriceTests
{
    // gpt-4.1-mini, Global Standard (C14): $0.40 input, $0.10 cached input, $1.60 output per 1M tokens.
    private static readonly ModelPrice Gpt41Mini = new()
    {
        InputPerMillion = 0.40m,
        CachedInputPerMillion = 0.10m,
        OutputPerMillion = 1.60m,
    };

    [Fact]
    public void C14_tesla_question_costs_what_the_queue_says()
    {
        // C14, 15 Nov: 5,156 input (0 cached) + 97 output = $0.0022.
        var usage = new UsageDetails { InputTokenCount = 5_156, OutputTokenCount = 97 };

        Assert.Equal(0.0022176m, Gpt41Mini.CostOf(usage));
    }

    [Fact]
    public void Cached_tokens_are_taken_out_of_the_input_and_priced_lower()
    {
        // C17, 21 Nov: 8,100 input of which 3,840 cached + 59 output.
        // (8,100 − 3,840) × 0.40 + 3,840 × 0.10 + 59 × 1.60 = 1,704 + 384 + 94.4 → $0.0021824 (not $0.0033344 at full price).
        var usage = new UsageDetails { InputTokenCount = 8_100, CachedInputTokenCount = 3_840, OutputTokenCount = 59 };

        Assert.Equal(0.0021824m, Gpt41Mini.CostOf(usage));
    }

    [Fact]
    public void A_local_model_costs_nothing()
    {
        var usage = new UsageDetails { InputTokenCount = 5_156, OutputTokenCount = 97 };

        Assert.Equal(0m, ModelPrice.Free.CostOf(usage));
    }

    [Fact]
    public void No_usage_reported_costs_nothing()
    {
        Assert.Equal(0m, Gpt41Mini.CostOf(null));
    }
}
