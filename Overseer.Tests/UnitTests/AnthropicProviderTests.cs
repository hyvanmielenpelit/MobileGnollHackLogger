using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Overseer.Services;
using Overseer.Services.Providers;
using Overseer.Services.Tools;
using Xunit;

namespace Overseer.Tests.UnitTests;

public class AnthropicProviderTests
{
    private static IConfiguration CreateConfig()
    {
        return new ConfigurationBuilder().Build();
    }

    [Fact]
    public void PrepareMessageHistory_PreservesSystemMessages_AndBuildChatRequestBodyHoistsThem()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var rawMessages = new List<object>
        {
            provider.FormatMessage("system", "You are a specialized subagent.", null),
            provider.FormatMessage("user", "Hello, do this task.", null)
        };

        var prepared = provider.PrepareMessageHistory(rawMessages);
        Assert.Equal(2, prepared.Count);

        var requestBody = provider.BuildChatRequestBody("claude-3-7-sonnet-20250219", prepared, 1024, null, new ToolsForRequest());

        Assert.True(requestBody.ContainsKey("system"));
        Assert.Equal("You are a specialized subagent.", requestBody["system"]);

        var messages = requestBody["messages"] as List<object>;
        Assert.NotNull(messages);
        Assert.Single(messages);
        Assert.Equal("user", ProviderHelper.GetProperty(messages[0], "role")?.ToString());
        var content = ProviderHelper.GetProperty(messages[0], "content");
        if (content is IEnumerable<object> blocks)
        {
            var firstBlock = System.Linq.Enumerable.First(blocks);
            Assert.Equal("Hello, do this task.", ProviderHelper.GetProperty(firstBlock, "text")?.ToString());
        }
        else
        {
            Assert.Equal("Hello, do this task.", content?.ToString());
        }
    }

    [Fact]
    public void PrepareMessageHistory_PreservesAlternation_WhenMultipleUserMessagesExist()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var rawMessages = new List<object>
        {
            provider.FormatMessage("system", "System prompt", null),
            provider.FormatMessage("user", "First user prompt", null),
            provider.FormatMessage("user", "Second user prompt", null)
        };

        var prepared = provider.PrepareMessageHistory(rawMessages);
        Assert.Equal(4, prepared.Count); // system, user, inserted assistant filler, user

        var requestBody = provider.BuildChatRequestBody("claude-3-7-sonnet-20250219", prepared, 1024, null, new ToolsForRequest());
        Assert.Equal("System prompt", requestBody["system"]);

        var messages = requestBody["messages"] as List<object>;
        Assert.NotNull(messages);
        Assert.Equal(3, messages.Count);
        Assert.Equal("user", ProviderHelper.GetProperty(messages[0], "role")?.ToString());
        Assert.Equal("assistant", ProviderHelper.GetProperty(messages[1], "role")?.ToString());
        Assert.Equal("user", ProviderHelper.GetProperty(messages[2], "role")?.ToString());
    }

    [Fact]
    public void AppendToolResultsToHistory_RetainsSystemPromptAcrossToolRounds()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var history = new List<object>
        {
            provider.FormatMessage("system", "Subagent instructions", null),
            provider.FormatMessage("user", "Investigate something", null)
        };

        var prepared = provider.PrepareMessageHistory(history);

        // Assistant makes a tool call
        var toolCalls = new List<JsonElement>
        {
            JsonDocument.Parse("{\"id\":\"tc_123\",\"name\":\"wiki_search\",\"arguments\":\"{\\\"query\\\":\\\"gnoll\\\"}\"}").RootElement
        };
        provider.AppendAssistantToolCallsToHistory(prepared, "Searching wiki...", toolCalls, null);

        // Tool returns results
        var toolResults = new List<ProviderToolResult>
        {
            new ProviderToolResult { ToolCallId = "tc_123", ToolName = "wiki_search", Content = "Gnolls are hyena-like creatures.", Success = true }
        };
        provider.AppendToolResultsToHistory(prepared, toolResults);

        // Verify system prompt survived across the entire tool cycle
        var requestBody = provider.BuildChatRequestBody("claude-3-7-sonnet-20250219", prepared, 1024, null, new ToolsForRequest());
        Assert.True(requestBody.ContainsKey("system"));
        Assert.Equal("Subagent instructions", requestBody["system"]);
    }

    [Fact]
    public void AppendUserTextToHistory_JoinsTheTrailingToolResultsMessage()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            provider.FormatMessage("system", "Instructions", null),
            provider.FormatMessage("user", "Investigate something", null)
        });

        var toolCalls = new List<JsonElement>
        {
            JsonDocument.Parse("{\"id\":\"tc_1\",\"name\":\"wiki_search\",\"arguments\":\"{}\"}").RootElement
        };
        provider.AppendAssistantToolCallsToHistory(prepared, "", toolCalls, null);
        provider.AppendToolResultsToHistory(prepared, new List<ProviderToolResult>
        {
            new ProviderToolResult { ToolCallId = "tc_1", ToolName = "wiki_search", Content = "Found it.", Success = true }
        });
        int countBefore = prepared.Count;

        provider.AppendUserTextToHistory(prepared, "Answer now.");

        Assert.Equal(countBefore, prepared.Count);
        var last = prepared[^1];
        Assert.Equal("user", ProviderHelper.GetProperty(last, "role")?.ToString());
        var blocks = Assert.IsAssignableFrom<IEnumerable<object>>(ProviderHelper.GetProperty(last, "content")).ToList();
        Assert.Equal(2, blocks.Count);
        Assert.Equal("tool_result", ProviderHelper.GetProperty(blocks[0], "type")?.ToString());
        Assert.Equal("text", ProviderHelper.GetProperty(blocks[1], "type")?.ToString());
        Assert.Equal("Answer now.", ProviderHelper.GetProperty(blocks[1], "text")?.ToString());

        var requestBody = provider.BuildChatRequestBody("claude-3-7-sonnet-20250219", prepared, 1024, null, new ToolsForRequest());
        var messages = requestBody["messages"] as List<object>;
        Assert.NotNull(messages);
        Assert.Equal(
            new[] { "user", "assistant", "user" },
            messages.Select(m => ProviderHelper.GetProperty(m, "role")?.ToString()).ToArray());
    }

    [Fact]
    public void AppendUserTextToHistory_AddsAUserMessageWhenTheLastMessageIsNotAUserMessage()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            provider.FormatMessage("user", "Question", null),
            provider.FormatMessage("assistant", "Partial answer", null)
        });
        int countBefore = prepared.Count;

        provider.AppendUserTextToHistory(prepared, "Answer now.");

        Assert.Equal(countBefore + 1, prepared.Count);
        Assert.Equal("assistant", ProviderHelper.GetProperty(prepared[^2], "role")?.ToString());
        var last = prepared[^1];
        Assert.Equal("user", ProviderHelper.GetProperty(last, "role")?.ToString());
        var block = Assert.Single(Assert.IsAssignableFrom<IEnumerable<object>>(ProviderHelper.GetProperty(last, "content")));
        Assert.Equal("text", ProviderHelper.GetProperty(block, "type")?.ToString());
        Assert.Equal("Answer now.", ProviderHelper.GetProperty(block, "text")?.ToString());
    }

    [Fact]
    public async Task ParseStreamAsync_WithMessageStartServiceTier_EmitsServiceTierEvent()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var sse = "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":10,\"service_tier\":\"priority\"}}}\n\n";
        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(sse, System.Text.Encoding.UTF8, "text/event-stream")
        };

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var tierEvents = events.Where(e => e.Type == "service_tier").ToList();
        Assert.Single(tierEvents);
        Assert.Equal("priority", tierEvents[0].Data);
    }

    [Fact]
    public void BuildChatRequestBody_WithThinkingLevel_SendsAdaptiveThinkingAndEffort()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var rawMessages = new List<object>
        {
            provider.FormatMessage("user", "Hello", null)
        };
        var prepared = provider.PrepareMessageHistory(rawMessages);

        var requestBody = provider.BuildChatRequestBody("claude-fable-5-1", prepared, 1024, "xhigh", new ToolsForRequest());

        var json = JsonSerializer.Serialize(requestBody);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("thinking", out var thinkingProp));
        Assert.Equal("adaptive", thinkingProp.GetProperty("type").GetString());
        Assert.False(thinkingProp.TryGetProperty("display", out _));

        Assert.True(root.TryGetProperty("output_config", out var outputConfigProp));
        Assert.Equal("xhigh", outputConfigProp.GetProperty("effort").GetString());
    }

    [Fact]
    public void BuildChatRequestBody_WithoutThinkingLevel_SendsConfiguredDefaultEffort()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var rawMessages = new List<object>
        {
            provider.FormatMessage("user", "Hello", null)
        };
        var prepared = provider.PrepareMessageHistory(rawMessages);

        var requestBody = provider.BuildChatRequestBody("claude-opus-4-6", prepared, 1024, null, new ToolsForRequest());

        var json = JsonSerializer.Serialize(requestBody);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("thinking", out var thinkingProp));
        Assert.Equal("adaptive", thinkingProp.GetProperty("type").GetString());
        Assert.False(thinkingProp.TryGetProperty("display", out _));

        Assert.True(root.TryGetProperty("output_config", out var outputConfigProp));
        Assert.Equal("high", outputConfigProp.GetProperty("effort").GetString());
    }

    [Fact]
    public void BuildChatRequestBody_WithExplicitDefaultEffortNone_OmitsThinking()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AnthropicSettings:ExplicitDefaultEffort"] = "none"
            })
            .Build();

        var provider = new AnthropicProvider(config);
        var rawMessages = new List<object>
        {
            provider.FormatMessage("user", "Hello", null)
        };
        var prepared = provider.PrepareMessageHistory(rawMessages);

        var requestBody = provider.BuildChatRequestBody("claude-opus-4-6", prepared, 1024, null, new ToolsForRequest());

        var json = JsonSerializer.Serialize(requestBody);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.False(root.TryGetProperty("output_config", out _));
    }

    [Theory]
    [InlineData("low", null, "low")]
    [InlineData(null, null, "high")]
    [InlineData(null, "medium", "medium")]
    [InlineData(null, "none", null)]
    [InlineData("none", null, "none")]
    public void EffectiveThinkingLevel_IsTheConfiguredLevelOrTheExplicitDefault(string? configured, string? explicitDefault, string? expected)
    {
        var settings = new Dictionary<string, string?>();
        if (explicitDefault != null)
        {
            settings["AnthropicSettings:ExplicitDefaultEffort"] = explicitDefault;
        }
        IAiProvider provider = new AnthropicProvider(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

        Assert.Equal(expected, provider.EffectiveThinkingLevel(configured));
    }

    [Fact]
    public void BuildChatRequestBody_WithReasoningSummary_SetsDisplay()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var rawMessages = new List<object>
        {
            provider.FormatMessage("user", "Hello", null)
        };
        var prepared = provider.PrepareMessageHistory(rawMessages);

        // With explicit reasoning summary
        var requestBodyWithDisplay = provider.BuildChatRequestBody("claude-fable-5-1", prepared, 1024, "high", new ToolsForRequest(), reasoningSummary: "summarized");
        var jsonWithDisplay = JsonSerializer.Serialize(requestBodyWithDisplay);
        using var docWithDisplay = JsonDocument.Parse(jsonWithDisplay);
        Assert.True(docWithDisplay.RootElement.TryGetProperty("thinking", out var thinkingProp1));
        Assert.Equal("summarized", thinkingProp1.GetProperty("display").GetString());

        // With "default" reasoning summary
        var requestBodyDefault = provider.BuildChatRequestBody("claude-fable-5-1", prepared, 1024, "high", new ToolsForRequest(), reasoningSummary: "default");
        var jsonDefault = JsonSerializer.Serialize(requestBodyDefault);
        using var docDefault = JsonDocument.Parse(jsonDefault);
        Assert.True(docDefault.RootElement.TryGetProperty("thinking", out var thinkingProp2));
        Assert.False(thinkingProp2.TryGetProperty("display", out _));

        // With null reasoning summary
        var requestBodyNull = provider.BuildChatRequestBody("claude-fable-5-1", prepared, 1024, "high", new ToolsForRequest(), reasoningSummary: null);
        var jsonNull = JsonSerializer.Serialize(requestBodyNull);
        using var docNull = JsonDocument.Parse(jsonNull);
        Assert.True(docNull.RootElement.TryGetProperty("thinking", out var thinkingProp3));
        Assert.False(thinkingProp3.TryGetProperty("display", out _));
    }

    /// <summary>A chat request with every cache breakpoint site present: two cacheable system segments, a tool and a tail.</summary>
    private static string SerializeChatRequest(bool disablePromptCache)
    {
        var provider = new AnthropicProvider(CreateConfig());
        var history = provider.PrepareMessageHistory(new List<object>
        {
            provider.FormatMessage("system", "Frozen. Session. Volatile.", null),
            provider.FormatMessage("user", "Something private", null)
        });
        var tools = new ToolsForRequest
        {
            FunctionDeclarations = new List<object>
            {
                provider.BuildFunctionDeclaration("wiki_search", "Searches the wiki.", new { type = "object" })
            }
        };

        var body = provider.BuildChatRequestBody(
            "claude-fable-5-1", history, 1024, null, tools,
            segmentedPrompt: new SegmentedPrompt("Frozen. ", "Session. ", "Volatile."),
            disablePromptCache: disablePromptCache);

        return JsonSerializer.Serialize(body);
    }

    private static int CountOccurrences(string text, string value)
        => (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;

    [Fact]
    public void BuildChatRequestBody_WithPromptCacheDisabled_SendsNoCacheControlAnywhere()
    {
        string json = SerializeChatRequest(disablePromptCache: true);

        Assert.DoesNotContain("cache_control", json, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Frozen. Session. Volatile.", doc.RootElement.GetProperty("system").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("tools").GetArrayLength());
    }

    [Fact]
    public void BuildChatRequestBody_WithPromptCacheEnabled_KeepsTheFourBreakpoints()
    {
        string json = SerializeChatRequest(disablePromptCache: false);

        // Frozen system block, session system block, last tool, conversation tail.
        Assert.Equal(4, CountOccurrences(json, "\"cache_control\""));
    }

    /// <summary>A benchmark grading seed: the grading instructions, the board block, then the question's body.</summary>
    private static (SegmentedPrompt Prompt, List<object> SeedHistory) GradingSeed()
    {
        string? boardBlock = Overseer.Services.Benchmarking.BenchmarkAssessmentPrompt.BuildGradingBoardBlock(
            "Tommi2", "Dlvl:3  HP:14(14)\na - a blessed +1 quarterstaff (weapon in hands)\nc - 3 fortune cookies");
        return Overseer.Services.Benchmarking.BenchmarkService.BuildGradingPrompt(
            Overseer.Services.Benchmarking.BenchmarkService.GradingSystemPrompt,
            "Grading preamble.",
            Overseer.Services.Benchmarking.BenchmarkAssessmentPrompt.QuestionBlockMarker + "\nQuestion #2\nRubric and answer.",
            boardBlock);
    }

    [Fact]
    public void BuildChatRequestBody_GradingRequestWithCacheControl_PutsTheBoardInTheSecondCachedSystemBlock()
    {
        var provider = new AnthropicProvider(CreateConfig());
        var (prompt, seed) = GradingSeed();

        var body = provider.BuildChatRequestBody(
            "claude-opus-5", provider.PrepareMessageHistory(seed), 1024, null, new ToolsForRequest(),
            segmentedPrompt: prompt, cacheConversationTail: false);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(body));
        var system = doc.RootElement.GetProperty("system");
        Assert.Equal(2, system.GetArrayLength());
        Assert.Equal(prompt.FullPrompt, system[0].GetProperty("text").GetString());
        Assert.Equal("ephemeral", system[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.StartsWith(
            Overseer.Services.Benchmarking.BenchmarkAssessmentPrompt.GradingBoardHeading,
            system[1].GetProperty("text").GetString());
        Assert.Equal("ephemeral", system[1].GetProperty("cache_control").GetProperty("type").GetString());

        // Only the two system blocks are breakpoints; the single-shot user turn carries none.
        Assert.Equal(2, CountOccurrences(doc.RootElement.GetRawText(), "\"cache_control\""));

        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.DoesNotContain("GAME CONTEXT BOARD", messages.GetRawText());
        Assert.Contains(Overseer.Services.Benchmarking.BenchmarkAssessmentPrompt.QuestionBlockMarker, messages.GetRawText());
    }

    [Fact]
    public void BuildChatRequestBody_GradingRequestWithoutCacheControl_JoinsInstructionsThenBoardIntoSystem()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            { "PromptCacheSettings:EnableAnthropicCacheControl", "false" }
        }).Build();
        var provider = new AnthropicProvider(config);
        var (prompt, seed) = GradingSeed();

        var body = provider.BuildChatRequestBody(
            "claude-opus-5", provider.PrepareMessageHistory(seed), 1024, null, new ToolsForRequest(),
            segmentedPrompt: prompt, cacheConversationTail: false);

        string system = Assert.IsType<string>(body["system"]);
        int board = system.IndexOf(Overseer.Services.Benchmarking.BenchmarkAssessmentPrompt.GradingBoardHeading, StringComparison.Ordinal);
        Assert.StartsWith(prompt.FullPrompt, system);
        Assert.True(board > prompt.FullPrompt.Length - 1, "The board must follow the grading instructions.");
        Assert.DoesNotContain("GAME CONTEXT BOARD", JsonSerializer.Serialize(body["messages"]));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void BuildChatRequestBody_SendsToolChoiceNone_OnlyForDeclaredToolsWithCallsDisabled(bool hasTools, bool callsDisabled, bool expected)
    {
        var provider = new AnthropicProvider(CreateConfig());
        var tools = new ToolsForRequest();
        if (hasTools)
        {
            tools.FunctionDeclarations.Add(provider.BuildFunctionDeclaration("wiki_search", "Searches the wiki.", new { type = "object" }));
        }

        var body = provider.BuildChatRequestBody(
            "claude-opus-5-6", new List<object> { provider.FormatMessage("user", "Hello", null) }, 1024, null,
            callsDisabled ? tools.WithCallsDisabled() : tools);

        Assert.Equal(hasTools, body.ContainsKey("tools"));
        Assert.Equal(expected, body.ContainsKey("tool_choice"));
        if (expected) Assert.Equal("{\"type\":\"none\"}", JsonSerializer.Serialize(body["tool_choice"]));
    }

    [Fact]
    public void WithCallsDisabled_KeepsTheDeclarationsAndRefusesEveryCall()
    {
        var tools = new ToolsForRequest
        {
            ProviderTools = new List<object> { new { type = "web_search" } },
            FunctionDeclarations = new List<object> { new { name = "wiki_search" } },
            DeclaredToolNames = new HashSet<string> { "wiki_search" }
        };

        var disabled = tools.WithCallsDisabled();

        Assert.Same(tools.ProviderTools, disabled.ProviderTools);
        Assert.Same(tools.FunctionDeclarations, disabled.FunctionDeclarations);
        Assert.True(disabled.CallsDisabled);
        Assert.False(tools.CallsDisabled);
        Assert.False(Overseer.Services.Agents.AgentLoopRunner.IsDeclared(disabled, "wiki_search"));
        Assert.True(Overseer.Services.Agents.AgentLoopRunner.IsDeclared(tools, "wiki_search"));
    }

    /// <summary>Parses a stream of one block per entry: its start block, then its deltas.</summary>
    private static async Task<List<ChatEvent>> ParseBlocksAsync(params string[][] blocks)
    {
        var sse = new System.Text.StringBuilder();
        for (int i = 0; i < blocks.Length; i++)
        {
            sse.Append($"data: {{\"type\":\"content_block_start\",\"index\":{i},\"content_block\":{blocks[i][0]}}}\n\n");
            foreach (var delta in blocks[i].Skip(1))
            {
                sse.Append($"data: {{\"type\":\"content_block_delta\",\"index\":{i},\"delta\":{delta}}}\n\n");
            }
            sse.Append($"data: {{\"type\":\"content_block_stop\",\"index\":{i}}}\n\n");
        }

        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(sse.ToString(), System.Text.Encoding.UTF8, "text/event-stream")
        };
        var events = new List<ChatEvent>();
        await foreach (var evt in new AnthropicProvider(CreateConfig()).ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }
        return events;
    }

    private static List<string> HistoryItems(List<ChatEvent> events) =>
        events.Where(e => e.Type == "provider_history_item").Select(e => e.Data).ToList();

    private static bool IsDiscarded(List<ChatEvent> events) => events.Any(e => e.Type == "provider_history_discard");

    [Fact]
    public async Task ParseStreamAsync_ReplaysThinkingBlocks_WithEmptyTextAndRedactedOnes()
    {
        const string redacted = """{"type":"redacted_thinking","data":"enc_data"}""";

        var events = await ParseBlocksAsync(
            new[] { """{"type":"thinking","thinking":"","signature":""}""", """{"type":"thinking_delta","thinking":""}""", """{"type":"signature_delta","signature":"sig_1"}""" },
            new[] { redacted, """{"type":"thinking_delta","thinking":""}""" });

        Assert.Equal(new[] { """{"type":"thinking","thinking":"","signature":"sig_1"}""", redacted }, HistoryItems(events));
        Assert.False(IsDiscarded(events));
    }

    [Fact]
    public async Task ParseStreamAsync_ReplaysText_WithItsCitationsOnlyWhenThereAreAny()
    {
        const string citation1 = """{"type":"web_search_result_location","url":"https://example.test/1","encrypted_index":"idx_1"}""";
        const string citation2 = """{"type":"web_search_result_location","url":"https://example.test/2","encrypted_index":"idx_2"}""";

        var events = await ParseBlocksAsync(
            new[] { """{"type":"text","text":""}""", """{"type":"text_delta","text":"Plain "}""", """{"type":"text_delta","text":"text."}""" },
            new[]
            {
                """{"type":"text","text":""}""",
                """{"type":"text_delta","text":"Cited."}""",
                $"{{\"type\":\"citations_delta\",\"citation\":{citation1}}}",
                $"{{\"type\":\"citations_delta\",\"citation\":{citation2}}}"
            });

        Assert.Equal(
            new[] { """{"type":"text","text":"Plain text."}""", $"{{\"type\":\"text\",\"text\":\"Cited.\",\"citations\":[{citation1},{citation2}]}}" },
            HistoryItems(events));
        Assert.Equal("Plain text.Cited.", string.Concat(events.Where(e => e.Type == "chunk").Select(e => e.Data)));
        Assert.False(IsDiscarded(events));
    }

    [Fact]
    public async Task ParseStreamAsync_ReplaysToolBlocks_WithTheStreamedInputAndTheirOtherFields()
    {
        const string serverResult = """{"type":"web_search_tool_result","tool_use_id":"srvtoolu_1","content":[{"type":"web_search_result","encrypted_content":"enc"}]}""";
        const string wholeServerCall = """{"type":"server_tool_use","id":"srvtoolu_2","name":"web_search","input":{"query":"whole"},"caller":{"type":"code_execution_20260120","tool_id":"srvtoolu_0"}}""";
        const string wholeServerResult = """{"type":"web_search_tool_result","tool_use_id":"srvtoolu_2","content":[]}""";

        var events = await ParseBlocksAsync(
            new[] { """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search"}""", """{"type":"input_json_delta","partial_json":"{\"query\":\"gnoll\"}"}""" },
            new[] { serverResult },
            new[] { wholeServerCall },
            new[] { wholeServerResult },
            new[] { """{"type":"tool_use","id":"toolu_1","name":"wiki_search","input":{},"caller":{"type":"direct"}}""", """{"type":"input_json_delta","partial_json":"{\"q\":"}""", """{"type":"input_json_delta","partial_json":"1}"}""" },
            new[] { """{"type":"tool_use","id":"toolu_2","name":"wiki_overview","input":{}}""" });

        Assert.Equal(
            new[]
            {
                """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"gnoll"}}""",
                serverResult,
                wholeServerCall,
                wholeServerResult,
                """{"type":"tool_use","id":"toolu_1","name":"wiki_search","input":{"q":1},"caller":{"type":"direct"}}""",
                """{"type":"tool_use","id":"toolu_2","name":"wiki_overview","input":{}}"""
            },
            HistoryItems(events));
        Assert.False(IsDiscarded(events));

        // Server tools run at Anthropic: only the client calls reach the loop.
        var calls = events.Where(e => e.Type == "tool_call_complete").Select(e => JsonSerializer.Deserialize<JsonElement>(e.Data).GetProperty("id").GetString());
        Assert.Equal(new[] { "toolu_1", "toolu_2" }, calls);
    }

    public static TheoryData<string, string[]> UnreplayableBlocks() => new()
    {
        { "server call without a result", new[] { """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{}}""", """{"type":"input_json_delta","partial_json":"{}"}""" } },
        { "delta on a block that arrives whole", new[] { """{"type":"mcp_tool_use","id":"mcptoolu_1","name":"x","input":{}}""", """{"type":"input_json_delta","partial_json":"{}"}""" } },
        { "unknown delta", new[] { """{"type":"text","text":""}""", """{"type":"future_delta","value":"x"}""" } },
        { "invalid input", new[] { """{"type":"tool_use","id":"toolu_bad","name":"wiki_search","input":{}}""", """{"type":"input_json_delta","partial_json":"{\"q\":"}""" } },
        { "fallback block", new[] { """{"type":"fallback","model":"claude-opus-5-6"}""" } },
        { "unsigned thinking", new[] { """{"type":"thinking","thinking":"Hmm."}""" } }
    };

    [Theory]
    [MemberData(nameof(UnreplayableBlocks))]
    public async Task ParseStreamAsync_DiscardsTheHistoryItems_WhenABlockCannotBeReplayed(string reason, string[] block)
    {
        var events = await ParseBlocksAsync(
            block,
            new[] { """{"type":"tool_use","id":"toolu_1","name":"wiki_search","input":{}}""", """{"type":"input_json_delta","partial_json":"{}"}""" });

        Assert.True(IsDiscarded(events), reason);
        var call = Assert.Single(events, e => e.Type == "tool_call_complete");
        Assert.Contains("toolu_1", call.Data);
    }
}
