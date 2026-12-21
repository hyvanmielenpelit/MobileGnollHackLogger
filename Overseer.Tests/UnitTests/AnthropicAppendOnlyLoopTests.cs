using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Overseer.Services;
using Overseer.Services.Agents;
using Overseer.Services.Providers;
using Overseer.Services.Tools;
using Overseer.Tests.Helpers;
using Xunit;

namespace Overseer.Tests.UnitTests;

/// <summary>
/// The agent loop with the real <see cref="AnthropicProvider"/> over scripted streams: every request of a
/// turn extends the one before it, which is what keeps a replayed thinking block valid. No network.
/// </summary>
public class AnthropicAppendOnlyLoopTests
{
    private const string LookupTool = "mock_tool";
    private const string SnapshotTool = "refresh_snapshot";
    private const string ClientTool = "client_tool";

    // --- Scripted streams ------------------------------------------------------------------------

    private static string Data(string json) => "data: " + json + "\n\n";

    private static string Str(string text) => JsonSerializer.Serialize(text);

    private static string Block(int index, string startBlock, params string[] deltas) =>
        Data($"{{\"type\":\"content_block_start\",\"index\":{index},\"content_block\":{startBlock}}}")
        + string.Concat(deltas.Select(d => Data($"{{\"type\":\"content_block_delta\",\"index\":{index},\"delta\":{d}}}")))
        + Data($"{{\"type\":\"content_block_stop\",\"index\":{index}}}");

    private static string Thinking(int index, string text, string signature) =>
        Block(index, """{"type":"thinking","thinking":"","signature":""}""",
            $"{{\"type\":\"thinking_delta\",\"thinking\":{Str(text)}}}",
            $"{{\"type\":\"signature_delta\",\"signature\":{Str(signature)}}}");

    private static string Text(int index, string text) =>
        Block(index, """{"type":"text","text":""}""", $"{{\"type\":\"text_delta\",\"text\":{Str(text)}}}");

    private static string ToolUse(int index, string id, string name = LookupTool) =>
        Block(index, $"{{\"type\":\"tool_use\",\"id\":{Str(id)},\"name\":{Str(name)},\"input\":{{}}}}",
            """{"type":"input_json_delta","partial_json":"{\"query\":"}""",
            """{"type":"input_json_delta","partial_json":"\"gnoll\"}"}""");

    private static string ServerToolUse(int index, string id) =>
        Block(index, $"{{\"type\":\"server_tool_use\",\"id\":{Str(id)},\"name\":\"web_search\",\"input\":{{}}}}",
            """{"type":"input_json_delta","partial_json":"{\"query\":\"gnoll news\"}"}""");

    private static string Message(string stopReason, params string[] blocks) =>
        Data("""{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-6","content":[],"usage":{"input_tokens":10,"output_tokens":1}}}""")
        + string.Concat(blocks)
        + Data($"{{\"type\":\"message_delta\",\"delta\":{{\"stop_reason\":{Str(stopReason)}}},\"usage\":{{\"output_tokens\":5}}}}")
        + Data("""{"type":"message_stop"}""");

    private static string ToolRound(int round, string toolName = LookupTool) =>
        Message("tool_use", Thinking(0, $"Reasoning {round}", $"sig_{round}"), ToolUse(1, $"toolu_{round}", toolName));

    private static string Answer(string text = "The answer.") =>
        Message("end_turn", Thinking(0, "Final reasoning", "sig_final"), Text(1, text));

    // --- Fakes -----------------------------------------------------------------------------------

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string[] _responses;

        public CapturingHandler(string[] responses) => _responses = responses;

        public List<JsonObject> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int index = Requests.Count;
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add(JsonNode.Parse(body)!.AsObject());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responses[index], Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private sealed class FixedHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public FixedHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class SwitchableClientBridge : IClientToolBridge
    {
        public bool IsClientConnected { get; set; } = true;

        public Task<ToolResult> SendToolRequestAsync(Overseer.Services.Privacy.SessionRef sessionRef, string toolName, JsonElement parameters, CancellationToken cancellationToken)
            => Task.FromResult(new ToolResult { Success = true, Content = "Client result" });
    }

    private sealed class FakeTool : IToolHandler
    {
        private readonly Func<int, string> _content;
        private int _calls;

        public FakeTool(string name, Func<int, string> content, ToolExecutionLocation location = ToolExecutionLocation.Server)
        {
            ToolName = name;
            _content = content;
            ExecutionLocation = location;
        }

        public int Calls => _calls;
        public string ToolName { get; }
        public string Description { get; set; } = "A fake tool";
        public ToolExecutionLocation ExecutionLocation { get; }
        public ToolCategory Category => ToolCategory.InformationRetrieval;
        public int TimeoutSeconds => 10;
        public JsonElement ParameterSchema => JsonSerializer.SerializeToElement(new { type = "object" });

        public Task<ToolResult> ExecuteAsync(JsonElement parameters, ToolExecutionContext context, CancellationToken cancellationToken)
            => Task.FromResult(new ToolResult { Success = true, Content = _content(++_calls) });
    }

    /// <summary>The Anthropic wire format without the append-only requirement, as the other providers run.</summary>
    private sealed class RewritableAnthropicProvider : AnthropicProvider, IAiProvider
    {
        public RewritableAnthropicProvider() : base(new ConfigurationBuilder().Build()) { }

        public new bool RequiresAppendOnlyHistory => false;
    }

    private sealed record Turn(List<JsonObject> Requests, AgentRunResult Result, FakeTool Lookup);

    private static async Task<Turn> RunAsync(
        string[] responses, int maxToolIterations = 22, AgentRunBudget? budget = null, bool webSearch = false,
        IAiProvider? provider = null, bool disconnectClientOnLookup = false)
    {
        provider ??= new AnthropicProvider(new ConfigurationBuilder().Build());
        var config = new ConfigurationBuilder().Build();
        var bridge = new SwitchableClientBridge();
        var lookup = new FakeTool(LookupTool, call =>
        {
            if (disconnectClientOnLookup) bridge.IsClientConnected = false;
            return $"Lookup result {call}";
        });
        var tools = new List<IToolHandler>
        {
            lookup,
            new FakeTool(SnapshotTool, SnapshotText),
            new FakeTool(ClientTool, _ => "Client result", ToolExecutionLocation.Client)
        };

        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = new CapturingHandler(responses);
        var runner = new AgentLoopRunner(
            new[] { provider },
            new ToolRegistry(tools, bridge, NullLogger<ToolRegistry>.Instance),
            new ToolExecutor(tools, bridge, NullLogger<ToolExecutor>.Instance, cache, config),
            new FixedHttpClientFactory(handler),
            config,
            services.GetRequiredService<IServiceScopeFactory>(),
            TestKnowledgeBase.Empty,
            new ModelMetadataService(),
            NullLogger<AgentLoopRunner>.Instance);

        var request = new AgentRunRequest
        {
            ProviderName = provider.ProviderName,
            ModelId = "claude-opus-5-6",
            ApiKey = "test-key",
            CredentialKey = "append-only-test:key",
            SystemPrompt = "You are the assistant.",
            SeedHistory = new List<object> { new { role = "user", content = "Tell me about gnolls." } },
            AiProvider = provider,
            MaxToolIterations = maxToolIterations,
            EnableToolUse = true,
            EnableClientTools = true,
            EnableWebSearch = webSearch,
            ApplyTurnGuidance = true,
            ToolExecutionContext = new ToolExecutionContext
            {
                SessionId = Overseer.Services.Privacy.SessionRef.Persistent(1),
                MaxResultLength = 200000,
                MaxCallsPerSession = 1000
            }
        };

        var result = new AgentRunResult();
        await foreach (var _ in runner.RunAsync(request, budget, result, TestContext.Current.CancellationToken)) { }

        Assert.Equal(responses.Length, handler.Requests.Count);
        return new Turn(handler.Requests, result, lookup);
    }

    private static string SnapshotText(int call) => $"Snapshot {call}: " + new string((char)('a' + call), 21000);

    // --- Assertions ------------------------------------------------------------------------------

    /// <summary>A copy without cache markers, with every plain string content as the one text block it stands for.</summary>
    private static JsonNode? Normalize(JsonNode? node)
    {
        var copy = node?.DeepClone();
        Visit(copy);
        return copy;

        static void Visit(JsonNode? current)
        {
            if (current is JsonObject obj)
            {
                obj.Remove("cache_control");
                if (obj.ContainsKey("role") && obj["content"] is JsonValue text)
                {
                    obj["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text.GetValue<string>() });
                }
                foreach (var pair in obj.ToList()) Visit(pair.Value);
            }
            else if (current is JsonArray array)
            {
                foreach (var item in array) Visit(item);
            }
        }
    }

    private static void AssertSame(JsonNode? expected, JsonNode? actual, string what) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{what} changed.\nBefore: {expected?.ToJsonString()}\nAfter: {actual?.ToJsonString()}");

    private static void AssertEachRequestExtendsThePrevious(IReadOnlyList<JsonObject> requests)
    {
        for (int r = 1; r < requests.Count; r++)
        {
            var before = requests[r - 1];
            var after = requests[r];
            AssertSame(Normalize(before["system"]), Normalize(after["system"]), $"Request {r}: system");
            AssertSame(Normalize(before["tools"]), Normalize(after["tools"]), $"Request {r}: tools");

            var earlier = Normalize(before["messages"])!.AsArray();
            var later = Normalize(after["messages"])!.AsArray();
            Assert.True(later.Count >= earlier.Count, $"Request {r} has fewer messages.");
            for (int m = 0; m < earlier.Count - 1; m++)
            {
                AssertSame(earlier[m], later[m], $"Request {r}: message {m}");
            }

            // Text may be added to the end of the message the earlier request ended with.
            var lastBefore = earlier[^1]!;
            var lastAfter = later[earlier.Count - 1]!;
            Assert.Equal(lastBefore["role"]!.GetValue<string>(), lastAfter["role"]!.GetValue<string>());
            var blocksBefore = lastBefore["content"]!.AsArray();
            var blocksAfter = lastAfter["content"]!.AsArray();
            Assert.True(blocksAfter.Count >= blocksBefore.Count, $"Request {r}: message {earlier.Count - 1} lost blocks.");
            for (int b = 0; b < blocksAfter.Count; b++)
            {
                if (b < blocksBefore.Count) AssertSame(blocksBefore[b], blocksAfter[b], $"Request {r}: block {b} of message {earlier.Count - 1}");
                else Assert.Equal("text", blocksAfter[b]!["type"]!.GetValue<string>());
            }
        }
    }

    private static int Count(JsonNode node, string value)
    {
        string json = node.ToJsonString();
        return (json.Length - json.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;
    }

    private static void AssertFinalCallKeepsToolsButDisablesThem(Turn turn)
    {
        AssertEachRequestExtendsThePrevious(turn.Requests);

        var last = turn.Requests[^1];
        Assert.NotEmpty(last["tools"]!.AsArray());
        Assert.Equal("""{"type":"none"}""", last["tool_choice"]!.ToJsonString());
        Assert.All(turn.Requests.SkipLast(1), r => Assert.False(r.ContainsKey("tool_choice")));

        Assert.Equal(1, Count(last["messages"]!, AgentLoopRunner.ForcedFinalInstruction));
        Assert.Equal(0, Count(turn.Requests[^2]["messages"]!, AgentLoopRunner.ForcedFinalInstruction));
        Assert.Contains("The answer.", turn.Result.FinalText);
    }

    private static List<string> BlockTypes(JsonNode message) =>
        message["content"]!.AsArray().Select(b => b!["type"]!.GetValue<string>()).ToList();

    // --- Scenarios -------------------------------------------------------------------------------

    [Fact]
    public async Task OrdinaryLoop_ExtendsEveryRequest_AndNeverSendsToolChoice()
    {
        var turn = await RunAsync(new[] { ToolRound(0), ToolRound(1), ToolRound(2), Answer() });

        AssertEachRequestExtendsThePrevious(turn.Requests);
        Assert.All(turn.Requests, r => Assert.False(r.ContainsKey("tool_choice")));
        foreach (string signature in new[] { "sig_0", "sig_1", "sig_2" })
        {
            Assert.Equal(1, Count(turn.Requests[^1]["messages"]!, signature));
        }
    }

    [Fact]
    public async Task RoundLimit_FinalCallKeepsTheToolsAndDisablesThem()
    {
        var turn = await RunAsync(new[] { ToolRound(0), ToolRound(1), Answer() }, maxToolIterations: 2);

        Assert.Equal("iteration_limit", turn.Result.TerminationReason);
        AssertFinalCallKeepsToolsButDisablesThem(turn);
    }

    [Fact]
    public async Task ModelCallBudget_FinalCallKeepsTheToolsAndDisablesThem()
    {
        var budget = new AgentRunBudget { MaxSubAgentRuns = 3, MaxTotalModelCalls = 2 };

        var turn = await RunAsync(new[] { ToolRound(0), ToolRound(1), Answer() }, budget: budget);

        Assert.Equal("budget_exhausted", turn.Result.TerminationReason);
        AssertFinalCallKeepsToolsButDisablesThem(turn);
    }

    [Fact]
    public async Task RecoveryOfAnEmptyAnswer_KeepsTheToolsAndDisablesThem()
    {
        var empty = Message("end_turn", Thinking(0, "Nothing visible", "sig_empty"));

        var turn = await RunAsync(new[] { ToolRound(0), empty, Answer() });

        Assert.True(turn.Result.UnfinishedAnswerRecovered);
        AssertFinalCallKeepsToolsButDisablesThem(turn);
        Assert.Equal(0, Count(turn.Requests[^1]["messages"]!, "sig_empty"));
    }

    [Fact]
    public async Task ACallMadeWhileCallsAreDisabled_IsRefused()
    {
        var budget = new AgentRunBudget { MaxSubAgentRuns = 3, MaxTotalModelCalls = 1 };

        var turn = await RunAsync(new[] { ToolRound(0), ToolRound(1), Answer() }, budget: budget);

        AssertEachRequestExtendsThePrevious(turn.Requests);
        Assert.Equal(1, turn.Lookup.Calls);
        Assert.Contains("is not available in this conversation", turn.Requests[^1]["messages"]!.ToJsonString());
    }

    [Fact]
    public async Task TwoLargeSnapshots_BothStayInTheHistory()
    {
        var turn = await RunAsync(new[] { ToolRound(0, SnapshotTool), ToolRound(1, SnapshotTool), Answer() });

        AssertEachRequestExtendsThePrevious(turn.Requests);
        Assert.Equal(1, Count(turn.Requests[^1]["messages"]!, SnapshotText(1)));
        Assert.Equal(1, Count(turn.Requests[^1]["messages"]!, SnapshotText(2)));
    }

    [Fact]
    public async Task WebSearchBesideAnOverseerTool_IsReplayedInOrderWithItsCitations()
    {
        const string searchResult =
            """{"type":"web_search_tool_result","tool_use_id":"srvtoolu_1","content":[{"type":"web_search_result","url":"https://example.test/gnolls","title":"Gnolls","encrypted_content":"enc_content","page_age":null}]}""";
        const string citation =
            """{"type":"web_search_result_location","url":"https://example.test/gnolls","title":"Gnolls","encrypted_index":"enc_index","cited_text":"Gnolls are hyenas."}""";
        var search = Message("tool_use",
            Thinking(0, "Search first", "sig_a"),
            ServerToolUse(1, "srvtoolu_1"),
            Block(2, searchResult),
            Thinking(3, "Now the wiki", "sig_b"),
            Block(4, """{"type":"text","text":"","citations":[]}""",
                """{"type":"text_delta","text":"Gnolls are hyenas."}""",
                $"{{\"type\":\"citations_delta\",\"citation\":{citation}}}"),
            ToolUse(5, "toolu_1"));

        var turn = await RunAsync(new[] { search, ToolRound(2), Answer() }, webSearch: true);

        AssertEachRequestExtendsThePrevious(turn.Requests);
        var replayed = turn.Requests[^1]["messages"]![1]!;
        Assert.Equal(
            new[] { "thinking", "server_tool_use", "web_search_tool_result", "thinking", "text", "tool_use" },
            BlockTypes(replayed));
        var blocks = replayed["content"]!.AsArray();
        Assert.Equal("gnoll news", blocks[1]!["input"]!["query"]!.GetValue<string>());
        AssertSame(JsonNode.Parse(searchResult), blocks[2], "The search result");
        AssertSame(JsonNode.Parse($"[{citation}]"), blocks[4]!["citations"], "The citations");
    }

    [Fact]
    public async Task PendingWebSearchBesideAnOverseerTool_IsReplayedWithoutThinkingOrServerBlocks()
    {
        var pending = Message("tool_use",
            Thinking(0, "Private reasoning", "sig_pending"),
            Text(1, "Looking it up."),
            ServerToolUse(2, "srvtoolu_pending"),
            ToolUse(3, "toolu_pending"));

        var turn = await RunAsync(new[] { ToolRound(0), pending, ToolRound(2), Answer() }, webSearch: true);

        AssertEachRequestExtendsThePrevious(turn.Requests);
        foreach (var request in turn.Requests.Skip(2))
        {
            var messages = request["messages"]!;
            Assert.Equal(new[] { "text", "tool_use" }, BlockTypes(messages[3]!));
            Assert.Equal("Looking it up.", messages[3]!["content"]![0]!["text"]!.GetValue<string>());
            Assert.Equal(0, Count(messages, "sig_pending"));
            Assert.Equal(0, Count(messages, "Private reasoning"));
            Assert.Equal(0, Count(messages, "srvtoolu_pending"));
            Assert.Equal(1, Count(messages, "sig_0"));
        }
    }

    [Fact]
    public async Task ToolAvailabilityChangingMidTurn_DoesNotChangeTheTools()
    {
        var turn = await RunAsync(new[] { ToolRound(0), ToolRound(1), Answer() }, disconnectClientOnLookup: true);

        AssertEachRequestExtendsThePrevious(turn.Requests);
        Assert.Equal(1, Count(turn.Requests[^1]["tools"]!, ClientTool));
    }

    [Fact]
    public async Task ZeroToolIterations_SendsNeitherToolsNorToolChoice()
    {
        var turn = await RunAsync(new[] { Answer() }, maxToolIterations: 0);

        var request = Assert.Single(turn.Requests);
        Assert.False(request.ContainsKey("tools"));
        Assert.False(request.ContainsKey("tool_choice"));
    }

    // --- Controls: a provider without the requirement ----------------------------------------------

    [Fact]
    public async Task Control_WithoutTheRequirement_TheFinalCallCarriesNoTools()
    {
        var turn = await RunAsync(
            new[] { ToolRound(0), ToolRound(1), Answer() }, maxToolIterations: 2, provider: new RewritableAnthropicProvider());

        Assert.True(turn.Requests[^2].ContainsKey("tools"));
        Assert.False(turn.Requests[^1].ContainsKey("tools"));
        Assert.False(turn.Requests[^1].ContainsKey("tool_choice"));
    }

    [Fact]
    public async Task Control_WithoutTheRequirement_TheEarlierSnapshotIsReplaced()
    {
        var turn = await RunAsync(
            new[] { ToolRound(0, SnapshotTool), ToolRound(1, SnapshotTool), Answer() }, provider: new RewritableAnthropicProvider());

        var messages = turn.Requests[^1]["messages"]!;
        Assert.Equal(0, Count(messages, SnapshotText(1)));
        Assert.Equal(1, Count(messages, SnapshotText(2)));
        Assert.Equal(1, Count(messages, "superseded by the updated snapshot"));
    }
}
