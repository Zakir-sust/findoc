using FinDoc.Core.Data;
using FinDoc.Core.Usage;
using Microsoft.EntityFrameworkCore;

namespace FinDoc.Api.Usage;

public static class StatsEndpoints
{
    /// <summary>How far back GET /stats looks when no "since" is given: last week, the question G20 asks.</summary>
    internal static readonly TimeSpan DefaultWindow = TimeSpan.FromDays(7);

    public static IEndpointRouteBuilder MapStatsEndpoints(this IEndpointRouteBuilder app)
    {
        // curl http://localhost:5080/stats
        // curl 'http://localhost:5080/stats?since=2026-11-26T00:00:00Z'
        app.MapGet("/stats", GetStatsAsync);
        return app;
    }

    /// <summary>
    /// p50/p95 model latency and cost per request over the saved model calls (C19).
    /// Loads the window's rows and computes in C#: fine for a learning project's few thousand rows. At scale this
    /// would be one SQL query (GROUP BY the request id, then percentile_disc(0.95) WITHIN GROUP (ORDER BY latency)).
    /// </summary>
    internal static async Task<UsageStats> GetStatsAsync(
        DateTimeOffset? since, FinDocDbContext db, TimeProvider time, CancellationToken ct)
    {
        // Npgsql stores timestamptz in UTC and refuses an offset like +06:00, so a local "since" is converted first.
        var from = (since ?? time.GetUtcNow() - DefaultWindow).ToUniversalTime();
        var calls = await db.ModelCalls.AsNoTracking()
            .Where(c => c.CreatedAt >= from)
            .ToListAsync(ct);
        return UsageStats.From(calls, from);
    }
}
