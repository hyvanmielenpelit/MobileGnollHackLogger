using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Overseer.Controllers;
using Overseer.Services.Tools;

namespace Overseer.Services.Providers;

public class AnthropicProvider : IAiProvider
{
    public static readonly IReadOnlyList<string> ProviderHosts = new[]
    {
        "api.anthropic.com"
    };

    private readonly IConfiguration _configuration;

    public AnthropicProvider(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string ProviderName => "Anthropic";

    public IReadOnlyList<string> SupportedServiceTiers => new[] { "auto", "standard_only" };

    /// <summary>
    /// A replayed thinking block is valid only while the system prompt, the tools and every earlier
    /// message are what they were when the model produced it; newer models answer a mismatch with a 400.
    /// </summary>
    public bool RequiresAppendOnlyHistory => true;

    private const string MessagesPath = "/v1/messages";

    private const string OfficialMessagesUrl = "https://api.anthropic.com" + MessagesPath;

    public void ConfigureRequest(HttpRequestMessage request, string apiKey, AiEndpointDescriptor endpoint)
    {
        switch (endpoint.AuthStyle)
        {
            case AiEndpointAuthStyle.BearerToken:
            case AiEndpointAuthStyle.AzureApiKey:
                /* A gateway in front of Anthropic authenticates the caller itself, and expects
                   a bearer token rather than the x-api-key the public API uses. */
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                break;

            case AiEndpointAuthStyle.None:
                break;

            default:
                request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                break;
        }

        /* Sent whatever the endpoint: it selects the wire format of the request body, not the
           credential, so a proxy speaking the Messages API needs it as much as the public API
           does. */
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        ApplyCustomHeaders(request, endpoint);
    }

    public string GetChatStreamUrl(string modelId, string apiKey, AiEndpointDescriptor endpoint)
        => endpoint.ComposeUrl(OfficialMessagesUrl, MessagesPath);

    private static void ApplyCustomHeaders(HttpRequestMessage request, AiEndpointDescriptor endpoint)
    {
        if (endpoint.CustomHeaders == null)
            return;

        // Already allowlisted by EndpointPolicy; nothing here can be a credential or Host header.
        foreach (var (name, value) in endpoint.CustomHeaders)
            request.Headers.TryAddWithoutValidation(name, value);
    }

    public Dictionary<string, object> BuildChatRequestBody(
        string modelId,
        List<object> messageHistory,
        int? maxOutputTokens,
        string? thinkingLevel,
        ToolsForRequest requestTools,
        string? reasoningMode = null,
        string? reasoningSummary = null,
        string? serviceTier = null,
        bool? parallelToolCalls = null,
        SegmentedPrompt? segmentedPrompt = null,
        string? promptCacheKey = null,
        bool cacheConversationTail = true,
        bool disablePromptCache = false)
    {
        var (systemContent, extraSystemContent, nonSystemMessages) = ExtractSystemAndNonSystemMessages(messageHistory);

        int defaultAnthropicTokens = _configuration.GetValue<int?>("DefaultMaxOutputTokens:Anthropic") ?? 8192;
        int effectiveMaxTokens = maxOutputTokens.HasValue ? maxOutputTokens.Value : defaultAnthropicTokens;
        // Gates all four cache_control breakpoints; a confidential or incognito turn sets none.
        bool enableCacheControl = _configuration.GetValue<bool>("PromptCacheSettings:EnableAnthropicCacheControl", true)
            && !disablePromptCache;

        var req = new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["messages"] = nonSystemMessages,
            ["stream"] = true,
            ["max_tokens"] = effectiveMaxTokens
        };

        if (enableCacheControl && segmentedPrompt != null)
        {
            var systemBlocks = new List<object>();

            // Breakpoint 2: End of frozen system block (Segment A)
            if (!string.IsNullOrEmpty(segmentedPrompt.FrozenPrefix))
            {
                systemBlocks.Add(new
                {
                    type = "text",
                    text = segmentedPrompt.FrozenPrefix,
                    cache_control = new { type = "ephemeral" }
                });
            }

            // Breakpoint 3: End of session-stable system block (Segment B + hoisted snapshot/extra system messages)
            string sessionText = segmentedPrompt.SessionPrefix ?? "";
            if (!string.IsNullOrEmpty(extraSystemContent))
            {
                sessionText = string.IsNullOrEmpty(sessionText) ? extraSystemContent : $"{sessionText}\n\n{extraSystemContent}";
            }

            if (!string.IsNullOrEmpty(sessionText))
            {
                systemBlocks.Add(new
                {
                    type = "text",
                    text = sessionText,
                    cache_control = new { type = "ephemeral" }
                });
            }

            // Volatile suffix (no cache_control)
            if (!string.IsNullOrEmpty(segmentedPrompt.VolatileSuffix))
            {
                systemBlocks.Add(new
                {
                    type = "text",
                    text = segmentedPrompt.VolatileSuffix
                });
            }

            if (systemBlocks.Count > 0)
            {
                req["system"] = systemBlocks;
            }
        }
        else if (!string.IsNullOrEmpty(systemContent))
        {
            req["system"] = systemContent;
        }

        // Anthropic is the only provider where omitting `thinking` is ambiguous: it runs adaptive
        // thinking on the 5-series but no thinking at all on Opus 4.6/4.7/4.8 and Sonnet 4.6. Google
        // and OpenAI omit-when-empty by design; do not "harmonise" this back to that pattern.
        string? effectiveEffort = EffectiveThinkingLevel(thinkingLevel);

        if (!string.IsNullOrEmpty(effectiveEffort) && !string.Equals(effectiveEffort, "none", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(reasoningSummary) && reasoningSummary != "default")
            {
                req["thinking"] = new { type = "adaptive", display = reasoningSummary };
            }
            else
            {
                req["thinking"] = new { type = "adaptive" };
            }
            req["output_config"] = new { effort = effectiveEffort };
        }

        if (!string.IsNullOrEmpty(serviceTier) && !string.Equals(serviceTier, "none", StringComparison.OrdinalIgnoreCase))
        {
            req["service_tier"] = serviceTier;
        }

        var toolsPayload = BuildToolsPayload(requestTools.ProviderTools, requestTools.FunctionDeclarations);
        if (toolsPayload != null)
        {
            // Breakpoint 1: Last tool definition in req["tools"]
            if (enableCacheControl && toolsPayload is List<object> toolsList && toolsList.Count > 0)
            {
                var lastTool = toolsList[^1];
                var name = ProviderHelper.GetProperty(lastTool, "name")?.ToString();
                var desc = ProviderHelper.GetProperty(lastTool, "description")?.ToString();
                var schema = ProviderHelper.GetProperty(lastTool, "input_schema");
                var type = ProviderHelper.GetProperty(lastTool, "type")?.ToString();
                if (type != null && schema == null)
                {
                    toolsList[^1] = new { type, name, cache_control = new { type = "ephemeral" } };
                }
                else
                {
                    toolsList[^1] = new { name, description = desc, input_schema = schema, cache_control = new { type = "ephemeral" } };
                }
            }
            req["tools"] = toolsPayload;
            if (requestTools.CallsDisabled)
            {
                req["tool_choice"] = new { type = "none" };
            }
        }

        // Breakpoint 4: Conversation tail in messages, omitted for single-shot requests
        if (enableCacheControl && cacheConversationTail && nonSystemMessages.Count > 0)
        {
            var lastIdx = nonSystemMessages.Count - 1;
            var lastMsg = nonSystemMessages[lastIdx];
            var role = ProviderHelper.GetProperty(lastMsg, "role")?.ToString() ?? "user";
            var contentObj = ProviderHelper.GetProperty(lastMsg, "content");
            if (contentObj is string textStr)
            {
                nonSystemMessages[lastIdx] = new
                {
                    role,
                    content = new List<object>
                    {
                        new { type = "text", text = textStr, cache_control = new { type = "ephemeral" } }
                    }
                };
            }
            else if (contentObj is IEnumerable<object> blocks)
            {
                var blockList = blocks.ToList();
                if (blockList.Count > 0)
                {
                    var lastBlock = blockList[^1];
                    var bType = ProviderHelper.GetProperty(lastBlock, "type")?.ToString();
                    if (bType == "tool_result")
                    {
                        var toolUseId = ProviderHelper.GetProperty(lastBlock, "tool_use_id")?.ToString();
                        var content = ProviderHelper.GetProperty(lastBlock, "content");
                        var isErr = ProviderHelper.GetProperty(lastBlock, "is_error") as bool? ?? false;
                        blockList[^1] = new
                        {
                            type = "tool_result",
                            tool_use_id = toolUseId,
                            content,
                            is_error = isErr,
                            cache_control = new { type = "ephemeral" }
                        };
                    }
                    else if (bType == "text")
                    {
                        var text = ProviderHelper.GetProperty(lastBlock, "text")?.ToString() ?? "";
                        blockList[^1] = new
                        {
                            type = "text",
                            text,
                            cache_control = new { type = "ephemeral" }
                        };
                    }
                    nonSystemMessages[lastIdx] = new { role, content = blockList };
                }
            }
        }

        return req;
    }

    private class BlockInProgress
    {
        public string Type { get; set; } = "";
        public StringBuilder Content { get; set; } = new();
        public StringBuilder Signature { get; set; } = new();
        public string? ToolId { get; set; }
        public string? ToolName { get; set; }
        public StringBuilder ToolArgs { get; set; } = new();
        /// <summary>The <c>content_block</c> of the block's start event.</summary>
        public JsonElement RawBlock { get; set; }
        public List<JsonElement> Citations { get; } = new();
    }

    /// <summary>
    /// Whether a delta of this type is folded into the replayed block. A block with any other delta
    /// cannot be sent back exactly.
    /// </summary>
    private static bool IsReplayableDelta(string blockType, string? deltaType) => (blockType, deltaType) switch
    {
        ("text", "text_delta" or "citations_delta") => true,
        ("thinking", "thinking_delta" or "signature_delta") => true,
        // Token estimates; the block's data arrives whole in its start event.
        ("redacted_thinking", "thinking_delta") => true,
        ("tool_use" or "server_tool_use", "input_json_delta") => true,
        _ => false
    };

    /// <summary>The start block with its accumulated text and citations.</summary>
    private static string BuildTextReplay(BlockInProgress block)
    {
        var node = JsonObject.Create(block.RawBlock)!;
        node["text"] = block.Content.ToString();
        if (block.Citations.Count > 0)
        {
            if (node["citations"] is not JsonArray citations)
            {
                citations = new JsonArray();
                node["citations"] = citations;
            }
            foreach (var citation in block.Citations)
            {
                citations.Add(JsonNode.Parse(citation.GetRawText()));
            }
        }
        return node.ToJsonString();
    }

    /// <summary>
    /// The start block with its accumulated input, or null when that input is not valid JSON. A block
    /// that streamed no input keeps the input of its start event.
    /// </summary>
    private static string? BuildToolReplay(BlockInProgress block)
    {
        var node = JsonObject.Create(block.RawBlock)!;
        if (block.ToolArgs.Length > 0)
        {
            try
            {
                node["input"] = JsonNode.Parse(block.ToolArgs.ToString());
            }
            catch (JsonException)
            {
                return null;
            }
        }
        else if (node["input"] is not JsonObject)
        {
            node["input"] = new JsonObject();
        }
        return node.ToJsonString();
    }

    private static string? GetStringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public async IAsyncEnumerable<ChatEvent> ParseStreamAsync(
        HttpResponseMessage response,
        bool showDebugLog,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        yield return new ChatEvent { Type = "provider_history_reset", Data = "" };

        var blocksInProgress = new Dictionary<int, BlockInProgress>();
        var reasoningSanitizer = new ReasoningTextSanitizer();
        var visibleSanitizer = new ReasoningTextSanitizer();
        // Why this response cannot be sent back exactly; null while it can.
        string? replayBlocker = null;
        var serverToolCallIds = new HashSet<string>(StringComparer.Ordinal);
        var serverToolResultIds = new HashSet<string>(StringComparer.Ordinal);
        int anthropicInputTokens = 0;
        int anthropicCacheCreationTokens = 0;
        int anthropicCacheReadTokens = 0;
        var meta = new ProviderCallMeta();

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;

            if (line.StartsWith("data: "))
            {
                long ts = ProviderCallMeta.Now();
                var data = line.Substring(6).Trim();
                string? chunkStr = null;
                string? thinkingChunkStr = null;
                ChatEvent? toolCallEvt = null;
                ChatEvent? errorEvt = null;
                ChatEvent? debugEvt = null;
                ChatEvent? tierEvt = null;
                ChatEvent? usageEvt = null;
                ChatEvent? finishReasonEvt = null;
                var providerItemEvts = new List<ChatEvent>();

                try
                {
                    var json = JsonSerializer.Deserialize<JsonElement>(data);
                    if (json.TryGetProperty("type", out var type))
                    {
                        var t = type.GetString();
                        meta.MarkEvent(ts);
                        if (t == "content_block_start")
                        {
                            int idx = json.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : 0;
                            var cb = json.GetProperty("content_block");
                            var block = new BlockInProgress { RawBlock = cb.Clone() };
                            blocksInProgress[idx] = block;

                            if (cb.TryGetProperty("type", out var cbType))
                            {
                                var typeStr = cbType.GetString() ?? "";
                                block.Type = typeStr;
                                if (typeStr == "thinking" || typeStr == "redacted_thinking")
                                {
                                    meta.MarkReasoning(ts);
                                }
                                else if (typeStr == "tool_use" || typeStr == "server_tool_use")
                                {
                                    meta.MarkToolCall(ts);
                                }
                                else if (typeStr == "fallback"
                                    && cb.TryGetProperty("model", out var fbModel)
                                    && fbModel.ValueKind == JsonValueKind.String
                                    && !string.IsNullOrEmpty(fbModel.GetString()))
                                {
                                    meta.FallbackModelId = fbModel.GetString();
                                }

                                // A turn holding a fallback block has a replay rule of its own.
                                if (typeStr == "fallback") replayBlocker ??= "fallback block";

                                if (typeStr == "tool_use")
                                {
                                    block.ToolId = cb.GetProperty("id").GetString();
                                    block.ToolName = cb.GetProperty("name").GetString();
                                }
                                else if (typeStr == "thinking")
                                {
                                    if (cb.TryGetProperty("thinking", out var tProp))
                                    {
                                        var text = tProp.GetString() ?? "";
                                        block.Content.Append(text);
                                        var sanitized = reasoningSanitizer.Push(text);
                                        if (!string.IsNullOrEmpty(sanitized))
                                        {
                                            thinkingChunkStr = sanitized;
                                        }
                                    }
                                    if (cb.TryGetProperty("signature", out var sProp))
                                    {
                                        block.Signature.Append(sProp.GetString() ?? "");
                                    }
                                }
                                else if (typeStr == "text")
                                {
                                    if (cb.TryGetProperty("text", out var txProp))
                                    {
                                        var text = txProp.GetString() ?? "";
                                        block.Content.Append(text);
                                        var sanitized = visibleSanitizer.Push(text);
                                        if (!string.IsNullOrEmpty(sanitized))
                                        {
                                            chunkStr = sanitized;
                                        }
                                    }
                                }
                            }
                        }
                        else if (t == "content_block_delta")
                        {
                            int idx = json.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : 0;
                            if (blocksInProgress.TryGetValue(idx, out var block))
                            {
                                var delta = json.GetProperty("delta");
                                var dt = GetStringProperty(delta, "type");
                                if (!IsReplayableDelta(block.Type, dt))
                                {
                                    replayBlocker ??= $"unsupported {dt ?? "untyped"} delta on a {block.Type} block";
                                }
                                if (dt != null)
                                {
                                    if (dt == "text_delta")
                                    {
                                        var text = delta.GetProperty("text").GetString() ?? "";
                                        meta.MarkText(ts, text.Length);
                                        block.Content.Append(text);
                                        var sanitized = visibleSanitizer.Push(text);
                                        if (!string.IsNullOrEmpty(sanitized))
                                        {
                                            chunkStr = sanitized;
                                        }
                                    }
                                    else if (dt == "thinking_delta")
                                    {
                                        var text = delta.GetProperty("thinking").GetString() ?? "";
                                        meta.MarkReasoning(ts);
                                        block.Content.Append(text);
                                        var sanitized = reasoningSanitizer.Push(text);
                                        if (!string.IsNullOrEmpty(sanitized))
                                        {
                                            thinkingChunkStr = sanitized;
                                        }
                                    }
                                    else if (dt == "signature_delta")
                                    {
                                        var sig = delta.GetProperty("signature").GetString() ?? "";
                                        block.Signature.Append(sig);
                                    }
                                    else if (dt == "input_json_delta")
                                    {
                                        meta.MarkToolCall(ts);
                                        block.ToolArgs.Append(delta.GetProperty("partial_json").GetString());
                                    }
                                    else if (dt == "citations_delta" && delta.TryGetProperty("citation", out var citation))
                                    {
                                        block.Citations.Add(citation.Clone());
                                    }
                                }
                            }
                        }
                        else if (t == "content_block_stop")
                        {
                            int idx = json.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : 0;
                            if (blocksInProgress.TryGetValue(idx, out var block))
                            {
                                blocksInProgress.Remove(idx);
                                if (block.Type == "thinking")
                                {
                                    var sig = block.Signature.ToString();
                                    if (string.IsNullOrEmpty(sig))
                                    {
                                        replayBlocker ??= "thinking block without signature";
                                        if (showDebugLog) debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] history item: type=thinking, signature=absent" };
                                    }
                                    else
                                    {
                                        var thoughtObj = new { type = "thinking", thinking = block.Content.ToString(), signature = sig };
                                        var rawJson = JsonSerializer.Serialize(thoughtObj);
                                        if (replayBlocker == null) providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = rawJson });
                                        if (showDebugLog) debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] history item: type=thinking, signature=present ({sig.Length} chars)" };
                                    }
                                }
                                else if (block.Type == "text")
                                {
                                    var rawJson = BuildTextReplay(block);
                                    if (replayBlocker == null) providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = rawJson });
                                    if (showDebugLog) debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] history item: type=text ({block.Content.Length} chars)" };
                                }
                                else if (block.Type == "tool_use" || block.Type == "server_tool_use")
                                {
                                    var blockId = GetStringProperty(block.RawBlock, "id") ?? "";
                                    if (block.Type == "server_tool_use") serverToolCallIds.Add(blockId);

                                    var rawJson = BuildToolReplay(block);
                                    if (rawJson == null)
                                    {
                                        // The call is not run either: it has no usable arguments.
                                        replayBlocker ??= $"{block.Type} input is not valid JSON";
                                    }
                                    else
                                    {
                                        if (replayBlocker == null) providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = rawJson });
                                        if (block.Type == "tool_use")
                                        {
                                            var callObj = new { id = block.ToolId, name = block.ToolName, arguments = block.ToolArgs.ToString() };
                                            toolCallEvt = new ChatEvent { Type = "tool_call_complete", Data = JsonSerializer.Serialize(callObj) };
                                        }
                                        if (showDebugLog) debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] history item: type={block.Type}, id={blockId}" };
                                    }
                                }
                                else
                                {
                                    // redacted_thinking, server tool results and any other block that arrives whole.
                                    if (GetStringProperty(block.RawBlock, "tool_use_id") is { } resultFor) serverToolResultIds.Add(resultFor);
                                    if (replayBlocker == null) providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = block.RawBlock.GetRawText() });
                                    if (showDebugLog) debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] history item: type={block.Type}" };
                                }
                            }
                        }
                        else if (t == "error")
                        {
                            meta.MarkCompleted(ts);
                            string errMsg = "Unknown stream error";
                            if (json.TryGetProperty("error", out var errObj))
                            {
                                var errType = errObj.TryGetProperty("type", out var et) ? et.GetString() : "unknown";
                                var errMessage = errObj.TryGetProperty("message", out var em) ? em.GetString() : "Unknown error";
                                errMsg = $"Anthropic stream error: [{errType}] {errMessage}";
                            }
                            errorEvt = new ChatEvent { Type = "error", Data = errMsg };
                        }
                        else if (t == "message_start")
                        {
                            if (json.TryGetProperty("message", out var msg))
                            {
                                var tier = ExtractServiceTierFromBody(msg);
                                if (tier != null)
                                {
                                    tierEvt = new ChatEvent { Type = "service_tier", Data = tier };
                                }

                                var resolvedModel = msg.TryGetProperty("model", out var mp) ? mp.GetString() : "unknown";
                                if (mp.ValueKind == JsonValueKind.String) meta.ServedModelId = mp.GetString();
                                if (msg.TryGetProperty("id", out var idp) && idp.ValueKind == JsonValueKind.String) meta.ResponseId = idp.GetString();
                                string usageInfo = "";
                                if (msg.TryGetProperty("usage", out var usage))
                                {
                                    ReadUsageMeta(usage, meta);
                                    anthropicInputTokens = usage.TryGetProperty("input_tokens", out var it) ? it.GetInt32() : 0;
                                    anthropicCacheCreationTokens = usage.TryGetProperty("cache_creation_input_tokens", out var cct) ? cct.GetInt32() : 0;
                                    anthropicCacheReadTokens = usage.TryGetProperty("cache_read_input_tokens", out var crt) ? crt.GetInt32() : 0;
                                    usageInfo = $", input_tokens={anthropicInputTokens}";
                                    if (anthropicCacheReadTokens > 0) usageInfo += $", cache_read={anthropicCacheReadTokens}";
                                    if (anthropicCacheCreationTokens > 0) usageInfo += $", cache_creation={anthropicCacheCreationTokens}";
                                }
                                if (showDebugLog)
                                {
                                    debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] message_start: model={resolvedModel}{usageInfo}" };
                                }
                            }
                        }
                        else if (t == "message_delta")
                        {
                            if (json.TryGetProperty("delta", out var delta2))
                            {
                                var stopReason = delta2.TryGetProperty("stop_reason", out var sr) ? sr.GetString() : "null";

                                // The provider's own reason for ending this response, verbatim. Last write
                                // wins: the loop runner keeps the final call's value, which is the one that
                                // describes the turn the user got.
                                if (!string.IsNullOrEmpty(stopReason) && stopReason != "null")
                                {
                                    finishReasonEvt = new ChatEvent { Type = "finish_reason", Data = stopReason };
                                    if (stopReason == "refusal") meta.IsRefusal = true;
                                    meta.MarkCompleted(ts);
                                }

                                string usageInfo = "";
                                if (json.TryGetProperty("usage", out var usage))
                                {
                                    ReadUsageMeta(usage, meta);
                                    int outputTokens = usage.TryGetProperty("output_tokens", out var ot) ? ot.GetInt32() : 0;
                                    usageInfo = $", output_tokens={outputTokens}";

                                    int totalPrompt = anthropicInputTokens + anthropicCacheCreationTokens + anthropicCacheReadTokens;
                                    int uncached = anthropicInputTokens + anthropicCacheCreationTokens;

                                    var report = new TokenUsageReport
                                    {
                                        TotalPromptTokens = totalPrompt,
                                        CacheReadTokens = anthropicCacheReadTokens,
                                        CacheCreationTokens = anthropicCacheCreationTokens,
                                        UncachedInputTokens = uncached,
                                        OutputTokens = outputTokens,
                                        ReasoningTokens = 0
                                    };
                                    usageEvt = new ChatEvent
                                    {
                                        Type = "usage",
                                        Data = JsonSerializer.Serialize(report),
                                        UsageReport = report
                                    };
                                }

                                if (stopReason == "max_tokens")
                                {
                                    debugEvt = new ChatEvent { Type = "debug", Data = $"[Anthropic] Response incomplete: stop_reason=max_tokens{usageInfo}" };
                                }
                                else if (showDebugLog)
                                {
                                    debugEvt = new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] message_delta: stop_reason={stopReason}{usageInfo}" };
                                }
                            }
                        }
                        else if (t == "message_stop")
                        {
                            meta.MarkCompleted(ts);
                        }
                    }
                }
                catch (JsonException) { }

                if (debugEvt != null) yield return debugEvt;
                if (finishReasonEvt != null) yield return finishReasonEvt;
                if (errorEvt != null) yield return errorEvt;
                if (providerItemEvts != null)
                {
                    foreach (var pEvt in providerItemEvts) yield return pEvt;
                }
                if (tierEvt != null) yield return tierEvt;
                if (usageEvt != null) yield return usageEvt;
                if (!string.IsNullOrEmpty(thinkingChunkStr)) yield return new ChatEvent { Type = "thinking_chunk", Data = thinkingChunkStr };
                if (!string.IsNullOrEmpty(chunkStr)) yield return new ChatEvent { Type = "chunk", Data = chunkStr };
                if (toolCallEvt != null) yield return toolCallEvt;
            }
        }

        var rTail = reasoningSanitizer.Flush();
        if (!string.IsNullOrEmpty(rTail)) yield return new ChatEvent { Type = "thinking_chunk", Data = rTail };

        var vTail = visibleSanitizer.Flush();
        if (!string.IsNullOrEmpty(vTail)) yield return new ChatEvent { Type = "chunk", Data = vTail };

        // A server tool called together with one of ours has not run yet. Continuing it takes a user message
        // of tool results alone, which the forced final instruction would break.
        if (!serverToolCallIds.IsSubsetOf(serverToolResultIds))
        {
            replayBlocker ??= "server tool call without a result";
        }

        if (replayBlocker != null)
        {
            if (showDebugLog) yield return new ChatEvent { Type = "debug", Data = $"[Main Chat - Anthropic] turn not replayable ({replayBlocker}) — using reconstruction" };
            yield return new ChatEvent { Type = "provider_history_discard", Data = "" };
        }

        yield return new ChatEvent { Type = "call_meta", CallMeta = meta };
    }

    /// <summary>
    /// Reads <c>usage.speed</c> and the fallback model from <c>usage.iterations</c> into
    /// <paramref name="meta"/>. An iteration of type <c>fallback</c>, or one whose model differs from
    /// the first iteration's, names the fallback model. Unknown shapes are ignored.
    /// </summary>
    private static void ReadUsageMeta(JsonElement usage, ProviderCallMeta meta)
    {
        if (usage.ValueKind != JsonValueKind.Object) return;

        if (usage.TryGetProperty("speed", out var sp) && sp.ValueKind == JsonValueKind.String)
        {
            meta.ServedSpeed = sp.GetString();
        }

        if (!usage.TryGetProperty("iterations", out var its) || its.ValueKind != JsonValueKind.Array) return;

        string? firstModel = null;
        foreach (var it in its.EnumerateArray())
        {
            if (it.ValueKind != JsonValueKind.Object) continue;

            string? model = it.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            if (string.IsNullOrEmpty(model)) continue;

            bool isFallback = it.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String && ty.GetString() == "fallback";
            if (isFallback)
            {
                meta.FallbackModelId = model;
            }
            else if (firstModel == null)
            {
                firstModel = model;
            }
            else if (model != firstModel)
            {
                meta.FallbackModelId = model;
            }
        }
    }

    public object FormatMessage(string role, string text, List<SendMessageAttachment>? imageAttachments)
    {
        if (imageAttachments != null && imageAttachments.Count > 0)
        {
            var contentList = new List<object>
            {
                new { type = "text", text = text }
            };
            foreach (var img in imageAttachments)
            {
                contentList.Add(new
                {
                    type = "image",
                    source = new
                    {
                        type = "base64",
                        media_type = img.ContentType,
                        data = img.Base64Data
                    }
                });
            }
            return new { role = role, content = contentList };
        }
        return new { role = role, content = text };
    }

    public List<object> PrepareMessageHistory(List<object> messages)
    {
        return AlternateAnthropicMessages(messages);
    }

    public void AppendAssistantToolCallsToHistory(
        List<object> messageHistory,
        string iterationText,
        List<JsonElement> toolCalls,
        List<JsonElement>? providerHistoryItems = null)
    {
        if (providerHistoryItems != null && providerHistoryItems.Count > 0)
        {
            messageHistory.Add(new { role = "assistant", content = providerHistoryItems });
            var updatedMsg = AlternateAnthropicMessages(messageHistory);
            messageHistory.Clear();
            messageHistory.AddRange(updatedMsg);
            return;
        }

        var contentBlocks = new List<object>();
        if (!string.IsNullOrWhiteSpace(iterationText))
        {
            contentBlocks.Add(new { type = "text", text = iterationText });
        }
        foreach (var tc in toolCalls)
        {
            var id = tc.GetProperty("id").GetString();
            var name = tc.GetProperty("name").GetString();
            var argsStr = tc.GetProperty("arguments").GetString();
            object argsObj = new { };
            try
            {
                if (!string.IsNullOrEmpty(argsStr))
                    argsObj = JsonSerializer.Deserialize<object>(argsStr) ?? new { };
            }
            catch { }
            contentBlocks.Add(new { type = "tool_use", id = id, name = name, input = argsObj });
        }

        messageHistory.Add(new { role = "assistant", content = contentBlocks });

        var updated = AlternateAnthropicMessages(messageHistory);
        messageHistory.Clear();
        messageHistory.AddRange(updated);
    }

    public void AppendToolResultsToHistory(
        List<object> messageHistory,
        List<ProviderToolResult> results)
    {
        var userContentBlocks = new List<object>();
        foreach (var res in results)
        {
            userContentBlocks.Add(new
            {
                type = "tool_result",
                tool_use_id = res.ToolCallId,
                content = res.Content,
                is_error = !res.Success
            });
        }

        messageHistory.Add(new { role = "user", content = userContentBlocks });

        var updated = AlternateAnthropicMessages(messageHistory);
        messageHistory.Clear();
        messageHistory.AddRange(updated);
    }

    public void AppendUserTextToHistory(List<object> messageHistory, string text)
    {
        var textBlock = new { type = "text", text = text };

        // Joins a trailing user message (the tool results) as one more block, so roles keep alternating.
        if (messageHistory.Count > 0 && ProviderHelper.GetProperty(messageHistory[^1], "role")?.ToString() == "user")
        {
            List<object>? blocks = ProviderHelper.GetProperty(messageHistory[^1], "content") switch
            {
                string s when s.Length > 0 => new List<object> { new { type = "text", text = s } },
                string => new List<object>(),
                IEnumerable<object> existing => existing.ToList(),
                _ => null
            };
            if (blocks != null)
            {
                blocks.Add(textBlock);
                messageHistory[^1] = new { role = "user", content = blocks };
                return;
            }
        }

        messageHistory.Add(new { role = "user", content = new List<object> { textBlock } });

        var updated = AlternateAnthropicMessages(messageHistory);
        messageHistory.Clear();
        messageHistory.AddRange(updated);
    }

    public void AppendAssistantTextToHistory(List<object> messageHistory, string visibleText, List<JsonElement>? providerHistoryItems = null)
    {
        if (string.IsNullOrWhiteSpace(visibleText)) return;

        messageHistory.Add(new { role = "assistant", content = new List<object> { new { type = "text", text = visibleText } } });

        var updated = AlternateAnthropicMessages(messageHistory);
        messageHistory.Clear();
        messageHistory.AddRange(updated);
    }

    public Dictionary<string, object> BuildTitleRequestBody(
        string modelId, string systemPrompt, string userMessage, int maxTokens, string? serviceTier = null)
    {
        var req = new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["system"] = systemPrompt,
            ["messages"] = new List<object>
            {
                new { role = "user", content = userMessage }
            },
            ["max_tokens"] = maxTokens
        };

        if (!string.IsNullOrEmpty(serviceTier) && !string.Equals(serviceTier, "none", StringComparison.OrdinalIgnoreCase))
        {
            req["service_tier"] = serviceTier;
        }

        return req;
    }

    public Dictionary<string, object> BuildTitleRequestBody(
        string modelId, string systemPrompt, string userMessage, int maxTokens, string? serviceTier, string? safetyIdentifier)
        => WithSafetyIdentifier(BuildTitleRequestBody(modelId, systemPrompt, userMessage, maxTokens, serviceTier), safetyIdentifier);

    /// <summary>
    /// Adds adaptive thinking at the configured level. An unset level adds nothing: titles do not apply
    /// <c>AnthropicSettings:ExplicitDefaultEffort</c>.
    /// </summary>
    public Dictionary<string, object> BuildTitleRequestBody(
        string modelId, string systemPrompt, string userMessage, int maxTokens, string? serviceTier, string? safetyIdentifier,
        string? thinkingLevel, string? reasoningMode)
    {
        var req = BuildTitleRequestBody(modelId, systemPrompt, userMessage, maxTokens, serviceTier);
        if (!string.IsNullOrEmpty(thinkingLevel) && !string.Equals(thinkingLevel, "none", StringComparison.OrdinalIgnoreCase))
        {
            req["thinking"] = new { type = "adaptive" };
            req["output_config"] = new { effort = thinkingLevel };
        }
        return WithSafetyIdentifier(req, safetyIdentifier);
    }

    /// <summary>The configured level, or <c>AnthropicSettings:ExplicitDefaultEffort</c> (default <c>high</c>) when none is configured.</summary>
    public string? EffectiveThinkingLevel(string? configuredLevel)
    {
        if (!string.IsNullOrEmpty(configuredLevel))
        {
            return configuredLevel;
        }

        string? fallback = _configuration.GetValue<string>("AnthropicSettings:ExplicitDefaultEffort") ?? "high";
        return string.IsNullOrEmpty(fallback) || string.Equals(fallback, "none", StringComparison.OrdinalIgnoreCase)
            ? null
            : fallback;
    }

    public Dictionary<string, object> BuildChatRequestBody(
        string modelId,
        List<object> messageHistory,
        int? maxOutputTokens,
        string? thinkingLevel,
        ToolsForRequest requestTools,
        string? reasoningMode,
        string? reasoningSummary,
        string? serviceTier,
        bool? parallelToolCalls,
        SegmentedPrompt? segmentedPrompt,
        string? promptCacheKey,
        bool cacheConversationTail,
        bool disablePromptCache,
        string? safetyIdentifier)
        => WithSafetyIdentifier(BuildChatRequestBody(modelId, messageHistory, maxOutputTokens, thinkingLevel, requestTools,
            reasoningMode, reasoningSummary, serviceTier, parallelToolCalls, segmentedPrompt, promptCacheKey,
            cacheConversationTail, disablePromptCache), safetyIdentifier);

    /// <summary>Adds <c>metadata.user_id</c>, Anthropic's end-user identifier, when one is given.</summary>
    private static Dictionary<string, object> WithSafetyIdentifier(Dictionary<string, object> body, string? safetyIdentifier)
    {
        if (!string.IsNullOrEmpty(safetyIdentifier))
        {
            body["metadata"] = new Dictionary<string, object> { ["user_id"] = safetyIdentifier };
        }
        return body;
    }

    public string GetTitleUrl(string modelId, string apiKey, AiEndpointDescriptor endpoint)
        => endpoint.ComposeUrl(OfficialMessagesUrl, MessagesPath);

    /// <summary>Reads <c>usage</c> as the streaming loop does across <c>message_start</c> and <c>message_delta</c>.</summary>
    public TokenUsageReport? ParseTitleUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int input = ReadInt(usage, "input_tokens");
        int cacheCreation = ReadInt(usage, "cache_creation_input_tokens");
        int cacheRead = ReadInt(usage, "cache_read_input_tokens");
        int output = ReadInt(usage, "output_tokens");
        return new TokenUsageReport
        {
            TotalPromptTokens = input + cacheCreation + cacheRead,
            CacheReadTokens = cacheRead,
            CacheCreationTokens = cacheCreation,
            UncachedInputTokens = input + cacheCreation,
            OutputTokens = output,
            ReasoningTokens = 0
        };

        static int ReadInt(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
    }

    public string? ParseTitleResponse(JsonElement root)
    {
        if (root.TryGetProperty("content", out var contentArray) && contentArray.ValueKind == JsonValueKind.Array)
        {
            // A thinking block can precede the text.
            foreach (var block in contentArray.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "text"
                    && block.TryGetProperty("text", out var textProp))
                {
                    var text = textProp.GetString() ?? "";
                    return text.Trim('"', ' ', '\r', '\n');
                }
            }
        }
        return null;
    }

    public object? BuildWebSearchTool()
    {
        return new { type = "web_search_20260318", name = "web_search" };
    }

    public object BuildFunctionDeclaration(string name, string description, object parameterSchema)
    {
        return new
        {
            name = name,
            description = description,
            input_schema = parameterSchema
        };
    }

    public object? BuildToolsPayload(List<object> providerTools, List<object> functionDeclarations)
    {
        var combined = new List<object>();
        combined.AddRange(providerTools);
        combined.AddRange(functionDeclarations);
        return combined.Count > 0 ? combined : null;
    }

    public bool TryRewriteToolResult(List<object> messageHistory, string toolCallId, string replacementText)
    {
        for (int i = 0; i < messageHistory.Count; i++)
        {
            var msgObj = messageHistory[i];
            var role = ProviderHelper.GetProperty(msgObj, "role")?.ToString();
            if (role != "user") continue;

            var content = ProviderHelper.GetProperty(msgObj, "content");
            if (content is IEnumerable<object> blocks)
            {
                var blockList = blocks.ToList();
                bool rewritten = false;
                for (int b = 0; b < blockList.Count; b++)
                {
                    var block = blockList[b];
                    var type = ProviderHelper.GetProperty(block, "type")?.ToString();
                    var toolUseId = ProviderHelper.GetProperty(block, "tool_use_id")?.ToString();
                    if (type == "tool_result" && toolUseId == toolCallId)
                    {
                        var isErr = ProviderHelper.GetProperty(block, "is_error") as bool? ?? false;
                        blockList[b] = new
                        {
                            type = "tool_result",
                            tool_use_id = toolCallId,
                            content = replacementText,
                            is_error = isErr
                        };
                        rewritten = true;
                    }
                }
                if (rewritten)
                {
                    messageHistory[i] = new { role = "user", content = blockList };
                    return true;
                }
            }
        }
        return false;
    }

    private (string systemContent, string? extraSystemContent, List<object> nonSystemMessages) ExtractSystemAndNonSystemMessages(List<object> messages)
    {
        var systemSb = new StringBuilder();
        var extraSystemSb = new StringBuilder();
        var nonSystem = new List<object>();
        bool isFirstSystem = true;

        foreach (var msg in messages)
        {
            var role = ProviderHelper.GetProperty(msg, "role")?.ToString();
            if (role == "system")
            {
                var content = ProviderHelper.GetProperty(msg, "content")?.ToString();
                if (!string.IsNullOrEmpty(content))
                {
                    if (isFirstSystem)
                    {
                        systemSb.Append(content);
                        isFirstSystem = false;
                    }
                    else
                    {
                        if (extraSystemSb.Length > 0) extraSystemSb.AppendLine();
                        extraSystemSb.Append(content);
                        if (systemSb.Length > 0) systemSb.AppendLine();
                        systemSb.Append(content);
                    }
                }
            }
            else
            {
                nonSystem.Add(msg);
            }
        }

        string? extra = extraSystemSb.Length > 0 ? extraSystemSb.ToString() : null;
        return (systemSb.ToString(), extra, nonSystem);
    }

    private List<object> AlternateAnthropicMessages(List<object> messages)
    {
        var result = new List<object>();
        string? currentRole = null;

        foreach (var msg in messages)
        {
            var role = ProviderHelper.GetProperty(msg, "role")?.ToString();
            if (role == "system")
            {
                result.Add(msg);
                continue;
            }

            if (currentRole == null)
            {
                result.Add(msg);
                currentRole = role;
            }
            else if (currentRole == role)
            {
                if (role == "assistant")
                {
                    result.Add(new { role = "user", content = "Continue" });
                    result.Add(msg);
                }
                else if (role == "user")
                {
                    result.Add(new { role = "assistant", content = "I understand. Please continue." });
                    result.Add(msg);
                }
            }
            else
            {
                result.Add(msg);
                currentRole = role;
            }
        }

        return result;
    }

    public string? ExtractServiceTierFromBody(JsonElement root)
    {
        var target = root.TryGetProperty("message", out var msg) ? msg : root;
        if (target.TryGetProperty("usage", out var usage) &&
            usage.TryGetProperty("service_tier", out var tier) &&
            tier.ValueKind == JsonValueKind.String)
        {
            return ProviderHelper.NormalizeServiceTier(tier.GetString());
        }
        return null;
    }
}
