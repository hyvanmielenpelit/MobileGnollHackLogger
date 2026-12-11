using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Overseer.Services;
using Overseer.Services.Providers;
using Xunit;

namespace Overseer.Tests.UnitTests;

public class GoogleProviderParseStreamTests
{
    private static GoogleProvider CreateProvider()
    {
        var config = new ConfigurationBuilder().Build();
        return new GoogleProvider(config);
    }

    private static HttpResponseMessage CreateSseResponse(string sseContent)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sseContent, Encoding.UTF8, "text/event-stream")
        };
    }

    [Fact]
    public async Task ParseStreamAsync_WithStopFinishReason_EmitsFinishReasonDebugEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Hello world\"}]}}]}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Main Chat - Google] candidate finishReason=STOP");

        var chunkEvents = events.Where(e => e.Type == "chunk").Select(e => e.Data ?? "").ToList();
        Assert.Contains(chunkEvents, c => c == "Hello world");
    }

    [Fact]
    public async Task ParseStreamAsync_WithMaxTokensFinishReason_EmitsBothDebugEvents()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"MAX_TOKENS\", \"content\": {\"parts\": [{\"text\": \"Cut off\"}]}}]}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Google] Response incomplete: finishReason=MAX_TOKENS");
        Assert.Contains(debugEvents, d => d == "[Main Chat - Google] candidate finishReason=MAX_TOKENS");
    }

    [Fact]
    public async Task ParseStreamAsync_WithMaxTokensAndDebugDisabled_EmitsOnlyUnconditionalEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"MAX_TOKENS\", \"content\": {\"parts\": [{\"text\": \"Cut off\"}]}}]}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Google] Response incomplete: finishReason=MAX_TOKENS");
        Assert.DoesNotContain(debugEvents, d => d == "[Main Chat - Google] candidate finishReason=MAX_TOKENS");
    }

    [Fact]
    public async Task ParseStreamAsync_WithUsageMetadata_EmitsUsageDebugEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 120, \"candidatesTokenCount\": 45, \"totalTokenCount\": 165, \"thoughtsTokenCount\": 30, \"cachedContentTokenCount\": 10}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Main Chat - Google] usage: prompt_tokens=120, output_tokens=45, total_tokens=165, thought_tokens=30, cached_tokens=10");
    }

    [Fact]
    public async Task ParseStreamAsync_WithUnknownUsageField_EmitsUnrecognizedFieldsDebugEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 120, \"candidatesTokenCount\": 45, \"totalTokenCount\": 165, \"cacheWriteTokenCount\": 80, \"newDetails\": [{\"modality\": \"TEXT\", \"tokenCount\": 80}]}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Main Chat - Google] unrecognized usage fields: cacheWriteTokenCount=80, newDetails=[{\"modality\": \"TEXT\", \"tokenCount\": 80}]");
    }

    [Fact]
    public async Task ParseStreamAsync_WithOnlyKnownUsageFields_EmitsNoUnrecognizedFieldsDebugEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {"
            + "\"promptTokenCount\": 120, \"candidatesTokenCount\": 45, \"totalTokenCount\": 195, \"cachedContentTokenCount\": 10, "
            + "\"thoughtsTokenCount\": 30, \"toolUsePromptTokenCount\": 5, "
            + "\"promptTokensDetails\": [{\"modality\": \"TEXT\", \"tokenCount\": 120}], "
            + "\"cacheTokensDetails\": [{\"modality\": \"TEXT\", \"tokenCount\": 10}], "
            + "\"candidatesTokensDetails\": [{\"modality\": \"TEXT\", \"tokenCount\": 45}], "
            + "\"toolUsePromptTokensDetails\": [{\"modality\": \"TEXT\", \"tokenCount\": 5}], "
            + "\"serviceTier\": \"standard\", \"trafficType\": \"ON_DEMAND\"}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d.StartsWith("[Main Chat - Google] usage: ", StringComparison.Ordinal));
        Assert.DoesNotContain(debugEvents, d => d.Contains("unrecognized usage fields", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseStreamAsync_WithUnknownUsageFieldAndDebugDisabled_EmitsNoUnrecognizedFieldsDebugEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 120, \"candidatesTokenCount\": 45, \"cacheWriteTokenCount\": 80}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        Assert.DoesNotContain(events, e => e.Type == "debug" && (e.Data ?? "").Contains("unrecognized usage fields", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseStreamAsync_WithChunksAndThoughts_EmitsContentAndProviderHistory()
    {
        var provider = CreateProvider();
        var sse = new StringBuilder()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"thought\": true, \"thoughtSignature\": \"sig_abc123\", \"text\": \"Analyzing request...\"}]}}]}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Final answer\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 50, \"candidatesTokenCount\": 20, \"totalTokenCount\": 70}}")
            .AppendLine()
            .ToString();

        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var thinkingEvents = events.Where(e => e.Type == "thinking_chunk").Select(e => e.Data ?? "").ToList();
        Assert.Contains(thinkingEvents, t => t == "Analyzing request...");

        var chunkEvents = events.Where(e => e.Type == "chunk").Select(e => e.Data ?? "").ToList();
        Assert.Contains(chunkEvents, c => c == "Final answer");

        var providerItems = events.Where(e => e.Type == "provider_history_item").ToList();
        Assert.NotEmpty(providerItems);

        var debugEvents = events.Where(e => e.Type == "debug").Select(e => e.Data ?? "").ToList();
        Assert.Contains(debugEvents, d => d == "[Main Chat - Google] usage: prompt_tokens=50, output_tokens=20, total_tokens=70");
    }

    [Fact]
    public async Task ParseStreamAsync_WithServiceTierInUsageMetadata_EmitsServiceTierEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"usageMetadata\": {\"promptTokenCount\": 8, \"candidatesTokenCount\": 1, \"serviceTier\": \"priority\"}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var tierEvents = events.Where(e => e.Type == "service_tier").ToList();
        Assert.Single(tierEvents);
        Assert.Equal("priority", tierEvents[0].Data);

        var tierIndex = events.FindIndex(e => e.Type == "service_tier");
        var usageIndex = events.FindIndex(e => e.Type == "usage");
        Assert.True(tierIndex >= 0, "service_tier event not found");
        Assert.True(usageIndex >= 0, "usage event not found");
        Assert.True(tierIndex < usageIndex, "service_tier event was not emitted before usage event");
    }

    [Fact]
    public async Task ParseStreamAsync_WithServiceTierInEveryChunk_EmitsEventPerChunk()
    {
        var provider = CreateProvider();
        var sse = new StringBuilder()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"text\": \"Chunk 1\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 8, \"candidatesTokenCount\": 1, \"serviceTier\": \"priority\"}}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Chunk 2\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 8, \"candidatesTokenCount\": 2, \"serviceTier\": \"priority\"}}")
            .AppendLine()
            .ToString();

        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var tierEvents = events.Where(e => e.Type == "service_tier").ToList();
        Assert.Equal(2, tierEvents.Count);
        Assert.All(tierEvents, t => Assert.Equal("priority", t.Data));
    }

    /// <summary>
    /// Gemini attaches cumulative usageMetadata to every chunk. One model call yields exactly one
    /// usage event, carrying the last chunk's figures.
    /// </summary>
    [Fact]
    public async Task ParseStreamAsync_WithUsageMetadataOnEveryChunk_EmitsOneUsageEventWithTheLastFigures()
    {
        var provider = CreateProvider();
        var sse = new StringBuilder()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"text\": \"One \"}]}}], \"usageMetadata\": {\"promptTokenCount\": 3500, \"candidatesTokenCount\": 40, \"thoughtsTokenCount\": 0, \"cachedContentTokenCount\": 1000}}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"text\": \"two \"}]}}], \"usageMetadata\": {\"promptTokenCount\": 3500, \"candidatesTokenCount\": 120, \"thoughtsTokenCount\": 300, \"cachedContentTokenCount\": 1000}}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"three\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 3500, \"candidatesTokenCount\": 210, \"thoughtsTokenCount\": 900, \"cachedContentTokenCount\": 1000}}")
            .AppendLine()
            .ToString();
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        var usage = Assert.Single(events, e => e.Type == "usage");
        Assert.NotNull(usage.UsageReport);
        Assert.Equal(3500, usage.UsageReport!.TotalPromptTokens);
        Assert.Equal(1000, usage.UsageReport.CacheReadTokens);
        Assert.Equal(2500, usage.UsageReport.UncachedInputTokens);
        Assert.Equal(1110, usage.UsageReport.OutputTokens);
        Assert.Equal(900, usage.UsageReport.ReasoningTokens);
    }

    [Fact]
    public async Task ParseStreamAsync_WithUsageMetadataOnLastChunkOnly_EmitsOneUsageEvent()
    {
        var provider = CreateProvider();
        var sse = new StringBuilder()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"text\": \"One \"}]}}]}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"content\": {\"parts\": [{\"text\": \"two \"}]}}]}")
            .AppendLine()
            .AppendLine("data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"three\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 3500, \"candidatesTokenCount\": 210, \"thoughtsTokenCount\": 900, \"cachedContentTokenCount\": 1000}}")
            .AppendLine()
            .ToString();
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        var usage = Assert.Single(events, e => e.Type == "usage");
        Assert.NotNull(usage.UsageReport);
        Assert.Equal(3500, usage.UsageReport!.TotalPromptTokens);
        Assert.Equal(1000, usage.UsageReport.CacheReadTokens);
        Assert.Equal(1110, usage.UsageReport.OutputTokens);
        Assert.Equal(900, usage.UsageReport.ReasoningTokens);
    }

    /// <summary>
    /// candidatesTokenCount excludes thoughtsTokenCount, and Google bills both at the output rate,
    /// so OutputTokens is their sum and ReasoningTokens the thoughts alone.
    /// </summary>
    [Fact]
    public async Task ParseStreamAsync_WithThoughtsTokenCount_AddsThoughtsToOutputTokens()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 1000, \"candidatesTokenCount\": 50, \"thoughtsTokenCount\": 400, \"cachedContentTokenCount\": 600}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        var usage = Assert.Single(events, e => e.Type == "usage");
        Assert.NotNull(usage.UsageReport);
        Assert.Equal(450, usage.UsageReport!.OutputTokens);
        Assert.Equal(400, usage.UsageReport.ReasoningTokens);
        Assert.Equal(600, usage.UsageReport.CacheReadTokens);
    }

    [Fact]
    public async Task ParseStreamAsync_WithoutThoughtsTokenCount_ReportsCandidatesAsOutputTokens()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 1000, \"candidatesTokenCount\": 50}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: false, CancellationToken.None))
        {
            events.Add(evt);
        }

        var usage = Assert.Single(events, e => e.Type == "usage");
        Assert.NotNull(usage.UsageReport);
        Assert.Equal(50, usage.UsageReport!.OutputTokens);
        Assert.Equal(0, usage.UsageReport.ReasoningTokens);
    }

    [Fact]
    public async Task ParseStreamAsync_WithoutServiceTier_EmitsNoServiceTierEvent()
    {
        var provider = CreateProvider();
        var sse = "data: {\"candidates\": [{\"finishReason\": \"STOP\", \"content\": {\"parts\": [{\"text\": \"Done\"}]}}], \"usageMetadata\": {\"promptTokenCount\": 120, \"candidatesTokenCount\": 45, \"totalTokenCount\": 165}}\n\n";
        using var response = CreateSseResponse(sse);

        var events = new List<ChatEvent>();
        await foreach (var evt in provider.ParseStreamAsync(response, showDebugLog: true, CancellationToken.None))
        {
            events.Add(evt);
        }

        var tierEvents = events.Where(e => e.Type == "service_tier").ToList();
        Assert.Empty(tierEvents);
    }
}
