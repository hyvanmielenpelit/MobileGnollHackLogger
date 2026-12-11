using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Overseer.Controllers;
using Overseer.Services.Tools;

namespace Overseer.Services.Providers;

public class GoogleProvider : IAiProvider
{
    public static readonly IReadOnlyList<string> ProviderHosts = new[]
    {
        "generativelanguage.googleapis.com"
    };

    private readonly IConfiguration _configuration;

    public GoogleProvider(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string ProviderName => "Google";

    public IReadOnlyList<string> SupportedServiceTiers => new[] { "priority", "flex", "standard" };

    private const string OfficialBaseUrl = "https://generativelanguage.googleapis.com";

    /// <summary>The longest raw stream error payload kept on an error event's <c>Detail</c>.</summary>
    private const int MaxErrorDetailLength = 3500;

    public void ConfigureRequest(HttpRequestMessage request, string apiKey, AiEndpointDescriptor endpoint)
    {
        /* The public API takes the key in the query string, so there is nothing to configure
           here for it. A custom endpoint is the opposite case: a Vertex or gateway endpoint
           rejects ?key= and wants the credential in a header, which is why the descriptor
           carries an auth style rather than only a URL. */
        switch (endpoint.AuthStyle)
        {
            case AiEndpointAuthStyle.BearerToken:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                break;

            case AiEndpointAuthStyle.AzureApiKey:
                request.Headers.TryAddWithoutValidation("api-key", apiKey);
                break;
        }

        ApplyCustomHeaders(request, endpoint);
    }

    public string GetChatStreamUrl(string modelId, string apiKey, AiEndpointDescriptor endpoint)
        => ComposeGenerateUrl(endpoint, modelId, apiKey, "streamGenerateContent", "alt=sse");

    public string GetTitleUrl(string modelId, string apiKey, AiEndpointDescriptor endpoint)
        => ComposeGenerateUrl(endpoint, modelId, apiKey, "generateContent", null);

    /// <summary>
    /// Builds a <c>:generateContent</c> or <c>:streamGenerateContent</c> URL, including the
    /// <c>key=</c> parameter **only** for the public endpoint's own auth style.
    /// </summary>
    /// <remarks>
    /// A custom endpoint never receives the key in the query string. Beyond being rejected, a
    /// credential in a URL ends up in proxy and gateway access logs, which is the one place a
    /// key is hardest to get back out of.
    ///
    /// What this does not do is compose a full Vertex AI path
    /// (<c>/v1/projects/…/locations/…/publishers/google/models/…</c>), which is a different
    /// shape rather than a different base. A gateway that speaks the Gemini API works; raw
    /// Vertex needs its own provider.
    /// </remarks>
    private static string ComposeGenerateUrl(
        AiEndpointDescriptor endpoint, string modelId, string apiKey, string method, string? extraQuery)
    {
        string baseUrl = endpoint.IsCustom ? endpoint.BaseUrl!.TrimEnd('/') : OfficialBaseUrl;
        var query = new List<string>();

        if (!string.IsNullOrEmpty(extraQuery))
            query.Add(extraQuery);

        if (!endpoint.IsCustom || endpoint.AuthStyle == AiEndpointAuthStyle.ProviderDefault)
            query.Add("key=" + Uri.EscapeDataString(apiKey));

        if (endpoint.AuthStyle == AiEndpointAuthStyle.AzureApiKey && !string.IsNullOrWhiteSpace(endpoint.ApiVersion))
            query.Add("api-version=" + Uri.EscapeDataString(endpoint.ApiVersion));

        string url = $"{baseUrl}/v1beta/models/{modelId}:{method}";
        return query.Count > 0 ? url + "?" + string.Join("&", query) : url;
    }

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
        // disablePromptCache sends cacheControl.mode = OFF, which stops this request writing to Gemini's
        // implicit cache; cached reads of prefixes other requests wrote stay possible. No explicit cache
        // is ever requested.
        var (systemParts, extraSystemParts, contents) = ExtractSystemAndContents(messageHistory);

        // Key insertion order is the serialization order, and it is the whole point of this
        // method's layout: Gemini's implicit cache keys on a request prefix, so everything that
        // is identical from turn to turn is emitted before `contents`, which changes every turn.
        var req = new Dictionary<string, object>();

        var orderedSystemParts = OrderSystemParts(segmentedPrompt, systemParts, extraSystemParts);
        if (orderedSystemParts.Count > 0)
        {
            req["systemInstruction"] = new { parts = orderedSystemParts };
        }

        var toolsPayload = BuildToolsPayload(requestTools.ProviderTools, requestTools.FunctionDeclarations);
        if (toolsPayload != null)
        {
            req["tools"] = toolsPayload;
            req["toolConfig"] = new Dictionary<string, object>
            {
                ["functionCallingConfig"] = new { mode = "AUTO" },
                ["include_server_side_tool_invocations"] = true
            };
        }

        var geminiSafetySettings = _configuration.GetSection("SafetySettings:Gemini").GetChildren()
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new
            {
                category = c.Key,
                threshold = c.Value
            }).ToList();

        if (geminiSafetySettings.Any())
        {
            req["safetySettings"] = geminiSafetySettings;
        }

        var genConfig = new Dictionary<string, object>();
        int? configuredDefault = _configuration.GetValue<int?>("DefaultMaxOutputTokens:Google");
        int? effectiveMaxTokens = maxOutputTokens ?? configuredDefault;
        if (effectiveMaxTokens.HasValue)
        {
            genConfig["maxOutputTokens"] = effectiveMaxTokens.Value;
        }

        if (!string.IsNullOrEmpty(thinkingLevel))
        {
            genConfig["thinkingConfig"] = new { thinkingLevel = thinkingLevel.ToUpperInvariant() };
        }

        if (genConfig.Count > 0)
        {
            req["generationConfig"] = genConfig;
        }

        if (!string.IsNullOrEmpty(serviceTier) && !string.Equals(serviceTier, "none", StringComparison.OrdinalIgnoreCase))
        {
            req["service_tier"] = serviceTier;
        }

        if (disablePromptCache)
        {
            req["cacheControl"] = new { mode = "OFF" };
        }

        req["contents"] = contents;

        return req;
    }

    /// <summary>
    /// The <c>systemInstruction</c> parts, ordered so that the text that survives a turn comes
    /// first: frozen prefix, session prefix, hoisted system messages, volatile suffix.
    /// </summary>
    /// <remarks>
    /// With a <paramref name="segmentedPrompt"/> the first system message of the history is
    /// dropped in favour of the three segments. They are the same characters — ChatService builds
    /// that message from <see cref="SegmentedPrompt.FullPrompt"/> — split at the two boundaries
    /// that separate what is stable from what is not, which is what
    /// <c>AgentLoopRunner</c> means by leaving the system prompt to the provider when a segmented
    /// prompt is in play. Without one the parts are passed through untouched.
    /// </remarks>
    private static List<object> OrderSystemParts(
        SegmentedPrompt? segmentedPrompt,
        List<object> systemParts,
        List<object> extraSystemParts)
    {
        if (segmentedPrompt == null)
        {
            return systemParts;
        }

        var ordered = new List<object>();
        if (!string.IsNullOrEmpty(segmentedPrompt.FrozenPrefix))
        {
            ordered.Add(new { text = segmentedPrompt.FrozenPrefix });
        }

        if (!string.IsNullOrEmpty(segmentedPrompt.SessionPrefix))
        {
            ordered.Add(new { text = segmentedPrompt.SessionPrefix });
        }

        ordered.AddRange(extraSystemParts);

        if (!string.IsNullOrEmpty(segmentedPrompt.VolatileSuffix))
        {
            ordered.Add(new { text = segmentedPrompt.VolatileSuffix });
        }

        return ordered;
    }

    public async IAsyncEnumerable<ChatEvent> ParseStreamAsync(
        HttpResponseMessage response,
        bool showDebugLog,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        yield return new ChatEvent { Type = "provider_history_reset", Data = "" };

        var reasoningSanitizer = new ReasoningTextSanitizer();
        var visibleSanitizer = new ReasoningTextSanitizer();
        bool replayUnavailable = false;

        // Gemini reports cumulative usage on every chunk; one report per call is emitted after the
        // stream ends, so the last chunk's figures are the call's totals.
        TokenUsageReport? lastUsage = null;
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
                var toolCallEvts = new List<ChatEvent>();
                var debugEvts = new List<ChatEvent>();
                var providerItemEvts = new List<ChatEvent>();
                ChatEvent? tierEvt = null;
                ChatEvent? errorEvt = null;
                ChatEvent? finishReasonEvt = null;

                try
                {
                    var json = JsonSerializer.Deserialize<JsonElement>(data);
                    meta.MarkEvent(ts);
                    if (json.TryGetProperty("modelVersion", out var mvProp) && mvProp.ValueKind == JsonValueKind.String
                        && !string.IsNullOrEmpty(mvProp.GetString()))
                    {
                        meta.ServedModelId = mvProp.GetString();
                    }
                    if (json.TryGetProperty("responseId", out var ridProp) && ridProp.ValueKind == JsonValueKind.String
                        && !string.IsNullOrEmpty(ridProp.GetString()))
                    {
                        meta.ResponseId = ridProp.GetString();
                    }

                    if (json.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
                    {
                        var cand = candidates[0];
                        if (cand.TryGetProperty("finishReason", out var frProp) && frProp.ValueKind == JsonValueKind.String)
                        {
                            var finishReason = frProp.GetString() ?? "";

                            // The provider's own reason for ending this response, verbatim. Last write wins:
                            // the loop runner keeps the final call's value, which is the one that describes the
                            // turn the user got.
                            if (!string.IsNullOrEmpty(finishReason))
                            {
                                finishReasonEvt = new ChatEvent { Type = "finish_reason", Data = finishReason };
                                meta.MarkCompleted(ts);
                                if (IsRefusalFinishReason(finishReason))
                                {
                                    meta.IsRefusal = true;
                                }
                            }
                            if (finishReason == "MAX_TOKENS")
                            {
                                debugEvts.Add(new ChatEvent { Type = "debug", Data = "[Google] Response incomplete: finishReason=MAX_TOKENS" });
                            }
                            if (showDebugLog && !string.IsNullOrEmpty(finishReason))
                            {
                                debugEvts.Add(new ChatEvent { Type = "debug", Data = $"[Main Chat - Google] candidate finishReason={finishReason}" });
                            }
                        }

                        if (cand.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
                        {
                            foreach (var part in parts.EnumerateArray())
                            {
                                if (part.TryGetProperty("thought", out var thoughtProp) && thoughtProp.GetBoolean() == true)
                                {
                                    meta.MarkReasoning(ts);
                                    if (!part.TryGetProperty("thoughtSignature", out var tsProp) || tsProp.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(tsProp.GetString()))
                                    {
                                        replayUnavailable = true;
                                        if (showDebugLog) debugEvts.Add(new ChatEvent { Type = "debug", Data = "[Main Chat - Google] history item: part=thought, thoughtSignature=absent" });
                                    }
                                    else
                                    {
                                        if (!replayUnavailable)
                                        {
                                            providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = part.GetRawText() });
                                        }
                                        if (showDebugLog) debugEvts.Add(new ChatEvent { Type = "debug", Data = "[Main Chat - Google] history item: part=thought, thoughtSignature=present" });
                                    }

                                    if (part.TryGetProperty("text", out var tProp))
                                    {
                                        var text = tProp.GetString() ?? "";
                                        var sanitized = reasoningSanitizer.Push(text);
                                        if (!string.IsNullOrEmpty(sanitized))
                                        {
                                            thinkingChunkStr = (thinkingChunkStr ?? "") + sanitized;
                                        }
                                    }
                                }
                                else if (part.TryGetProperty("text", out var textProp))
                                {
                                    if (!replayUnavailable)
                                    {
                                        providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = part.GetRawText() });
                                    }
                                    var text = textProp.GetString() ?? "";
                                    meta.MarkText(ts, text.Length);
                                    var sanitized = visibleSanitizer.Push(text);
                                    if (!string.IsNullOrEmpty(sanitized))
                                    {
                                        chunkStr = (chunkStr ?? "") + sanitized;
                                    }
                                    if (showDebugLog) debugEvts.Add(new ChatEvent { Type = "debug", Data = $"[Main Chat - Google] history item: part=text ({text.Length} chars)" });
                                }
                                else if (part.TryGetProperty("functionCall", out var fcProp))
                                {
                                    meta.MarkToolCall(ts);
                                    if (!replayUnavailable)
                                    {
                                        providerItemEvts.Add(new ChatEvent { Type = "provider_history_item", Data = part.GetRawText() });
                                    }
                                    var fname = fcProp.GetProperty("name").GetString();
                                    var fargs = fcProp.GetProperty("args").GetRawText();
                                    string? providerId = fcProp.TryGetProperty("id", out var fid) ? fid.GetString() : null;
                                    var callObj = new { id = Guid.NewGuid().ToString(), name = fname, arguments = fargs, raw_part = part, provider_id = providerId };
                                    toolCallEvts.Add(new ChatEvent { Type = "tool_call_complete", Data = JsonSerializer.Serialize(callObj) });
                                    if (showDebugLog) debugEvts.Add(new ChatEvent { Type = "debug", Data = $"[Main Chat - Google] history item: part=functionCall, name={fname}" });
                                }
                            }
                        }
                    }
                    else if (json.TryGetProperty("error", out var errObj))
                    {
                        var errMessage = errObj.TryGetProperty("message", out var em) ? em.GetString() : "Unknown error";
                        var errCode = errObj.TryGetProperty("code", out var ec) ? ec.GetInt32().ToString() : "unknown";
                        errorEvt = new ChatEvent
                        {
                            Type = "error",
                            Data = $"Google stream error: [{errCode}] {errMessage}",
                            // The raw payload keeps error.status and error.details[].@type (QuotaFailure, RetryInfo).
                            Detail = data.Length <= MaxErrorDetailLength ? data : data.Substring(0, MaxErrorDetailLength)
                        };
                    }

                    // A blocked prompt ends the response without a candidate finish reason; its block
                    // reason is surfaced as the finish reason instead.
                    if (json.TryGetProperty("promptFeedback", out var pfProp) && pfProp.ValueKind == JsonValueKind.Object
                        && pfProp.TryGetProperty("blockReason", out var brProp) && brProp.ValueKind == JsonValueKind.String
                        && !string.IsNullOrEmpty(brProp.GetString()))
                    {
                        meta.IsRefusal = true;
                        meta.MarkCompleted(ts);
                        finishReasonEvt ??= new ChatEvent { Type = "finish_reason", Data = brProp.GetString()! };
                    }

                    if (json.TryGetProperty("usageMetadata", out var usageProp))
                    {
                        var tier = ExtractServiceTierFromBody(json);
                        if (tier != null)
                        {
                            tierEvt = new ChatEvent { Type = "service_tier", Data = tier };
                        }

                        // toolUsePromptTokenCount is billed as input on top of promptTokenCount; the cached
                        // count is a subset of promptTokenCount only.
                        int promptTokens = (usageProp.TryGetProperty("promptTokenCount", out var pt) ? pt.GetInt32() : 0)
                            + (usageProp.TryGetProperty("toolUsePromptTokenCount", out var tupt) ? tupt.GetInt32() : 0);
                        int outputTokens = usageProp.TryGetProperty("candidatesTokenCount", out var ct) ? ct.GetInt32() : 0;
                        int cachedTokens = usageProp.TryGetProperty("cachedContentTokenCount", out var cct) ? cct.GetInt32() : 0;
                        int thoughtTokens = usageProp.TryGetProperty("thoughtsTokenCount", out var tht) ? tht.GetInt32() : 0;
                        int uncached = Math.Max(0, promptTokens - cachedTokens);

                        lastUsage = new TokenUsageReport
                        {
                            TotalPromptTokens = promptTokens,
                            CacheReadTokens = cachedTokens,
                            // Gemini reports no cache-write count; Gemini 4 writes (billed from 2027-01-12) cost 0 until it does. See docs/overseer/chat-response-telemetry.md.
                            CacheCreationTokens = 0,
                            UncachedInputTokens = uncached,
                            // candidatesTokenCount excludes thoughtsTokenCount; both are billed at the output rate.
                            OutputTokens = outputTokens + thoughtTokens,
                            ReasoningTokens = thoughtTokens
                        };

                        if (showDebugLog)
                        {
                            var totalTokens = usageProp.TryGetProperty("totalTokenCount", out var tt) ? tt.ToString() : (promptTokens + outputTokens).ToString();
                            string thoughtTokensStr = thoughtTokens > 0 ? $", thought_tokens={thoughtTokens}" : "";
                            string cachedTokensStr = cachedTokens > 0 ? $", cached_tokens={cachedTokens}" : "";
                            debugEvts.Add(new ChatEvent { Type = "debug", Data = $"[Main Chat - Google] usage: prompt_tokens={promptTokens}, output_tokens={outputTokens}, total_tokens={totalTokens}{thoughtTokensStr}{cachedTokensStr}" });

                            var unrecognized = DescribeUnrecognizedUsageFields(usageProp);
                            if (unrecognized != null)
                            {
                                debugEvts.Add(new ChatEvent { Type = "debug", Data = $"[Main Chat - Google] unrecognized usage fields: {unrecognized}" });
                            }
                        }
                    }
                }
                catch (JsonException) { }

                foreach (var dbg in debugEvts) yield return dbg;
                if (finishReasonEvt != null) yield return finishReasonEvt;
                if (errorEvt != null) yield return errorEvt;
                foreach (var pEvt in providerItemEvts) yield return pEvt;
                if (tierEvt != null) yield return tierEvt;
                if (!string.IsNullOrEmpty(thinkingChunkStr)) yield return new ChatEvent { Type = "thinking_chunk", Data = thinkingChunkStr };
                if (!string.IsNullOrEmpty(chunkStr)) yield return new ChatEvent { Type = "chunk", Data = chunkStr };
                foreach (var evt in toolCallEvts) yield return evt;
            }
        }

        var rTail = reasoningSanitizer.Flush();
        if (!string.IsNullOrEmpty(rTail)) yield return new ChatEvent { Type = "thinking_chunk", Data = rTail };

        var vTail = visibleSanitizer.Flush();
        if (!string.IsNullOrEmpty(vTail)) yield return new ChatEvent { Type = "chunk", Data = vTail };

        if (lastUsage != null)
        {
            yield return new ChatEvent
            {
                Type = "usage",
                Data = JsonSerializer.Serialize(lastUsage),
                UsageReport = lastUsage
            };
        }

        if (replayUnavailable)
        {
            if (showDebugLog) yield return new ChatEvent { Type = "debug", Data = "[Main Chat - Google] turn not replayable (thought part without thoughtSignature) — using reconstruction" };
            yield return new ChatEvent { Type = "provider_history_discard", Data = "" };
        }

        yield return new ChatEvent { Type = "call_meta", CallMeta = meta };
    }

    /// <summary>The <c>usageMetadata</c> properties this provider recognizes.</summary>
    private static readonly HashSet<string> KnownUsageMetadataFields = new(StringComparer.Ordinal)
    {
        "promptTokenCount",
        "candidatesTokenCount",
        "totalTokenCount",
        "cachedContentTokenCount",
        "thoughtsTokenCount",
        "toolUsePromptTokenCount",
        "promptTokensDetails",
        "cacheTokensDetails",
        "candidatesTokensDetails",
        "toolUsePromptTokensDetails",
        "serviceTier",
        "trafficType"
    };

    /// <summary>
    /// Every <c>usageMetadata</c> property outside <see cref="KnownUsageMetadataFields"/> as
    /// <c>name=rawValue</c>, comma-separated, or null when there is none. <c>usageMetadata</c> holds only
    /// counts and enums, never prompt text, so the result is safe to log.
    /// </summary>
    private static string? DescribeUnrecognizedUsageFields(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object) return null;

        var parts = new List<string>();
        foreach (var property in usage.EnumerateObject())
        {
            if (!KnownUsageMetadataFields.Contains(property.Name))
            {
                parts.Add($"{property.Name}={property.Value.GetRawText()}");
            }
        }

        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    /// <summary>Finish reasons with which Gemini declines to answer rather than ending normally.</summary>
    private static bool IsRefusalFinishReason(string finishReason) =>
        finishReason is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION";

    public object FormatMessage(string role, string text, List<SendMessageAttachment>? imageAttachments)
    {
        string mappedRole = role.Equals("assistant", StringComparison.OrdinalIgnoreCase) || role.Equals("model", StringComparison.OrdinalIgnoreCase)
            ? "model"
            : "user";

        if (imageAttachments != null && imageAttachments.Count > 0)
        {
            var partsList = new List<object>
            {
                new { text = text }
            };
            foreach (var img in imageAttachments)
            {
                partsList.Add(new
                {
                    inlineData = new
                    {
                        mimeType = img.ContentType,
                        data = img.Base64Data
                    }
                });
            }
            return new { role = mappedRole, parts = partsList };
        }
        return new { role = mappedRole, parts = new[] { new { text = text } } };
    }

    public List<object> PrepareMessageHistory(List<object> messages)
    {
        var formatted = new List<object>();

        foreach (var msg in messages)
        {
            var role = ProviderHelper.GetProperty(msg, "role")?.ToString() ?? "user";
            var partsProp = ProviderHelper.GetProperty(msg, "parts");

            if (partsProp != null)
            {
                formatted.Add(msg);
            }
            else
            {
                var content = ProviderHelper.GetProperty(msg, "content")?.ToString() ?? "";
                var mappedRole = (role == "assistant" || role == "model") ? "model" : role;
                formatted.Add(new { role = mappedRole, parts = new[] { new { text = content } } });
            }
        }

        return formatted;
    }

    public void AppendAssistantToolCallsToHistory(
        List<object> messageHistory,
        string iterationText,
        List<JsonElement> toolCalls,
        List<JsonElement>? providerHistoryItems = null)
    {
        if (providerHistoryItems != null && providerHistoryItems.Count > 0)
        {
            messageHistory.Add(new { role = "model", parts = providerHistoryItems });
            return;
        }

        var modelParts = new List<object>();
        if (!string.IsNullOrEmpty(iterationText))
        {
            modelParts.Add(new { text = iterationText });
        }

        foreach (var tc in toolCalls)
        {
            if (tc.TryGetProperty("raw_part", out var rawPart))
            {
                try
                {
                    var rawObj = JsonSerializer.Deserialize<object>(rawPart.GetRawText());
                    if (rawObj != null)
                    {
                        modelParts.Add(rawObj);
                        continue;
                    }
                }
                catch { }
            }

            var name = tc.GetProperty("name").GetString();
            var argsStr = tc.GetProperty("arguments").GetString();
            object argsObj = new { };
            try
            {
                if (!string.IsNullOrEmpty(argsStr))
                    argsObj = JsonSerializer.Deserialize<object>(argsStr) ?? new { };
            }
            catch { }

            modelParts.Add(new
            {
                functionCall = new
                {
                    name = name,
                    args = argsObj
                }
            });
        }

        messageHistory.Add(new { role = "model", parts = modelParts });
    }

    public void AppendToolResultsToHistory(
        List<object> messageHistory,
        List<ProviderToolResult> results)
    {
        var userParts = new List<object>();
        foreach (var res in results)
        {
            object parsedResponse = res.Content;
            try
            {
                parsedResponse = JsonSerializer.Deserialize<object>(res.Content) ?? res.Content;
            }
            catch { }

            if (!string.IsNullOrEmpty(res.ProviderToolCallId))
            {
                userParts.Add(new
                {
                    functionResponse = new
                    {
                        id = res.ProviderToolCallId,
                        name = res.ToolName,
                        response = new
                        {
                            name = res.ToolName,
                            content = parsedResponse
                        }
                    }
                });
            }
            else
            {
                userParts.Add(new
                {
                    functionResponse = new
                    {
                        name = res.ToolName,
                        response = new
                        {
                            name = res.ToolName,
                            content = parsedResponse
                        }
                    }
                });
            }
        }

        messageHistory.Add(new { role = "user", parts = userParts });
    }

    public void AppendUserTextToHistory(List<object> messageHistory, string text)
    {
        var textPart = new { text = text };

        // Joins a trailing user content that carries the function responses as one more part.
        if (messageHistory.Count > 0 &&
            ProviderHelper.GetProperty(messageHistory[^1], "role")?.ToString() == "user" &&
            ProviderHelper.GetProperty(messageHistory[^1], "parts") is IEnumerable<object> existingParts)
        {
            var parts = existingParts.ToList();
            if (parts.Any(p => ProviderHelper.GetProperty(p, "functionResponse") != null))
            {
                parts.Add(textPart);
                messageHistory[^1] = new { role = "user", parts = parts };
                return;
            }
        }

        messageHistory.Add(new { role = "user", parts = new List<object> { textPart } });
    }

    public void AppendAssistantTextToHistory(List<object> messageHistory, string visibleText, List<JsonElement>? providerHistoryItems = null)
    {
        if (string.IsNullOrWhiteSpace(visibleText)) return;

        messageHistory.Add(new { role = "model", parts = new List<object> { new { text = visibleText } } });
    }

    public bool TryRewriteToolResult(List<object> messageHistory, string toolCallId, string replacementText)
    {
        for (int i = 0; i < messageHistory.Count; i++)
        {
            var msgObj = messageHistory[i];
            var parts = ProviderHelper.GetProperty(msgObj, "parts") as IEnumerable<object>;
            if (parts == null && msgObj is JsonElement je && je.ValueKind == JsonValueKind.Object && je.TryGetProperty("parts", out var partsProp) && partsProp.ValueKind == JsonValueKind.Array)
            {
                var newParts = new List<object>();
                bool rewritten = false;
                foreach (var part in partsProp.EnumerateArray())
                {
                    if (part.TryGetProperty("functionResponse", out var frProp))
                    {
                        string? fid = frProp.TryGetProperty("id", out var fidProp) ? fidProp.GetString() : null;
                        string? fname = frProp.TryGetProperty("name", out var fnameProp) ? fnameProp.GetString() : null;
                        if (fid == toolCallId || fname == toolCallId)
                        {
                            rewritten = true;
                            if (!string.IsNullOrEmpty(fid))
                            {
                                newParts.Add(new
                                {
                                    functionResponse = new
                                    {
                                        id = fid,
                                        name = fname,
                                        response = new
                                        {
                                            name = fname,
                                            content = replacementText
                                        }
                                    }
                                });
                            }
                            else
                            {
                                newParts.Add(new
                                {
                                    functionResponse = new
                                    {
                                        name = fname,
                                        response = new
                                        {
                                            name = fname,
                                            content = replacementText
                                        }
                                    }
                                });
                            }
                            continue;
                        }
                    }
                    newParts.Add(part);
                }
                if (rewritten)
                {
                    messageHistory[i] = new { role = "user", parts = newParts };
                    return true;
                }
            }
            else if (parts != null)
            {
                var partsList = parts.ToList();
                bool rewritten = false;
                for (int p = 0; p < partsList.Count; p++)
                {
                    var fr = ProviderHelper.GetProperty(partsList[p], "functionResponse");
                    if (fr != null)
                    {
                        string? fid = ProviderHelper.GetProperty(fr, "id")?.ToString();
                        string? fname = ProviderHelper.GetProperty(fr, "name")?.ToString();
                        if (fid == toolCallId || fname == toolCallId)
                        {
                            rewritten = true;
                            if (!string.IsNullOrEmpty(fid))
                            {
                                partsList[p] = new
                                {
                                    functionResponse = new
                                    {
                                        id = fid,
                                        name = fname,
                                        response = new
                                        {
                                            name = fname,
                                            content = replacementText
                                        }
                                    }
                                };
                            }
                            else
                            {
                                partsList[p] = new
                                {
                                    functionResponse = new
                                    {
                                        name = fname,
                                        response = new
                                        {
                                            name = fname,
                                            content = replacementText
                                        }
                                    }
                                };
                            }
                        }
                    }
                }
                if (rewritten)
                {
                    messageHistory[i] = new { role = "user", parts = partsList };
                    return true;
                }
            }
        }
        return false;
    }

    public Dictionary<string, object> BuildTitleRequestBody(
        string modelId, string systemPrompt, string userMessage, int maxTokens, string? serviceTier = null)
    {
        var req = new Dictionary<string, object>
        {
            ["contents"] = new List<object>
            {
                new { role = "user", parts = new[] { new { text = $"{systemPrompt}\n\nUser Message: {userMessage}" } } }
            },
            ["generationConfig"] = new Dictionary<string, object> { ["maxOutputTokens"] = maxTokens }
        };

        if (!string.IsNullOrEmpty(serviceTier) && !string.Equals(serviceTier, "none", StringComparison.OrdinalIgnoreCase))
        {
            req["service_tier"] = serviceTier;
        }

        return req;
    }

    /// <summary>Adds <c>generationConfig.thinkingConfig</c> by the chat's rule; Gemini has no reasoning mode or safety identifier field.</summary>
    public Dictionary<string, object> BuildTitleRequestBody(
        string modelId, string systemPrompt, string userMessage, int maxTokens, string? serviceTier, string? safetyIdentifier,
        string? thinkingLevel, string? reasoningMode)
    {
        var req = BuildTitleRequestBody(modelId, systemPrompt, userMessage, maxTokens, serviceTier);
        if (!string.IsNullOrEmpty(thinkingLevel) && req["generationConfig"] is Dictionary<string, object> genConfig)
        {
            genConfig["thinkingConfig"] = new { thinkingLevel = thinkingLevel.ToUpperInvariant() };
        }
        return req;
    }

    /// <summary>
    /// Reads <c>usageMetadata</c> as the streaming loop does: the prompt includes
    /// <c>toolUsePromptTokenCount</c>, and output includes <c>thoughtsTokenCount</c>.
    /// </summary>
    public TokenUsageReport? ParseTitleUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int prompt = ReadInt(usage, "promptTokenCount") + ReadInt(usage, "toolUsePromptTokenCount");
        int candidates = ReadInt(usage, "candidatesTokenCount");
        int cached = ReadInt(usage, "cachedContentTokenCount");
        int thoughts = ReadInt(usage, "thoughtsTokenCount");
        return new TokenUsageReport
        {
            TotalPromptTokens = prompt,
            CacheReadTokens = cached,
            // Gemini reports no cache-write count; Gemini 4 writes (billed from 2027-01-12) cost 0 until it does. See docs/overseer/chat-response-telemetry.md.
            CacheCreationTokens = 0,
            UncachedInputTokens = Math.Max(0, prompt - cached),
            OutputTokens = candidates + thoughts,
            ReasoningTokens = thoughts
        };

        static int ReadInt(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
    }

    public string? ParseTitleResponse(JsonElement root)
    {
        if (root.TryGetProperty("candidates", out var candidatesArray) && candidatesArray.GetArrayLength() > 0)
        {
            var firstCandidate = candidatesArray[0];
            if (firstCandidate.TryGetProperty("content", out var cObj) &&
                cObj.TryGetProperty("parts", out var partsArr) && partsArr.ValueKind == JsonValueKind.Array)
            {
                // A thought summary part can precede the answer.
                foreach (var part in partsArr.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var thoughtProp) && thoughtProp.ValueKind == JsonValueKind.True)
                    {
                        continue;
                    }
                    if (part.TryGetProperty("text", out var textProp))
                    {
                        var text = textProp.GetString() ?? "";
                        return text.Trim('"', ' ', '\r', '\n');
                    }
                }
            }
        }
        return null;
    }

    public object? BuildWebSearchTool()
    {
        return new { googleSearch = new { } };
    }

    public object BuildFunctionDeclaration(string name, string description, object parameterSchema)
    {
        return new
        {
            name = name,
            description = description,
            parameters = parameterSchema
        };
    }

    public object? BuildToolsPayload(List<object> providerTools, List<object> functionDeclarations)
    {
        var toolsList = new List<object>();
        toolsList.AddRange(providerTools);
        if (functionDeclarations.Count > 0)
        {
            toolsList.Add(new { functionDeclarations = functionDeclarations });
        }
        return toolsList.Count > 0 ? toolsList : null;
    }

    // Measured present on :generateContent (even on 503 responses) and absent on
    // :streamGenerateContent. Reached solely from the non-streaming title-generation path.
    public string? ExtractServiceTierFromHeaders(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("x-gemini-service-tier", out var values))
        {
            return ProviderHelper.NormalizeServiceTier(values.FirstOrDefault());
        }
        return null;
    }

    public string? ExtractServiceTierFromBody(JsonElement root)
    {
        if (root.TryGetProperty("usageMetadata", out var usage) &&
            usage.TryGetProperty("serviceTier", out var tier) &&
            tier.ValueKind == JsonValueKind.String)
        {
            return ProviderHelper.NormalizeServiceTier(tier.GetString());
        }
        return null;
    }

    /// <summary>
    /// Splits the history into every system part, the parts from system messages after the first,
    /// and the conversation turns.
    /// </summary>
    /// <remarks>
    /// The second element exists for <see cref="OrderSystemParts"/>: with a segmented prompt the
    /// first system message is the prompt the segments already carry, while later ones are hoisted
    /// context that must survive. Mirrors the same split in <c>AnthropicProvider</c>.
    /// </remarks>
    private (List<object> systemParts, List<object> extraSystemParts, List<object> contents) ExtractSystemAndContents(List<object> messages)
    {
        var systemParts = new List<object>();
        var extraSystemParts = new List<object>();
        var contents = new List<object>();
        bool isFirstSystem = true;

        foreach (var msg in messages)
        {
            var role = ProviderHelper.GetProperty(msg, "role")?.ToString() ?? "user";
            if (role == "system")
            {
                var messageParts = new List<object>();
                var parts = ProviderHelper.GetProperty(msg, "parts");
                if (parts != null)
                {
                    if (parts is System.Collections.IEnumerable enumParts)
                    {
                        foreach (var p in enumParts) messageParts.Add(p);
                    }
                }
                else
                {
                    var content = ProviderHelper.GetProperty(msg, "content")?.ToString() ?? "";
                    messageParts.Add(new { text = content });
                }

                systemParts.AddRange(messageParts);
                if (!isFirstSystem)
                {
                    extraSystemParts.AddRange(messageParts);
                }

                isFirstSystem = false;
            }
            else
            {
                contents.Add(msg);
            }
        }

        return (systemParts, extraSystemParts, contents);
    }
}
