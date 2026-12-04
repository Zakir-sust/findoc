namespace FinDoc.Core.Usage;

/// <summary>What GET /stats returns: per-request latency and cost over the saved model calls (C19).</summary>
public sealed record UsageStats(
    DateTimeOffset Since,
    int Requests,
    int ModelCalls,
    double? LatencyP50Ms,
    double? LatencyP95Ms,
    decimal? CostPerRequestUsd,
    decimal TotalCostUsd,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens)
{
    /// <summary>
    /// Groups the calls by request: a request's latency is the sum of its calls (they run one after another),
    /// its cost the sum of theirs. Then p50/p95 over the requests. This is model time only: retrieval,
    /// the embedding call and the HTTP overhead aren't in it.
    /// </summary>
    public static UsageStats From(IReadOnlyCollection<ModelCall> calls, DateTimeOffset since)
    {
        var requests = calls
            .GroupBy(c => c.RequestId)
            .Select(g => (LatencyMs: g.Sum(c => c.LatencyMs), Cost: g.Sum(c => c.CostUsd)))
            .ToList();

        var latencies = requests.Select(r => r.LatencyMs).ToList();
        var totalCost = requests.Sum(r => r.Cost);

        return new UsageStats(
            Since: since,
            Requests: requests.Count,
            ModelCalls: calls.Count,
            LatencyP50Ms: Percentile(latencies, 50),
            LatencyP95Ms: Percentile(latencies, 95),
            CostPerRequestUsd: requests.Count == 0 ? null : Math.Round(totalCost / requests.Count, 6),
            TotalCostUsd: Math.Round(totalCost, 6),
            InputTokens: calls.Sum(c => c.InputTokens),
            CachedInputTokens: calls.Sum(c => c.CachedInputTokens),
            OutputTokens: calls.Sum(c => c.OutputTokens));
    }

    /// <summary>
    /// Nearest-rank percentile: sort, then take the value at rank ⌈p/100 × n⌉. Always a value that really
    /// happened (no interpolation), and null when there is nothing to rank.
    /// </summary>
    public static double? Percentile(IReadOnlyCollection<double> values, int p)
    {
        if (values.Count == 0)
            return null;

        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Count);
        return sorted[Math.Max(rank, 1) - 1];
    }
}
