using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FinDoc.Api.Chat;
using FinDoc.Core.Answers;
using FinDoc.Core.Retrieval;
using FinDoc.Tests.Metrics;

namespace FinDoc.Tests.Chat;

/// <summary>
/// POST /chat/json with a scripted fake model: each call gets the next reply in the script, and every request is
/// recorded. Call 1 = tools + plain text, call 2 = the schema; a reply that fails the checks gets one retry (default).
/// </summary>
public class JsonAnswerEndpointTests
{
    private static readonly RetrievedChunk Item8 = new("tesla-fy2025", "Item 8", "granted approximately 423.7 million shares", 0.71);
    private static readonly RetrievedChunk Item7 = new("tesla-fy2025", "Item 7", "total revenues", 0.52);
    private const string Item8Label = "sources-[tesla-fy2025]-[Item 8]";
    private const string Apple8 = "sources-[apple-fy2026]-[Item 8]";

    private const string FreeText = $"About 423.7 million shares {Item8Label}";
    private const string ValidJson = $$"""{"answer":"About 423.7 million shares {{Item8Label}}","citations":["{{Item8Label}}"]}""";
    private const string BrokenJson = """{"answer":"About 423.7""";

    [Fact]
    public async Task Valid_first_time_takes_two_model_calls()
    {
        var model = new ScriptedChatClient(FreeText, ValidJson);

        var answer = Answer(await Ask(model));

        Assert.Equal(2, model.Calls);
        Assert.Equal(($"About 423.7 million shares {Item8Label}", 0.65, false), (answer.Answer, answer.Confidence, answer.Fallback));
        Assert.Equal(new[] { Item8Label }, answer.Citations);

        // Call 1: the tool offered, no schema. Call 2: the schema, no tools, after the request for JSON.
        var (_, first) = model.Requests[0];
        Assert.Equal("get_financial_metric", Assert.Single(first!.Tools!).Name);
        Assert.Null(first.ResponseFormat);

        var (secondMessages, second) = model.Requests[1];
        Assert.True(second!.Tools is null or { Count: 0 });
        Assert.NotNull(Assert.IsType<ChatResponseFormatJson>(second.ResponseFormat).Schema);
        Assert.Equal(JsonAnswerEndpoint.JsonRequest, secondMessages[^1].Text);
        Assert.Contains(secondMessages, m => m.Role == ChatRole.Assistant && m.Text == FreeText);
    }

    [Fact]
    public async Task Error_first_time_does_retry()
    {
        var model = new ScriptedChatClient(FreeText, BrokenJson, ValidJson);

        var answer = Answer(await Ask(model));

        Assert.Equal(3, model.Calls);
        Assert.False(answer.Fallback);
        Assert.Equal(0.55, answer.Confidence); // no first-try 0.1

        // The retry carries the bad reply and the reason after it.
        var (retryMessages, _) = model.Requests[2];
        Assert.Equal(BrokenJson, retryMessages[^2].Text);
        Assert.StartsWith(JsonAnswerEndpoint.RetryOpening, retryMessages[^1].Text);
        Assert.Contains("not valid JSON", retryMessages[^1].Text);
    }

    [Fact]
    public async Task A_made_up_citation_is_retried_with_its_reason()
    {
        const string madeUp = """{"answer":"About 423.7 million shares","citations":["sources-[tesla-fy2025]-[Item 1A]"]}""";
        var model = new ScriptedChatClient(FreeText, madeUp, ValidJson);

        var answer = Answer(await Ask(model));

        Assert.False(answer.Fallback);
        Assert.Contains("sources-[tesla-fy2025]-[Item 1A] was not one of the sources sent", model.Requests[2].Messages[^1].Text);
    }

    [Fact]
    public async Task Invalid_twice_returns_the_refusal_fallback()
    {
        const string uncited = """{"answer":"About 423.7 million shares","citations":[]}""";
        var model = new ScriptedChatClient(FreeText, BrokenJson, uncited);

        var answer = Answer(await Ask(model));

        Assert.Equal(3, model.Calls); // call 1 + the JSON call + one retry; the fallback is code, not a call
        Assert.Equal(("Not in Source", 0.0, true), (answer.Answer, answer.Confidence, answer.Fallback));
        Assert.Empty(answer.Citations);
    }

    [Fact]
    public async Task When_the_tool_found_a_value_the_fallback_quotes_it()
    {
        // Call 1 runs the tool through the real function-invocation layer (2 model calls), then both JSON replies
        // convert the number instead of quoting it.
        const string converted = $$"""{"answer":"Apple's net income was about $132.2 billion {{Apple8}}","citations":["{{Apple8}}"]}""";
        var model = new ScriptedChatClient(
            new FunctionCallContent("call-1", "get_financial_metric",
                new Dictionary<string, object?> { ["company"] = "Apple", ["metric"] = "net_income", ["fiscalYear"] = 2026 }),
            $"Apple's net income was about $132.2 billion {Apple8}",
            converted,
            converted);

        var answer = Answer(await Ask(new FunctionInvokingChatClient(model), question: "Apple's net income in fiscal 2026?"));

        Assert.Equal(4, model.Calls);
        Assert.Contains("must quote that number exactly", model.Requests[3].Messages[^1].Text);
        Assert.True(answer.Fallback);
        Assert.Equal($"Apple net_income, fiscal 2026: 132175 USD millions {Apple8}", answer.Answer);
        Assert.Equal(new[] { Apple8 }, answer.Citations);
        Assert.Equal(0.65, answer.Confidence); // 0.497 + 0.05 + tool 0.1, no first-try
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    public async Task Always_invalid_takes_two_calls_plus_one_per_retry(int maxRetries, int calls)
    {
        var model = new ScriptedChatClient(FreeText, BrokenJson, BrokenJson, BrokenJson);

        var answer = Answer(await Ask(model, maxRetries: maxRetries));

        Assert.Equal(calls, model.Calls);
        Assert.True(answer.Fallback);
    }

    [Fact]
    public async Task A_model_failure_is_a_503_and_not_retried()
    {
        var model = new ScriptedChatClient(new HttpRequestException("Connection refused"));

        var result = await Ask(model);

        Assert.Equal(1, model.Calls);
        Assert.Equal(503, Assert.IsType<ProblemHttpResult>(result).StatusCode);
    }

    private static Task<IResult> Ask(IChatClient chatClient, string question = "How many shares were granted?", int maxRetries = 1) =>
        JsonAnswerEndpoint.AnswerAsJsonAsync(
            new ChatRequest(question, null), new FixedRetriever([Item8, Item7]), chatClient, FinancialMetricToolTests.NewTool(),
            Options.Create(new JsonAnswerSettings { MaxRetries = maxRetries }), NullLoggerFactory.Instance, CancellationToken.None);

    private static StructuredAnswer Answer(IResult result) => Assert.IsType<Ok<StructuredAnswer>>(result).Value!;

    private sealed class FixedRetriever(List<RetrievedChunk> chunks) : IRetriever
    {
        public Task<List<RetrievedChunk>> SearchAsync(string question, int k = 5, string? report = null, CancellationToken ct = default) =>
            Task.FromResult(chunks);
    }

    /// <summary>
    /// Replies in script order: a string is the reply text, an AIContent (a tool call) is sent as is, an exception
    /// is thrown. Records a copy of each request's messages and options.
    /// </summary>
    private sealed class ScriptedChatClient(params object[] script) : IChatClient
    {
        public List<(List<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];
        public int Calls => Requests.Count;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add((messages.ToList(), options));
            if (Calls > script.Length)
                throw new InvalidOperationException($"Unexpected call {Calls}: the script has {script.Length} replies.");

            return script[Calls - 1] switch
            {
                Exception ex => Task.FromException<ChatResponse>(ex),
                AIContent content => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content]))),
                var text => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, (string)text))),
            };
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("/chat/json doesn't stream.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
