using System.Runtime.CompilerServices;
using FinDoc.Api.Usage;
using FinDoc.Core.Usage;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinDoc.Tests.Usage;

public class UsageTrackingChatClientTests
{
    private static readonly ModelPrice Price = new()
    {
        InputPerMillion = 0.40m,
        CachedInputPerMillion = 0.10m,
        OutputPerMillion = 1.60m,
    };

    private readonly ListSink _sink = new();

    [Fact]
    public async Task A_call_is_saved_with_its_tokens_cost_latency_and_request()
    {
        var inner = new FakeChatClient
        {
            Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"))
            {
                ModelId = "gpt-4.1-mini-2025-04-14",
                Usage = new UsageDetails { InputTokenCount = 1_000, CachedInputTokenCount = 200, OutputTokenCount = 100 },
            },
        };

        await Tracker(inner, "/chat/json").GetResponseAsync("question");

        var call = Assert.Single(_sink.Calls);
        Assert.Equal("req-1", call.RequestId);
        Assert.Equal("/chat/json", call.Endpoint);
        Assert.Equal("gpt-4.1-mini-2025-04-14", call.Model);
        Assert.Equal((1_000, 200, 100), (call.InputTokens, call.CachedInputTokens, call.OutputTokens));
        Assert.Equal(0.0005m, call.CostUsd); // 800 × 0.40 + 200 × 0.10 + 100 × 1.60 = 500 per 1M
        Assert.Equal(250, call.LatencyMs);   // the stepping clock: 250 ms between two readings
    }

    [Fact]
    public async Task A_stream_passes_through_unchanged_and_its_usage_update_is_saved()
    {
        var inner = new FakeChatClient
        {
            Updates =
            [
                new ChatResponseUpdate(ChatRole.Assistant, "Hel"),
                new ChatResponseUpdate(ChatRole.Assistant, "lo"),
                new ChatResponseUpdate
                {
                    Contents = [new UsageContent(new UsageDetails { InputTokenCount = 5_156, OutputTokenCount = 97 })],
                },
            ],
        };

        var text = "";
        await foreach (var update in Tracker(inner, "/chat").GetStreamingResponseAsync("question"))
            text += update.Text;

        Assert.Equal("Hello", text);
        var call = Assert.Single(_sink.Calls);
        Assert.Equal((5_156, 97), (call.InputTokens, call.OutputTokens));
        Assert.Equal(0.0022176m, call.CostUsd);
        Assert.Equal("qwen-configured", call.Model); // no model id in the updates → the configured name
    }

    [Fact]
    public async Task A_stream_stopped_early_is_still_saved()
    {
        // The client disconnected after the first token: no usage update arrived, but the call happened.
        var inner = new FakeChatClient
        {
            Updates = [new ChatResponseUpdate(ChatRole.Assistant, "Hel"), new ChatResponseUpdate(ChatRole.Assistant, "lo")],
        };

        await foreach (var _ in Tracker(inner, "/chat").GetStreamingResponseAsync("question"))
            break;

        var call = Assert.Single(_sink.Calls);
        Assert.Equal(0, call.InputTokens); // the under-count: usage comes in the last update
    }

    [Fact]
    public async Task A_failed_save_never_fails_the_answer()
    {
        _sink.Fail = true;
        var inner = new FakeChatClient { Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "the answer")) };

        var response = await Tracker(inner, "/chat/json").GetResponseAsync("question");

        Assert.Equal("the answer", response.Text);
    }

    private UsageTrackingChatClient Tracker(IChatClient inner, string path) => new(
        inner, Price, "qwen-configured", _sink,
        new HttpContextAccessor { HttpContext = new DefaultHttpContext { TraceIdentifier = "req-1", Request = { Path = path } } },
        NullLogger<UsageTrackingChatClient>.Instance,
        new SteppingTimeProvider());

    private sealed class ListSink : IModelCallSink
    {
        public List<ModelCall> Calls { get; } = [];

        public bool Fail { get; set; }

        public Task SaveAsync(ModelCall call, CancellationToken ct)
        {
            if (Fail)
                throw new InvalidOperationException("database down");
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }

    /// <summary>A clock in milliseconds that moves 250 ms each time it's read, so latency is exact.</summary>
    private sealed class SteppingTimeProvider : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => 1_000;

        public override long GetTimestamp()
        {
            var now = _now;
            _now += 250;
            return now;
        }
    }

    private sealed class FakeChatClient : IChatClient
    {
        public ChatResponse Response { get; init; } = new();

        public ChatResponseUpdate[] Updates { get; init; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Response);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in Updates)
            {
                await Task.Yield();
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
