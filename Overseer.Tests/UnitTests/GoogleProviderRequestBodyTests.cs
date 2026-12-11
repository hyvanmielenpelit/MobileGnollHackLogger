using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Overseer.Services.Benchmarking;
using Overseer.Services.Providers;
using Overseer.Services.Tools;
using Xunit;

namespace Overseer.Tests.UnitTests;

/// <summary>
/// Regression tests for the Gemini request body.
/// <para>
/// The benchmark difficulty assessor failed against every Gemini model with
/// <c>400 INVALID_ARGUMENT: Unknown name "content" at 'contents[0]': Cannot find field</c>,
/// because a provider-neutral seed history — <c>{ role = "user", content = "..." }</c> —
/// reached <see cref="GoogleProvider.BuildChatRequestBody"/> without passing through
/// <see cref="GoogleProvider.PrepareMessageHistory"/> first. A Gemini
/// <c>Content</c> carries <c>parts</c>, not <c>content</c>, and names the assistant role
/// <c>model</c>. These tests pin the wire shape that Google actually accepts.
/// </para>
/// </summary>
public class GoogleProviderRequestBodyTests
{
    private static GoogleProvider CreateProvider()
    {
        var config = new ConfigurationBuilder().Build();
        return new GoogleProvider(config);
    }

    private static string SerializeBody(GoogleProvider provider, List<object> messageHistory)
    {
        var body = provider.BuildChatRequestBody(
            modelId: "gemini-3.7-flash",
            messageHistory: messageHistory,
            maxOutputTokens: 4096,
            thinkingLevel: null,
            requestTools: new ToolsForRequest());

        return JsonSerializer.Serialize(body);
    }

    [Fact]
    public void PrepareMessageHistory_ThenBuildBody_EmitsPartsAndNeverContent()
    {
        var provider = CreateProvider();

        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "user", content = "hi" }
        });

        string json = SerializeBody(provider, prepared);

        Assert.Contains("\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"hi\"}]}]", json);

        // The exact field Google rejected. It must not appear anywhere in the body.
        Assert.DoesNotContain("\"content\"", json);
    }

    [Fact]
    public void PrepareMessageHistory_MapsAssistantRoleToModel()
    {
        var provider = CreateProvider();

        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "user", content = "question" },
            new { role = "assistant", content = "answer" }
        });

        string json = SerializeBody(provider, prepared);

        Assert.Contains("\"role\":\"model\",\"parts\":[{\"text\":\"answer\"}]", json);
        Assert.DoesNotContain("\"assistant\"", json);
    }

    [Fact]
    public void PrepareMessageHistory_MovesSystemMessageToSystemInstruction()
    {
        var provider = CreateProvider();

        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "system", content = "You are an objective game mechanics expert." },
            new { role = "user", content = "rate this" }
        });

        string json = SerializeBody(provider, prepared);

        Assert.Contains("\"systemInstruction\":{\"parts\":[{\"text\":\"You are an objective game mechanics expert.\"}]}", json);

        // The system prompt belongs in systemInstruction, not in the turn list.
        Assert.Contains("\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"rate this\"}]}]", json);
        Assert.DoesNotContain("\"role\":\"system\"", json);
    }

    [Fact]
    public void PrepareMessageHistory_IsIdempotent()
    {
        // AgentLoopRunner normalizes every seed history, and ChatService and
        // DelegateToSubAgentTool already normalize theirs before handing it over. A second
        // pass therefore has to be a no-op or those two callers would be corrupted.
        var provider = CreateProvider();

        var once = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "system", content = "sys" },
            new { role = "user", content = "hi" },
            new { role = "assistant", content = "there" }
        });

        var twice = provider.PrepareMessageHistory(once);

        Assert.Equal(SerializeBody(provider, once), SerializeBody(provider, twice));
    }

    // ---------------------------------------------------------------------------------------
    // Prefix stability. Gemini's implicit cache keys on a request prefix, so everything that is
    // identical from turn to turn has to be serialized before the turn list. Run 22 read a
    // 21.1 % cache-read share against 90 % on Anthropic and OpenAI, with `contents` leading the
    // body and nothing stable in front of it.
    // ---------------------------------------------------------------------------------------

    private static ToolsForRequest TwoTools() => new()
    {
        FunctionDeclarations = new List<object>
        {
            new { name = "get_wiki_article", description = "Fetch an article.", parameters = new { type = "object" } },
            new { name = "search_wiki", description = "Search the wiki.", parameters = new { type = "object" } }
        }
    };

    private static string SerializeTurn(GoogleProvider provider, SegmentedPrompt? segmented, string lastUserTurn)
    {
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "system", content = segmented?.FullPrompt ?? "system text" },
            new { role = "user", content = "first question" },
            new { role = "assistant", content = "first answer" },
            new { role = "user", content = lastUserTurn }
        });

        var body = provider.BuildChatRequestBody(
            modelId: "gemini-3.7-flash",
            messageHistory: prepared,
            maxOutputTokens: 4096,
            thinkingLevel: "high",
            requestTools: TwoTools(),
            segmentedPrompt: segmented,
            promptCacheKey: "session-abc");

        return JsonSerializer.Serialize(body);
    }

    private static string CommonPrefix(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        return a.Substring(0, i);
    }

    [Fact]
    public void BuildChatRequestBody_TwoTurnsSharingAPrompt_ShareEverythingBeforeContents()
    {
        var provider = CreateProvider();
        var segmented = new SegmentedPrompt("FROZEN RULES. ", "SESSION CONTEXT. ", "VOLATILE SUFFIX.");

        string prefix = CommonPrefix(
            SerializeTurn(provider, segmented, "what is a gnoll"),
            SerializeTurn(provider, segmented, "what is a lich"));

        // The whole of systemInstruction and the whole of the tool declarations, not a fragment
        // of either: a prefix that stops mid-object caches nothing.
        Assert.Contains("\"systemInstruction\"", prefix);
        Assert.Contains("VOLATILE SUFFIX.", prefix);
        Assert.Contains("\"tools\"", prefix);
        Assert.Contains("get_wiki_article", prefix);
        Assert.Contains("search_wiki", prefix);
        Assert.Contains("\"toolConfig\"", prefix);

        // And it runs all the way to the turn list, which is where the two bodies first differ.
        Assert.EndsWith("\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"first question\"}]},{\"role\":\"model\",\"parts\":[{\"text\":\"first answer\"}]},{\"role\":\"user\",\"parts\":[{\"text\":\"what is a ", prefix);
    }

    [Fact]
    public void BuildChatRequestBody_SegmentedPrompt_EmitsTheSegmentsInStabilityOrder()
    {
        var provider = CreateProvider();
        var segmented = new SegmentedPrompt("FROZEN RULES. ", "SESSION CONTEXT. ", "VOLATILE SUFFIX.");

        string json = SerializeTurn(provider, segmented, "q");

        Assert.Contains(
            "\"systemInstruction\":{\"parts\":[{\"text\":\"FROZEN RULES. \"},{\"text\":\"SESSION CONTEXT. \"},{\"text\":\"VOLATILE SUFFIX.\"}]}",
            json);

        // Same characters as the unsegmented prompt, split at the two stability boundaries.
        Assert.DoesNotContain(segmented.FullPrompt, json);
    }

    [Fact]
    public void BuildChatRequestBody_WithoutASegmentedPrompt_PassesSystemPartsThrough()
    {
        // The benchmark and sub-agent paths supply no segmented prompt, and must keep today's
        // single-part systemInstruction.
        var provider = CreateProvider();

        string json = SerializeTurn(provider, segmented: null, lastUserTurn: "q");

        Assert.Contains("\"systemInstruction\":{\"parts\":[{\"text\":\"system text\"}]}", json);
    }

    [Fact]
    public void BuildChatRequestBody_HoistedSystemMessages_SitBeforeTheVolatileSuffix()
    {
        // A second system message is context hoisted by the caller, not the prompt the segments
        // already carry. It has to survive, and it has to stay ahead of the volatile tail.
        var provider = CreateProvider();
        var segmented = new SegmentedPrompt("FROZEN. ", "SESSION. ", "VOLATILE.");

        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "system", content = segmented.FullPrompt },
            new { role = "system", content = "HOISTED SNAPSHOT." },
            new { role = "user", content = "q" }
        });

        var body = provider.BuildChatRequestBody(
            modelId: "gemini-3.7-flash",
            messageHistory: prepared,
            maxOutputTokens: 4096,
            thinkingLevel: null,
            requestTools: new ToolsForRequest(),
            segmentedPrompt: segmented);

        string json = JsonSerializer.Serialize(body);

        Assert.Contains(
            "\"systemInstruction\":{\"parts\":[{\"text\":\"FROZEN. \"},{\"text\":\"SESSION. \"},{\"text\":\"HOISTED SNAPSHOT.\"},{\"text\":\"VOLATILE.\"}]}",
            json);

        // The segments replace the first system message; they must not be emitted twice.
        Assert.DoesNotContain(segmented.FullPrompt, json);
    }

    // ---------------------------------------------------------------------------------------
    // Benchmark grading requests: the grading instructions, then the board, then the question.
    // ---------------------------------------------------------------------------------------

    private const string GradingBoard = "Dlvl:3  HP:14(14)\na - a blessed +1 quarterstaff (weapon in hands)\nc - 3 fortune cookies";

    private static (SegmentedPrompt Prompt, List<object> SeedHistory) GradingSeed(int questionNumber) =>
        BenchmarkService.BuildGradingPrompt(
            BenchmarkService.GradingSystemPrompt,
            "Grading preamble.",
            BenchmarkAssessmentPrompt.QuestionBlockMarker + $"\nQuestion #{questionNumber}\nRubric and answer.",
            BenchmarkAssessmentPrompt.BuildGradingBoardBlock("Tommi2", GradingBoard));

    private static string SerializeGrading(GoogleProvider provider, int questionNumber, bool repairTurn = false)
    {
        var (prompt, seed) = GradingSeed(questionNumber);
        if (repairTurn)
        {
            seed.Add(new { role = "assistant", content = "{\"accuracyLevel\":5}" });
            seed.Add(new { role = "user", content = BenchmarkService.WithdrawnRepairMessage });
        }

        return JsonSerializer.Serialize(provider.BuildChatRequestBody(
            modelId: "gemini-3.7-flash",
            messageHistory: provider.PrepareMessageHistory(seed),
            maxOutputTokens: 4096,
            thinkingLevel: null,
            requestTools: new ToolsForRequest(),
            segmentedPrompt: prompt));
    }

    [Fact]
    public void BuildChatRequestBody_GradingRequest_OrdersInstructionsThenBoardInSystemInstruction()
    {
        using var doc = JsonDocument.Parse(SerializeGrading(CreateProvider(), 2));

        var parts = doc.RootElement.GetProperty("systemInstruction").GetProperty("parts");
        Assert.Equal(2, parts.GetArrayLength());
        Assert.StartsWith(BenchmarkService.GradingSystemPrompt, parts[0].GetProperty("text").GetString());
        Assert.Equal(GradingSeed(2).Prompt.FrozenPrefix, parts[0].GetProperty("text").GetString());
        Assert.StartsWith(BenchmarkAssessmentPrompt.GradingBoardHeading, parts[1].GetProperty("text").GetString());
        Assert.DoesNotContain("GAME CONTEXT BOARD", doc.RootElement.GetProperty("contents").GetRawText());
    }

    [Fact]
    public void BuildChatRequestBody_TwoGradingRequests_ShareInstructionsAndBoardAsAPrefix()
    {
        var provider = CreateProvider();

        string prefix = CommonPrefix(SerializeGrading(provider, 2), SerializeGrading(provider, 3));

        Assert.Contains("\"systemInstruction\"", prefix);
        Assert.Contains("--- END GAME CONTEXT BOARD ---", prefix);
        Assert.Contains("\"contents\"", prefix);
    }

    [Fact]
    public void BuildChatRequestBody_GradingRepairTurn_KeepsTheBoardInSystemInstructionOnly()
    {
        using var doc = JsonDocument.Parse(SerializeGrading(CreateProvider(), 2, repairTurn: true));

        Assert.Equal(2, doc.RootElement.GetProperty("systemInstruction").GetProperty("parts").GetArrayLength());
        var contents = doc.RootElement.GetProperty("contents");
        Assert.Equal(3, contents.GetArrayLength());
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.DoesNotContain("GAME CONTEXT BOARD", contents.GetRawText());
    }

    [Fact]
    public void AppendUserTextToHistory_JoinsTheTrailingFunctionResponseContent()
    {
        var provider = CreateProvider();
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "user", content = "Investigate something" }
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

        provider.AppendUserTextToHistory(prepared, "Answer now.");

        using var doc = JsonDocument.Parse(SerializeBody(provider, prepared));
        var contents = doc.RootElement.GetProperty("contents");
        Assert.Equal(3, contents.GetArrayLength());
        Assert.Equal("user", contents[2].GetProperty("role").GetString());
        var parts = contents[2].GetProperty("parts");
        Assert.Equal(2, parts.GetArrayLength());
        Assert.True(parts[0].TryGetProperty("functionResponse", out _));
        Assert.Equal("Answer now.", parts[1].GetProperty("text").GetString());
    }

    [Fact]
    public void AppendUserTextToHistory_AddsAUserContentWhenTheLastContentIsNotFunctionResponses()
    {
        var provider = CreateProvider();
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "user", content = "Question" },
            new { role = "assistant", content = "Partial answer" }
        });

        provider.AppendUserTextToHistory(prepared, "Answer now.");

        using var doc = JsonDocument.Parse(SerializeBody(provider, prepared));
        var contents = doc.RootElement.GetProperty("contents");
        Assert.Equal(3, contents.GetArrayLength());
        Assert.Equal("model", contents[1].GetProperty("role").GetString());
        Assert.Equal("user", contents[2].GetProperty("role").GetString());
        var parts = contents[2].GetProperty("parts");
        Assert.Equal(1, parts.GetArrayLength());
        Assert.Equal("Answer now.", parts[0].GetProperty("text").GetString());
    }

    // ---------------------------------------------------------------------------------------
    // Confidential sessions: disablePromptCache turns off Gemini cache writes for the request.
    // ---------------------------------------------------------------------------------------

    private static JsonDocument SerializeCacheControlBody(GoogleProvider provider, bool disablePromptCache)
    {
        var prepared = provider.PrepareMessageHistory(new List<object>
        {
            new { role = "system", content = "sys" },
            new { role = "user", content = "hi" }
        });

        var body = provider.BuildChatRequestBody(
            modelId: "gemini-4-neon",
            messageHistory: prepared,
            maxOutputTokens: 4096,
            thinkingLevel: null,
            requestTools: new ToolsForRequest(),
            serviceTier: "priority",
            disablePromptCache: disablePromptCache);

        return JsonDocument.Parse(JsonSerializer.Serialize(body));
    }

    [Fact]
    public void BuildChatRequestBody_DisablePromptCache_SendsCacheControlOffBeforeContents()
    {
        using var doc = SerializeCacheControlBody(CreateProvider(), disablePromptCache: true);
        var root = doc.RootElement;

        Assert.Equal("OFF", root.GetProperty("cacheControl").GetProperty("mode").GetString());

        var keys = new List<string>();
        foreach (var property in root.EnumerateObject()) keys.Add(property.Name);
        Assert.Equal("contents", keys[^1]);
        Assert.Equal("cacheControl", keys[^2]);
        Assert.True(keys.IndexOf("service_tier") < keys.IndexOf("cacheControl"));
    }

    [Fact]
    public void BuildChatRequestBody_PromptCacheEnabled_SendsNoCacheControl()
    {
        using var doc = SerializeCacheControlBody(CreateProvider(), disablePromptCache: false);

        Assert.False(doc.RootElement.TryGetProperty("cacheControl", out _));
    }
}
