using FinDoc.Core.Usage;

namespace FinDoc.Tests.Usage;

public class UsageStatsTests
{
    private static readonly DateTimeOffset Since = new(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Percentiles_use_the_nearest_rank()
    {
        // 100, 200, …, 2000 ms: p50 = rank 10 → 1000, p95 = rank ⌈19⌉ = 19 → 1900.
        var latencies = Enumerable.Range(1, 20).Select(i => i * 100.0).ToList();

        Assert.Equal(1000, UsageStats.Percentile(latencies, 50));
        Assert.Equal(1900, UsageStats.Percentile(latencies, 95));
    }

    [Fact]
    public void One_value_is_every_percentile_and_none_is_null()
    {
        Assert.Equal(420, UsageStats.Percentile([420.0], 95));
        Assert.Null(UsageStats.Percentile([], 50));
    }

    [Fact]
    public void Calls_are_added_up_per_request_before_the_percentiles()
    {
        // Request A made two model calls (a tool round trip), B made one.
        ModelCall[] calls =
        [
            Call("A", latencyMs: 1000, cost: 0.001m),
            Call("A", latencyMs: 500, cost: 0.002m),
            Call("B", latencyMs: 300, cost: 0.0005m),
        ];

        var stats = UsageStats.From(calls, Since);

        Assert.Equal(2, stats.Requests);
        Assert.Equal(3, stats.ModelCalls);
        Assert.Equal(300, stats.LatencyP50Ms);   // sorted per-request latencies: 300, 1500
        Assert.Equal(1500, stats.LatencyP95Ms);  // A = 1000 + 500, not its slowest call alone
        Assert.Equal(0.00175m, stats.CostPerRequestUsd); // 0.0035 / 2 requests
        Assert.Equal(0.0035m, stats.TotalCostUsd);
    }

    [Fact]
    public void No_calls_gives_zero_requests_and_no_percentiles()
    {
        var stats = UsageStats.From([], Since);

        Assert.Equal(0, stats.Requests);
        Assert.Null(stats.LatencyP95Ms);
        Assert.Null(stats.CostPerRequestUsd);
        Assert.Equal(0m, stats.TotalCostUsd);
    }

    private static ModelCall Call(string requestId, double latencyMs, decimal cost) => new()
    {
        RequestId = requestId,
        LatencyMs = latencyMs,
        CostUsd = cost,
        CreatedAt = Since.AddHours(1),
    };
}
