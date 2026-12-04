namespace FinDoc.Core.Usage;

/// <summary>
/// One round trip to the chat model (C19), saved so cost and latency can be queried later (GET /stats).
/// One HTTP request can make several: a tool call is two, a /chat/json retry adds one. RequestId groups them.
/// </summary>
public class ModelCall
{
    public long Id { get; set; }

    /// <summary>ASP.NET Core's TraceIdentifier for the HTTP request that made the call ("none" outside a request).</summary>
    public string RequestId { get; set; } = "";

    /// <summary>The request path, e.g. /chat or /chat/json.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>The model the provider says answered (e.g. gpt-4.1-mini-2025-04-14), else the configured one.</summary>
    public string Model { get; set; } = "";

    public long InputTokens { get; set; }

    public long CachedInputTokens { get; set; }

    public long OutputTokens { get; set; }

    /// <summary>Wall-clock time of the call, from sending the request to the last token.</summary>
    public double LatencyMs { get; set; }

    public decimal CostUsd { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
