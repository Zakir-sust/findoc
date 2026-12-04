using System.Diagnostics;
using System.Runtime.CompilerServices;
using FinDoc.Core.Usage;
using Microsoft.Extensions.AI;

namespace FinDoc.Api.Usage;

/// <summary>
/// A pipeline layer (C19) that times every round trip to the chat model, prices its tokens and saves one
/// <see cref="ModelCall"/> row. It sits inside UseFunctionInvocation (ChatClientSetup), so a tool call's two
/// model calls and a /chat/json retry each get their own row; GET /stats adds them up per request.
/// </summary>
public sealed class UsageTrackingChatClient(
    IChatClient innerClient,
    ModelPrice price,
    string configuredModel,
    IModelCallSink sink,
    IHttpContextAccessor httpContextAccessor,
    ILogger<UsageTrackingChatClient> logger,
    TimeProvider? timeProvider = null)
    : DelegatingChatClient(innerClient)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = _time.GetTimestamp();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        await RecordAsync(response.Usage, response.ModelId, _time.GetElapsedTime(started));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = _time.GetTimestamp();
        UsageDetails? usage = null;
        string? modelId = null;
        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                // The provider reports the call's token counts once, usually in the last update (no text in it).
                foreach (var usageContent in update.Contents.OfType<UsageContent>())
                    (usage ??= new UsageDetails()).Add(usageContent.Details);
                modelId ??= update.ModelId;
                yield return update;
            }
        }
        finally
        {
            // Runs on a normal end, an exception and an early stop (client disconnect), so every call is saved.
            // An early stop usually has no usage yet (it comes last): that row says 0 tokens, an under-count.
            await RecordAsync(usage, modelId, _time.GetElapsedTime(started));
        }
    }

    private async Task RecordAsync(UsageDetails? usage, string? modelId, TimeSpan latency)
    {
        var http = httpContextAccessor.HttpContext;
        var call = new ModelCall
        {
            RequestId = http?.TraceIdentifier ?? "none",
            Endpoint = http?.Request.Path.Value ?? "none",
            Model = modelId ?? configuredModel,
            InputTokens = usage?.InputTokenCount ?? 0,
            CachedInputTokens = usage?.CachedInputTokenCount ?? 0,
            OutputTokens = usage?.OutputTokenCount ?? 0,
            LatencyMs = Math.Round(latency.TotalMilliseconds, 1),
            CostUsd = price.CostOf(usage),
            CreatedAt = _time.GetUtcNow(),
        };

        logger.LogInformation(
            "Model call {Endpoint} {Model}: {InputTokens} input ({CachedInputTokens} cached) + {OutputTokens} output tokens, {LatencyMs} ms, ${CostUsd}",
            call.Endpoint, call.Model, call.InputTokens, call.CachedInputTokens, call.OutputTokens, call.LatencyMs, call.CostUsd);

        try
        {
            // CancellationToken.None: a cancelled request still made (and may be billed for) the call, so save it anyway.
            await sink.SaveAsync(call, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Usage is bookkeeping: losing one row must never fail the user's answer.
            logger.LogWarning(ex, "Couldn't save the usage row for request {RequestId}", call.RequestId);
        }
    }
}
