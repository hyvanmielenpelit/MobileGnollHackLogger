namespace MobileGnollHackLogger.Data;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

public class SystemAiApiConfiguration : IRateLimitedEntity
{
    public long Id { get; set; }

    [MaxLength(256)]
    public string DisplayName { get; set; } = default!;

    [MaxLength(32)]
    public string? DisplayNameMode { get; set; }  // "model_name" | "model_id" | "custom"; null = legacy row

    [MaxLength(64)]
    public string Provider { get; set; } = default!;

    [MaxLength(128)]
    public string ModelId { get; set; } = default!;

    [MaxLength(32)]
    public string? ThinkingLevel { get; set; }

    [MaxLength(32)]
    public string? ReasoningMode { get; set; }

    [MaxLength(32)]
    public string? ReasoningSummary { get; set; }

    [MaxLength(64)]
    public string? ServiceTier { get; set; }

    public int? MaxInputTokens { get; set; }
    public int? MaxOutputTokens { get; set; }

    /// <summary>
    /// "default" | "custom"; null = legacy row, treated as "default". Mirrors
    /// <see cref="DisplayNameMode"/>: an explicit mode is what lets a custom price legitimately
    /// leave CachedInputPricePerMillion null, which a bare "all three nulls mean default" rule
    /// cannot express.
    /// </summary>
    [MaxLength(32)]
    public string? PricingMode { get; set; }

    public decimal? InputPricePerMillion { get; set; }
    public decimal? OutputPricePerMillion { get; set; }
    public decimal? CachedInputPricePerMillion { get; set; }

    /// <summary>
    /// "catalog" | "custom"; null = legacy row, treated as "catalog". "custom" means the owner uses a model ID
    /// the model catalog does not describe, with the row's own limits and prices, and Overseer does not flag it.
    /// </summary>
    [MaxLength(32)]
    public string? ModelCatalogMode { get; set; }

    public int OrderIndex { get; set; }
    public bool IsEnabled { get; set; }

    [MaxLength(2048)]
    public string? EncryptedApiKey { get; set; }

    [MaxLength(32)]
    public string? ApiKeyNonce { get; set; }

    [MaxLength(32)]
    public string? ApiKeyTag { get; set; }

    /// <summary>The last four characters of the key in the key columns, for recognizing it. Never more.</summary>
    [MaxLength(8)]
    public string? KeyHint { get; set; }

    /// <summary>The key columns hold a copy of the provider's default key (<see cref="SystemDefaultApiKey"/>).</summary>
    public bool UseDefaultApiKey { get; set; }

    public bool IsSystemWide { get; set; }

    public ParallelExecutionMode ParallelExecutionMode { get; set; } = ParallelExecutionMode.Enabled;

    public int ModelRole { get; set; } = 3; // Bitmask: 1 = Chat, 2 = Title Generation, 4 = Benchmark (valid: 1-7, 0 is invalid). Next capability is bit 8.

    [MaxLength(2048)]
    public string? Note { get; set; }

    /// <summary>
    /// What has actually been agreed with the provider account behind this key, as a
    /// ProviderConfidentialityPosture name. Null = legacy row, treated as "Unknown", following
    /// the same convention as <see cref="PricingMode"/> and <see cref="DisplayNameMode"/>.
    /// Never inferred from the model name.
    /// </summary>
    [MaxLength(32)]
    public string? ConfidentialityPosture { get; set; }

    /// <summary>Free text for the operator: what the agreement covers, and what it does not.</summary>
    [MaxLength(1024)]
    public string? ConfidentialityNote { get; set; }

    /// <summary>
    /// Reference to the agreement establishing the posture — a DPA number, contract id or ticket.
    /// </summary>
    [MaxLength(256)]
    public string? PostureAgreementRef { get; set; }

    /// <summary>
    /// When an operator verified the posture against that agreement. **Non-null is what makes a
    /// posture operator-verified**, and only a verified posture can produce a green privacy
    /// badge; a self-declared one never does, however strong it claims to be.
    /// </summary>
    public DateTime? PostureVerifiedUtc { get; set; }

    /// <summary>Where inference physically runs, when it is known. Display and disclosure only.</summary>
    [MaxLength(64)]
    public string? DataRegion { get; set; }

    /// <summary>
    /// Scheme, authority and optional path prefix of a custom endpoint — Azure OpenAI, a
    /// gateway, or a self-hosted model server. The provider appends its own path to whatever is
    /// here, so <c>https://gw.example.com/openai</c> works. Null or empty means the provider's
    /// official public endpoint, so every existing configuration keeps working untouched.
    /// </summary>
    /// <remarks>
    /// Never used directly. It decides where the server sends an authenticated outbound
    /// request, so it is only ever read through <c>EndpointPolicy</c>, which validates the
    /// scheme, the host against the operator's allowlist, and the resolved addresses.
    /// </remarks>
    [MaxLength(2048)]
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Extra request headers as a flat JSON object. Checked against
    /// <c>PrivacySettings:CustomEndpoints:AllowedHeaderNames</c>, and can never set a
    /// credential header, <c>Host</c>, or a hop-by-hop header.
    /// </summary>
    [MaxLength(4096)]
    public string? CustomHeadersJson { get; set; }

    /// <summary>
    /// The <c>api-version</c> Azure OpenAI requires. Its presence is also what identifies an
    /// endpoint as Azure, which uses an <c>api-key</c> header rather than a bearer token.
    /// </summary>
    [MaxLength(64)]
    public string? ApiVersion { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    // Rate limits
    public int? MaxDailyChatRequests { get; set; }
    public int? MaxMonthlyChatRequests { get; set; }
    public int? MaxTotalChatRequests { get; set; }

    public int? MaxDailyTitleRequests { get; set; }
    public int? MaxMonthlyTitleRequests { get; set; }
    public int? MaxTotalTitleRequests { get; set; }

    public long? MaxDailyChatTokens { get; set; }
    public long? MaxMonthlyChatTokens { get; set; }
    public long? MaxTotalChatTokens { get; set; }

    public long? MaxDailyTitleTokens { get; set; }
    public long? MaxMonthlyTitleTokens { get; set; }
    public long? MaxTotalTitleTokens { get; set; }

    // Usage tracking
    public int DailyChatRequestsCount { get; set; }
    public int MonthlyChatRequestsCount { get; set; }
    public int TotalChatRequestsCount { get; set; }

    public int DailyTitleRequestsCount { get; set; }
    public int MonthlyTitleRequestsCount { get; set; }
    public int TotalTitleRequestsCount { get; set; }

    public long DailyChatTokensCount { get; set; }
    public long MonthlyChatTokensCount { get; set; }
    public long TotalChatTokensCount { get; set; }

    public long DailyTitleTokensCount { get; set; }
    public long MonthlyTitleTokensCount { get; set; }
    public long TotalTitleTokensCount { get; set; }

    public DateTime? LastDailyReset { get; set; }
    public DateTime? LastMonthlyReset { get; set; }

    public ICollection<UserSystemAiApiConfiguration>? UserAssignments { get; set; }
    public ICollection<GroupSystemAiApiConfiguration>? GroupAssignments { get; set; }
}
