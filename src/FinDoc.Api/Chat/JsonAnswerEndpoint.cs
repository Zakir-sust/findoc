using System.Data.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using FinDoc.Core.Answers;
using FinDoc.Core.Metrics;
using FinDoc.Core.Prompting;
using FinDoc.Core.Retrieval;

namespace FinDoc.Api.Chat;

/// <summary>The "Chat:Json" section of appsettings.json.</summary>
public sealed class JsonAnswerSettings
{
    public const string SectionName = "Chat:Json";

    /// <summary>
    /// Retries of the JSON call after a reply fails the checks (C18 spec: configurable, default 1).
    /// Each retry is one more model call over the whole history (~22 s on local qwen3.5, ~5k input tokens on Azure).
    /// </summary>
    public int MaxRetries { get; set; } = 1;
}

public static class JsonAnswerEndpoint
{
    /// <summary>Asked after call 1, so the model turns the answer it just gave into the schema (04-tools' fix: a user message before the typed call).</summary>
    internal const string JsonRequest =
        "Give that answer as JSON: \"answer\" is your answer with its citations, \"citations\" lists every label the answer cites.";

    /// <summary>Jakir's opening line for a retry, then the reasons (C18 spec).</summary>
    internal const string RetryOpening = "This message is a retry request. Your last reply failed these checks:";

    /// <summary>
    /// <c>POST /chat/json</c>: the same question as <c>/chat</c>, answered as one JSON object instead of a token stream.
    /// <list type="number">
    /// <item>Retrieve the top-k chunks → the C12 prompt.</item>
    /// <item>Call 1: tools offered, no schema. The model may call get_financial_metric and answers in plain text.
    /// (One call with tools and a schema: the schema shapes the output from the first token, so the model can't
    /// call the tool. 04-tools: 0 of 3.)</item>
    /// <item>Call 2: the schema (<see cref="ModelAnswer"/>), no tools, after a user message asking for the JSON.</item>
    /// <item>Checks (<see cref="AnswerChecks"/>). A failure → the bad reply + a retry message with the reasons → call 2
    /// again, up to <see cref="JsonAnswerSettings.MaxRetries"/> times → then the code-built fallback.</item>
    /// </list>
    /// A model or search that fails (an exception: network, timeout, 429) is not retried here: 503, as <c>/chat</c> ends
    /// with an error event. Retrying those belongs to an HTTP resilience layer, not to the answer checks.
    /// </summary>
    internal static async Task<IResult> AnswerAsJsonAsync(
        ChatRequest request, IRetriever retriever, IChatClient chatClient, FinancialMetricTool metricTool,
        IOptions<JsonAnswerSettings> settings, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
            return Results.BadRequest("The question is empty.");

        var logger = loggerFactory.CreateLogger(typeof(JsonAnswerEndpoint));

        // 1. Retrieve (same k and filter as /chat).
        List<RetrievedChunk> chunks;
        try
        {
            chunks = await retriever.SearchAsync(request.Question, ChatEndpoints.TopK, request.Report, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Retrieval failed.");
            return Results.Problem(ex is DbException ? ChatEndpoints.SearchFailed : ChatEndpoints.ModelFailed, statusCode: 503);
        }

        var messages = CitationPrompt.Build(request.Question, chunks);
        var topScore = chunks.Count > 0 ? chunks.Max(c => c.Score) : 0;

        try
        {
            // 2. Call 1: tools, plain text. The function-invocation layer runs the tool and calls the model again;
            //    the response's messages carry the call, its result and the final text, so all of it joins the history.
            var first = await chatClient.GetResponseAsync(messages, new ChatOptions { Tools = [metricTool.Function] }, ct);
            messages.AddRange(first.Messages);

            var toolValues = first.Messages
                .SelectMany(m => m.Contents).OfType<FunctionResultContent>()
                .Select(r => ChatEndpoints.ReadMetricResult(r.Result))
                .OfType<MetricResult>()
                .ToList();

            var labelsSent = chunks.Select(CitationPrompt.LabelFor)
                .Concat(toolValues.Where(r => r is { Found: true, Citation: not null }).Select(r => r.Citation!))
                .ToHashSet();

            // 3. Call 2 (+ retries): the schema, no tools.
            messages.Add(new ChatMessage(ChatRole.User, JsonRequest));
            var maxRetries = Math.Max(0, settings.Value.MaxRetries);

            for (var attempt = 0; attempt <= maxRetries; attempt++)
            {
                var reply = await chatClient.GetResponseAsync<ModelAnswer>(messages, options: null, useJsonSchemaResponseFormat: true, ct);

                var problems = reply.TryGetResult(out var parsed)
                    ? AnswerChecks.Find(parsed, labelsSent, toolValues)
                    : ["The reply was not valid JSON for the schema."];

                if (problems.Count == 0)
                {
                    var citations = AnswerChecks.Labels(parsed!);
                    var quotesTool = toolValues.Any(r => r is { Found: true, Value: not null });
                    var confidence = AnswerConfidence.Compute(topScore, citations.Count, quotesTool, firstTry: attempt == 0);
                    logger.LogInformation("JSON answer passed the checks on attempt {Attempt} (confidence {Confidence}).", attempt + 1, confidence);
                    return Results.Ok(new StructuredAnswer(parsed!.Answer, citations, confidence, Fallback: false));
                }

                logger.LogWarning("JSON answer attempt {Attempt} failed: {Problems}. Reply: {Reply}",
                    attempt + 1, string.Join(" | ", problems), reply.Text);

                // The bad reply stays in the history, then the reasons: the model sees what it wrote and what to fix.
                messages.AddRange(reply.Messages);
                messages.Add(new ChatMessage(ChatRole.User, RetryMessage(problems)));
            }

            // 4. Every attempt failed: the code builds the answer. Logged, so a rising fallback rate shows up.
            var fallback = StructuredAnswer.FallbackFrom(toolValues, topScore);
            logger.LogWarning("JSON answer: fallback after {Attempts} attempts ({Kind}).",
                maxRetries + 1, fallback.Citations.Count > 0 ? "from the tool value" : "refusal");
            return Results.Ok(fallback);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Model call failed.");
            return Results.Problem(ChatEndpoints.ModelFailed, statusCode: 503);
        }
    }

    internal static string RetryMessage(IEnumerable<string> problems) =>
        $"{RetryOpening}\n- {string.Join("\n- ", problems)}\nReply again with the corrected JSON.";
}
