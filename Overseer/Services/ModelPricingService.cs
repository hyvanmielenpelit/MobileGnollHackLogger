namespace Overseer.Services;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MobileGnollHackLogger.Data;
using Overseer.Services.Providers;

public enum ModelPricingSource { Catalog, Custom }

/// <summary>
/// The second rate card a provider applies to a single request whose prompt exceeds
/// <see cref="ThresholdInputTokens"/>. Absolute rates rather than a multiplier: providers surcharge
/// input and output by different factors (OpenAI 2x/1.5x, Google Pro 2x/1.5x).
/// </summary>
public record LongContextPricing(
    int ThresholdInputTokens,
    decimal InputPerMillion,
    decimal OutputPerMillion,
    decimal? CachedInputPerMillion = null,
    decimal? CacheWritePerMillion = null);

/// <summary>
/// A price change the provider has already announced for a future date. The base card is always the
/// rate in force today; this names what changes on <see cref="EffectiveFrom"/>. Null rates leave the base
/// rates in force, <see cref="ServiceTierMultipliers"/> is merged key by key over the base map, and
/// <see cref="LongContext"/> replaces the base long-context card.
/// </summary>
public record ScheduledPricingChange(
    DateOnly EffectiveFrom,
    decimal? InputPerMillion,
    decimal? OutputPerMillion,
    decimal? CachedInputPerMillion = null,
    decimal? CacheWritePerMillion = null,
    string? Note = null,
    IReadOnlyDictionary<string, decimal>? ServiceTierMultipliers = null,
    LongContextPricing? LongContext = null);

public record ModelPricing(
    decimal InputPerMillion,
    decimal OutputPerMillion,
    decimal? CachedInputPerMillion = null,
    decimal? CacheWritePerMillion = null,
    ModelPricingSource Source = ModelPricingSource.Catalog,
    string? AsOf = null,
    LongContextPricing? LongContext = null,
    IReadOnlyDictionary<string, decimal>? ServiceTierMultipliers = null,
    ScheduledPricingChange? ScheduledChange = null,
    bool ScheduleElapsed = false);

/// <summary>
/// The price cards resolved for a run's roles. <see cref="CoAssessor"/> is the panel's member B,
/// null on a single-assessor run; it also prices member B's own synthesis.
/// </summary>
public record BenchmarkRunPricing(
    ModelPricing? Candidate = null,
    ModelPricing? Assessor = null,
    ModelPricing? ClaimVerifier = null,
    ModelPricing? SecondOpinion = null,
    bool IsSnapshot = false,
    ModelPricing? CoAssessor = null);

/// <summary>
/// One benchmark run's cost, split across the roles that spend on it.
///
/// <para><see cref="Grading"/> is <see cref="Assessor"/>, <see cref="SecondOpinion"/>,
/// <see cref="ClaimVerifier"/>, <see cref="Synthesis"/>, <see cref="CoAssessor"/> and
/// <see cref="CoSynthesis"/> together; <see cref="Total"/> is those plus <see cref="Candidate"/>.
/// Both subtotals are derived where the roles are costed, so a report and a screen reading the
/// same run cannot disagree about what "grading" includes. The two co-assessor roles are zero on
/// a single-assessor run.</para>
///
/// <para><see cref="Incomplete"/> says a role that spent tokens has no resolved price. The per-role
/// figures still stand and are worth showing, but <see cref="Total"/> is 0 in that case: a sum that
/// silently omits a role reads as a run total and is worse than no figure at all.</para>
///
/// <para><see cref="Source"/> is <c>"custom"</c>, <c>"catalog"</c>, <c>"mixed"</c>, or empty when no
/// role resolved to a price card at all.</para>
/// </summary>
public readonly record struct BenchmarkRoleCosts(
    decimal Candidate, decimal Assessor, decimal SecondOpinion, decimal ClaimVerifier,
    decimal Synthesis, decimal Grading, decimal Total, bool Incomplete, string Source,
    decimal CoAssessor = 0m, decimal CoSynthesis = 0m);

/// <summary>
/// One costing split into the four disjoint buckets a provider bills, so a caller that wants to show
/// the parts never has to recompute them from a rate card of its own.
///
/// <para><see cref="Total"/> is the sum of the four, by construction. A consumer printing the parts
/// beside the total therefore cannot print a set that does not add up, which is the whole reason this
/// type exists.</para>
///
/// <para><see cref="LongContextPortion"/> is <b>not</b> a fifth bucket. It is how much of
/// <see cref="Total"/> was billed at the long-context card, and its tokens are already counted in the
/// four buckets — the same subset relationship <see cref="LongContextTokenBuckets"/> carries. Adding
/// it to <see cref="Total"/> would double count.</para>
///
/// <para>Every figure is already scaled by the served service-tier multiplier, so the parts and the
/// total sit in the same units as anything the pricing service returns.</para>
/// </summary>
public readonly record struct ModelCostBreakdown(
    decimal UncachedInput,
    decimal CacheRead,
    decimal CacheWrite,
    decimal Output,
    decimal LongContextPortion)
{
    public decimal Total => UncachedInput + CacheRead + CacheWrite + Output;

    public static ModelCostBreakdown operator +(ModelCostBreakdown a, ModelCostBreakdown b)
        => new(a.UncachedInput + b.UncachedInput, a.CacheRead + b.CacheRead,
               a.CacheWrite + b.CacheWrite, a.Output + b.Output,
               a.LongContextPortion + b.LongContextPortion);

    public ModelCostBreakdown Scale(decimal multiplier)
        => new(UncachedInput * multiplier, CacheRead * multiplier, CacheWrite * multiplier,
               Output * multiplier, LongContextPortion * multiplier);
}

/// <summary>
/// The roles of <see cref="BenchmarkRoleCosts"/>, each as its bucket breakdown. Produced by the
/// same per-role wiring that produces the totals, so a role's parts and its total come from one call.
/// </summary>
public readonly record struct BenchmarkRoleCostBreakdowns(
    ModelCostBreakdown Candidate,
    ModelCostBreakdown Assessor,
    ModelCostBreakdown SecondOpinion,
    ModelCostBreakdown ClaimVerifier,
    ModelCostBreakdown Synthesis,
    ModelCostBreakdown CoAssessor = default,
    ModelCostBreakdown CoSynthesis = default);

public class ModelPricingService
{
    private readonly ModelMetadataService _metadata;
    private readonly ApplicationDbContext _db;
    private readonly Dictionary<long, ModelPricing?> _configCache = new();

    public ModelPricingService(ModelMetadataService metadata, ApplicationDbContext db)
    {
        _metadata = metadata;
        _db = db;
    }

    // Resolution order, highest first:
    //   1. the configuration's own Custom override
    //   2. the provider catalog default for its model id
    //   3. null — "not published", never zero
    public virtual ModelPricing? Resolve(SystemAiApiConfiguration config)
    {
        if (config == null) return null;

        if (string.Equals(config.PricingMode, "custom", StringComparison.OrdinalIgnoreCase) &&
            config.InputPricePerMillion.HasValue && config.OutputPricePerMillion.HasValue)
        {
            // Custom overrides are flat-rate by design: no long-context card, no service-tier multiplier, no
            // schedule. Supporting all three would need a threshold, four rates, a multiplier map and a date on
            // both override entities; nobody has one. An operator who needs any of them sets the rate they want.
            // The model form says so to the operator — see ai-model-form's pricing help text.
            return new ModelPricing(
                config.InputPricePerMillion.Value,
                config.OutputPricePerMillion.Value,
                config.CachedInputPricePerMillion,
                CacheWritePerMillion: null,
                Source: ModelPricingSource.Custom,
                AsOf: null,
                LongContext: null,
                ServiceTierMultipliers: null,
                ScheduledChange: null);
        }

        return ResolveDefault(config.Provider, config.ModelId);
    }

    public virtual ModelPricing? Resolve(UserAiModel model)
    {
        if (model == null) return null;

        if (string.Equals(model.PricingMode, "custom", StringComparison.OrdinalIgnoreCase) &&
            model.InputPricePerMillion.HasValue && model.OutputPricePerMillion.HasValue)
        {
            // Custom overrides are flat-rate by design: no long-context card, no service-tier multiplier, no
            // schedule. Supporting all three would need a threshold, four rates, a multiplier map and a date on
            // both override entities; nobody has one. An operator who needs any of them sets the rate they want.
            // The model form says so to the operator — see ai-model-form's pricing help text.
            return new ModelPricing(
                model.InputPricePerMillion.Value,
                model.OutputPricePerMillion.Value,
                model.CachedInputPricePerMillion,
                CacheWritePerMillion: null,
                Source: ModelPricingSource.Custom,
                AsOf: null,
                LongContext: null,
                ServiceTierMultipliers: null,
                ScheduledChange: null);
        }

        return ResolveDefault(model.Provider, model.ModelId);
    }

    /// <param name="today">UTC today by default; injected only by tests, which must be able to stand
    /// either side of a scheduled change without waiting for the calendar.</param>
    public virtual ModelPricing? ResolveDefault(string? provider, string? modelId, DateOnly? today = null)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(modelId))
            return null;

        var meta = _metadata.GetMetadata(provider, modelId);
        if (meta?.DefaultPricing == null)
            return null;

        var dp = meta.DefaultPricing;
        var scheduled = ParseScheduled(dp.ScheduledChange);   // null when absent or the date is unparseable
        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        bool elapsed = scheduled != null && now >= scheduled.EffectiveFrom;

        // The base card is always the rate in force today. An elapsed schedule overrides what it names —
        // rates, tier multipliers, the long-context card — and leaves the rest as the base card has it.
        // ScheduleElapsed is not an error: the price is correct, but the catalog entry now carries a
        // change that has already happened and should be folded into the base card and re-verified. The
        // admin views surface it for exactly that reason.
        return new ModelPricing(
            elapsed ? (scheduled!.InputPerMillion  ?? dp.InputPerMillion)  : dp.InputPerMillion,
            elapsed ? (scheduled!.OutputPerMillion ?? dp.OutputPerMillion) : dp.OutputPerMillion,
            elapsed ? (scheduled!.CachedInputPerMillion ?? dp.CachedInputPerMillion) : dp.CachedInputPerMillion,
            elapsed ? (scheduled!.CacheWritePerMillion  ?? dp.CacheWritePerMillion)  : dp.CacheWritePerMillion,
            ModelPricingSource.Catalog,
            dp.AsOf,
            LongContext: elapsed && scheduled!.LongContext != null ? scheduled.LongContext : ToLongContext(dp.LongContext),
            ServiceTierMultipliers: elapsed
                ? MergeTierMultipliers(dp.ServiceTierMultipliers, scheduled!.ServiceTierMultipliers)
                : dp.ServiceTierMultipliers,
            ScheduledChange: scheduled,
            ScheduleElapsed: elapsed);
    }

    /// <summary>The base map overlaid key by key with the scheduled one, as a new dictionary; the catalog's
    /// own map is never mutated.</summary>
    private static IReadOnlyDictionary<string, decimal>? MergeTierMultipliers(
        IReadOnlyDictionary<string, decimal>? baseMap, IReadOnlyDictionary<string, decimal>? scheduledMap)
    {
        if (scheduledMap == null || scheduledMap.Count == 0) return baseMap;

        var merged = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (baseMap != null)
        {
            foreach (var (key, value) in baseMap) merged[key] = value;
        }
        foreach (var (key, value) in scheduledMap) merged[key] = value;
        return merged;
    }

    /// <summary>Whether the change moves a rate every call pays, or the multiplier of <paramref name="costTier"/>.</summary>
    public static bool ScheduleAffects(ScheduledPricingChange change, string? costTier)
    {
        if (change == null) return false;

        if (change.InputPerMillion.HasValue || change.OutputPerMillion.HasValue
            || change.CachedInputPerMillion.HasValue || change.CacheWritePerMillion.HasValue
            || change.LongContext != null)
        {
            return true;
        }

        var key = ProviderHelper.NormalizeServiceTier(costTier);
        return key != null && change.ServiceTierMultipliers != null && change.ServiceTierMultipliers.ContainsKey(key);
    }

    /// <summary>
    /// Converts a catalog long-context block to its runtime record, or null when the entry publishes a
    /// single flat rate. Never inferred from a sibling model: a long-context tier exists only where the
    /// provider's own page states one.
    /// </summary>
    internal static LongContextPricing? ToLongContext(ModelCatalogLongContextPricing? source)
    {
        if (source == null || source.ThresholdInputTokens <= 0) return null;

        return new LongContextPricing(
            source.ThresholdInputTokens,
            source.InputPerMillion,
            source.OutputPerMillion,
            source.CachedInputPerMillion,
            source.CacheWritePerMillion);
    }

    /// <summary>
    /// Converts a catalog scheduled-change block to its runtime record. It yields null — the base card,
    /// unchanged — when <c>effectiveFrom</c> is missing or unparseable, when only one of input and
    /// output is set, or when the block names no rates, no tier multipliers and no long-context card.
    /// A malformed schedule must never silently change a price.
    /// </summary>
    internal static ScheduledPricingChange? ParseScheduled(ModelCatalogScheduledPricing? source)
    {
        if (source == null || string.IsNullOrWhiteSpace(source.EffectiveFrom)) return null;

        if (!DateOnly.TryParseExact(
                source.EffectiveFrom.Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveFrom))
        {
            return null;
        }

        if (source.InputPerMillion.HasValue != source.OutputPerMillion.HasValue) return null;

        Dictionary<string, decimal>? tiers = null;
        if (source.ServiceTierMultipliers is { Count: > 0 })
        {
            tiers = new Dictionary<string, decimal>(source.ServiceTierMultipliers, StringComparer.OrdinalIgnoreCase);
        }

        var longContext = ToLongContext(source.LongContext);

        if (!source.InputPerMillion.HasValue
            && !source.CachedInputPerMillion.HasValue
            && !source.CacheWritePerMillion.HasValue
            && tiers == null
            && longContext == null)
        {
            return null;
        }

        return new ScheduledPricingChange(
            effectiveFrom,
            source.InputPerMillion,
            source.OutputPerMillion,
            source.CachedInputPerMillion,
            source.CacheWritePerMillion,
            source.Note,
            tiers,
            longContext);
    }

    /// <summary>
    /// The multiplier for the tier the provider actually served. Reads ActualServiceTierUsed first and
    /// only falls back to the requested tier: the two use different value spaces (OpenAI requests
    /// "auto"/"fast" and serves "default"/"priority"), and a priority request that was served default
    /// must be billed as default. Unknown or unlisted tiers — including "default" and "standard" — are
    /// 1.0, never zero.
    /// </summary>
    public static decimal ResolveServiceTierMultiplier(
        ModelPricing pricing, string? actualServiceTier, string? requestedServiceTier)
    {
        if (pricing?.ServiceTierMultipliers == null) return 1.0m;

        // Once the provider has reported a served tier, that tier is what was billed — listed or not.
        // Falling through to the requested tier here would be exactly the R3 defect: OpenAI requests
        // "auto"/"fast" and serves "default"/"priority", so a priority request served as default is
        // reported as "default", which no catalog lists, and the fall-through would bill it at 2x.
        var servedKey = ProviderHelper.NormalizeServiceTier(actualServiceTier);
        if (servedKey != null)
        {
            return pricing.ServiceTierMultipliers.TryGetValue(servedKey, out var served) ? served : 1.0m;
        }

        // Only when the provider reported no tier at all does the requested one stand in for it.
        var requestedKey = ProviderHelper.NormalizeServiceTier(requestedServiceTier);
        if (requestedKey != null && pricing.ServiceTierMultipliers.TryGetValue(requestedKey, out var requested))
        {
            return requested;
        }

        return 1.0m;
    }

    public virtual async Task<ModelPricing?> ResolveForConfigurationAsync(
        long? configurationId, string? providerFallback, string? modelIdFallback)
    {
        if (configurationId.HasValue)
        {
            if (_configCache.TryGetValue(configurationId.Value, out var cachedPricing))
            {
                return cachedPricing;
            }

            var config = await _db.SystemAiApiConfigurations.FindAsync(configurationId.Value);
            if (config != null)
            {
                var resolved = Resolve(config);
                _configCache[configurationId.Value] = resolved;
                return resolved;
            }
        }

        return ResolveDefault(providerFallback, modelIdFallback);
    }

    public virtual async Task<BenchmarkRunPricing> ResolveForRunAsync(BenchmarkRun run)
    {
        if (run == null) return new BenchmarkRunPricing();

        if (!string.IsNullOrWhiteSpace(run.PricingSnapshotJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(run.PricingSnapshotJson);
                var root = doc.RootElement;
                ModelPricing? ParseRole(string roleName)
                {
                    if (root.TryGetProperty(roleName, out var roleElem) && roleElem.ValueKind == JsonValueKind.Object)
                    {
                        decimal inPrice = roleElem.TryGetProperty("inputPerMillion", out var pIn) ? pIn.GetDecimal() : 0m;
                        decimal outPrice = roleElem.TryGetProperty("outputPerMillion", out var pOut) ? pOut.GetDecimal() : 0m;
                        decimal? cachedIn = roleElem.TryGetProperty("cachedInputPerMillion", out var pCIn) && pCIn.ValueKind == JsonValueKind.Number ? pCIn.GetDecimal() : null;
                        decimal? cacheWrite = roleElem.TryGetProperty("cacheWritePerMillion", out var pCW) && pCW.ValueKind == JsonValueKind.Number ? pCW.GetDecimal() : null;
                        string sourceStr = roleElem.TryGetProperty("source", out var pSrc) ? pSrc.GetString() ?? "catalog" : "catalog";
                        var source = string.Equals(sourceStr, "custom", StringComparison.OrdinalIgnoreCase) ? ModelPricingSource.Custom : ModelPricingSource.Catalog;
                        string? asOf = roleElem.TryGetProperty("asOf", out var pAsOf) ? pAsOf.GetString() : null;

                        // The snapshot stores the *resolved* card, so a run started before a scheduled
                        // change recosts at the rates that applied when it ran, and no schedule logic runs
                        // on the replay path at all. A snapshot without these keys parses to flat pricing,
                        // which every run recorded before tiered pricing existed is.
                        LongContextPricing? longContext = null;
                        if (roleElem.TryGetProperty("longContext", out var pLc) && pLc.ValueKind == JsonValueKind.Object)
                        {
                            int threshold = pLc.TryGetProperty("thresholdInputTokens", out var pTh) && pTh.ValueKind == JsonValueKind.Number
                                ? pTh.GetInt32() : 0;
                            if (threshold > 0)
                            {
                                longContext = new LongContextPricing(
                                    threshold,
                                    pLc.TryGetProperty("inputPerMillion", out var lIn) ? lIn.GetDecimal() : 0m,
                                    pLc.TryGetProperty("outputPerMillion", out var lOut) ? lOut.GetDecimal() : 0m,
                                    pLc.TryGetProperty("cachedInputPerMillion", out var lCIn) && lCIn.ValueKind == JsonValueKind.Number ? lCIn.GetDecimal() : null,
                                    pLc.TryGetProperty("cacheWritePerMillion", out var lCW) && lCW.ValueKind == JsonValueKind.Number ? lCW.GetDecimal() : null);
                            }
                        }

                        Dictionary<string, decimal>? tiers = null;
                        if (roleElem.TryGetProperty("serviceTierMultipliers", out var pTiers) && pTiers.ValueKind == JsonValueKind.Object)
                        {
                            tiers = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                            foreach (var tierProp in pTiers.EnumerateObject())
                            {
                                if (tierProp.Value.ValueKind == JsonValueKind.Number)
                                {
                                    tiers[tierProp.Name] = tierProp.Value.GetDecimal();
                                }
                            }
                            if (tiers.Count == 0) tiers = null;
                        }

                        return new ModelPricing(
                            inPrice, outPrice, cachedIn, cacheWrite, source, asOf,
                            LongContext: longContext,
                            ServiceTierMultipliers: tiers);
                    }
                    return null;
                }

                var candidate = ParseRole("candidate");
                var assessor = ParseRole("assessor");
                var claimVerifier = ParseRole("claimVerifier");
                var secondOpinion = ParseRole("secondOpinion");
                var coAssessor = ParseRole("coAssessor");

                // A panel run whose snapshot has no coAssessor key resolves that card live, like the
                // whole card set of a run recorded before snapshots existed. A key present as null
                // records an unpriced model and stays null.
                if (coAssessor == null && run.CoAssessorModelConfigurationId.HasValue && !root.TryGetProperty("coAssessor", out _))
                {
                    coAssessor = await ResolveForConfigurationAsync(
                        run.CoAssessorModelConfigurationId,
                        run.CoAssessorModelSnapshot?.Provider, run.CoAssessorModelSnapshot?.ModelId);
                }

                return new BenchmarkRunPricing(candidate, assessor, claimVerifier, secondOpinion, IsSnapshot: true, CoAssessor: coAssessor);
            }
            catch
            {
                // Fall back to live resolution if snapshot json was corrupt
            }
        }

        var liveCandidate = await ResolveForConfigurationAsync(run.TestedModelConfigurationId, run.TestedModelSnapshot.Provider, run.TestedModelSnapshot.ModelId);
        var liveAssessor = await ResolveForConfigurationAsync(run.AssessorModelConfigurationId, run.AssessorModelSnapshot.Provider, run.AssessorModelSnapshot.ModelId);
        var liveVerifier = await ResolveForConfigurationAsync(run.ClaimVerifierModelConfigurationId, run.ClaimVerifierModelSnapshot?.Provider, run.ClaimVerifierModelSnapshot?.ModelId);
        var liveSecondOpinion = await ResolveForConfigurationAsync(run.SecondOpinionAssessorModelConfigurationId, run.SecondOpinionAssessorModelSnapshot?.Provider, run.SecondOpinionAssessorModelSnapshot?.ModelId);
        var liveCoAssessor = run.CoAssessorModelConfigurationId.HasValue || run.CoAssessorModelSnapshot != null
            ? await ResolveForConfigurationAsync(run.CoAssessorModelConfigurationId, run.CoAssessorModelSnapshot?.Provider, run.CoAssessorModelSnapshot?.ModelId)
            : null;

        return new BenchmarkRunPricing(liveCandidate, liveAssessor, liveVerifier, liveSecondOpinion, IsSnapshot: false, CoAssessor: liveCoAssessor);
    }

    /// <summary>
    /// Flat-rate costing. Ignores any long-context card and any service-tier multiplier — see the
    /// per-call overload, and <see cref="EstimateSingleRequestCost"/> for one prospective request.
    /// </summary>
    public static decimal ComputeCost(
        ModelPricing pricing,
        long inputTokens, long outputTokens,
        long cacheReadTokens = 0, long cacheCreationTokens = 0)
        => ComputeCostParts(pricing, inputTokens, outputTokens, cacheReadTokens, cacheCreationTokens).Total;

    /// <summary>
    /// The four buckets behind <see cref="ComputeCost(ModelPricing, long, long, long, long)"/>, flat-rate
    /// and unscaled. The single place any rate card is multiplied by a token count, so every costing
    /// surface — total or itemised — derives from this arithmetic and no other.
    /// </summary>
    private static ModelCostBreakdown ComputeCostParts(
        ModelPricing pricing,
        long inputTokens, long outputTokens,
        long cacheReadTokens, long cacheCreationTokens)
    {
        if (pricing == null) return default;

        // inputTokens is uncached input tokens
        decimal uncachedInput = (inputTokens / 1_000_000m) * pricing.InputPerMillion;
        decimal output = (outputTokens / 1_000_000m) * pricing.OutputPerMillion;

        decimal cacheRead = 0m;
        if (cacheReadTokens > 0)
        {
            decimal cacheReadRate = pricing.CachedInputPerMillion ?? pricing.InputPerMillion;
            cacheRead = (cacheReadTokens / 1_000_000m) * cacheReadRate;
        }

        decimal cacheWrite = 0m;
        if (cacheCreationTokens > 0)
        {
            decimal cacheWriteRate = pricing.CacheWritePerMillion ?? pricing.InputPerMillion;
            cacheWrite = (cacheCreationTokens / 1_000_000m) * cacheWriteRate;
        }

        return new ModelCostBreakdown(uncachedInput, cacheRead, cacheWrite, output, 0m);
    }

    /// <summary>
    /// Costs one turn from its individual model calls, so a long-context card is applied per request,
    /// which is how every provider that publishes one bills it, and then scaled by the served service
    /// tier, which is a property of the turn. The schedule has already been applied: the ModelPricing
    /// handed in is the card in force today.
    ///
    /// Prefer this over the aggregate overload wherever per-call usage survives. Passing a turn's summed
    /// tokens to the aggregate overload is correct only for a flat-rate model: with a long-context card
    /// it would surcharge the whole turn whenever the sum crossed the threshold, and an agentic turn's
    /// sum crosses it routinely while no single request does. Run 13's Q18 reported 847,245 input tokens
    /// across ~30 calls against a 272,000 threshold — not one of them was a long-context request.
    ///
    /// Each call is split into the four disjoint buckets the four-argument overload bills: base input,
    /// output, cache reads and cache writes. Base input is <see cref="TokenUsageReport.BillableUncachedInputTokens"/>,
    /// not <see cref="TokenUsageReport.UncachedInputTokens"/>, because the latter still contains the
    /// cache-creation tokens that the cache-write rate already covers.
    /// </summary>
    public static decimal ComputeCost(
        ModelPricing pricing,
        IReadOnlyList<TokenUsageReport> calls,
        string? actualServiceTier = null,
        string? requestedServiceTier = null)
    {
        if (pricing == null || calls == null || calls.Count == 0) return 0m;

        decimal tierMultiplier =
            ResolveServiceTierMultiplier(pricing, actualServiceTier, requestedServiceTier);

        decimal total = 0m;
        foreach (var call in calls)
        {
            bool longContext = pricing.LongContext != null
                && call.TotalPromptTokens > pricing.LongContext.ThresholdInputTokens;

            // The surcharge applies to the full request — input, cached input, cache writes and output
            // alike — not only to the tokens above the threshold. A null CacheWritePerMillion on the
            // long-context card falls back to the base rate, which is what a provider page that does not
            // mention cache writes is saying; with no write rate on either card, the long-context input
            // rate applies.
            var card = longContext
                ? pricing with
                  {
                      InputPerMillion = pricing.LongContext!.InputPerMillion,
                      OutputPerMillion = pricing.LongContext.OutputPerMillion,
                      CachedInputPerMillion =
                          pricing.LongContext.CachedInputPerMillion ?? pricing.CachedInputPerMillion,
                      CacheWritePerMillion =
                          pricing.LongContext.CacheWritePerMillion ?? pricing.CacheWritePerMillion
                  }
                : pricing;

            total += ComputeCost(
                card, call.BillableUncachedInputTokens, call.OutputTokens,
                call.CacheReadTokens, call.CacheCreationTokens);
        }

        // Multiplicative composition is what the providers document: Anthropic states fast-mode pricing
        // "stacks with other pricing modifiers", and OpenAI's gpt-5.4 page applies the long-context
        // surcharge "for standard, batch, and flex" — i.e. within whichever tier is in force.
        return total * tierMultiplier;
    }

    /// <summary>
    /// Costs one agent run: per call when the provider reported per-call usage, otherwise flat-rate from
    /// the run's aggregates. <paramref name="uncachedInputTokens"/> still contains the cache writes, as
    /// <see cref="Agents.AgentRunResult.UncachedInputTokens"/> does.
    /// </summary>
    public static decimal ComputeRunCost(
        ModelPricing pricing,
        IReadOnlyList<TokenUsageReport> calls,
        string? actualServiceTier, string? requestedServiceTier,
        int uncachedInputTokens, int outputTokens,
        long cacheReadTokens, long cacheCreationTokens)
    {
        // Per-call costing wherever the provider reported usage: a long-context rate card is keyed on a
        // single request's prompt size, and a turn's summed tokens cross any threshold routinely while
        // no individual call comes close. The aggregate overload remains the fallback for a turn whose
        // provider reported no per-call usage, and is flat-rate by definition.
        return calls.Count > 0
            ? ComputeCost(pricing, calls, actualServiceTier, requestedServiceTier)
            // Cache writes are billed at the write rate by the same call, so they are excluded
            // from the base-input figure handed to it.
            : ComputeCost(
                pricing,
                Math.Max(0, uncachedInputTokens - (int)cacheCreationTokens),
                outputTokens, cacheReadTokens, cacheCreationTokens);
    }

    /// <summary>
    /// Estimates one prospective request with no cache reads or writes, priced through the per-call
    /// overload so a prompt over the card's long-context threshold is estimated at that card. Token
    /// counts beyond <see cref="int.MaxValue"/> are clamped.
    /// </summary>
    public static decimal EstimateSingleRequestCost(ModelPricing pricing, long promptTokens, long outputTokens)
    {
        if (pricing == null) return 0m;

        int prompt = (int)Math.Clamp(promptTokens, 0, int.MaxValue);
        var call = new TokenUsageReport
        {
            TotalPromptTokens = prompt,
            UncachedInputTokens = prompt,
            OutputTokens = (int)Math.Clamp(outputTokens, 0, int.MaxValue)
        };
        return ComputeCost(pricing, new[] { call });
    }

    /// <summary>
    /// The portion of a turn's tokens that came from model calls large enough to bill at the long-context
    /// rate. Not additional tokens — a subset of the same ones, which is what makes the split at costing
    /// time a partition rather than a double count. All zero for a flat-rate model, so a caller may store
    /// the result unconditionally.
    /// </summary>
    public static LongContextTokenBuckets ComputeLongContextBuckets(
        ModelPricing? pricing, IReadOnlyList<TokenUsageReport>? calls)
    {
        if (pricing?.LongContext == null || calls == null || calls.Count == 0)
        {
            return default;
        }

        int threshold = pricing.LongContext.ThresholdInputTokens;
        int input = 0, output = 0, cacheRead = 0, cacheCreation = 0, callCount = 0;
        foreach (var call in calls)
        {
            if (call.TotalPromptTokens <= threshold) continue;
            callCount++;
            input += call.TotalPromptTokens;
            output += call.OutputTokens;
            cacheRead += call.CacheReadTokens;
            cacheCreation += call.CacheCreationTokens;
        }

        return new LongContextTokenBuckets(input, output, cacheRead, cacheCreation, callCount);
    }

    /// <summary>
    /// Costs a benchmark role from stored run totals, charging the long-context portion at its own card and
    /// the remainder at the base card, then scaling by the served service tier.
    ///
    /// <paramref name="totalPromptTokens"/> and <paramref name="longContextPromptTokens"/> are <b>total</b>
    /// prompt tokens including both cache reads and cache writes — the shape BenchmarkRun stores — not the
    /// uncached figure the four-argument overload takes. The long-context figures are a subset of the
    /// totals, so subtracting them leaves the standard portion.
    ///
    /// Each portion is then partitioned into the four disjoint buckets the four-argument overload bills:
    /// both the cache reads and the cache writes come off the prompt total, leaving only the tokens billed
    /// at the base input rate, because cache reads and cache writes each carry their own rate.
    ///
    /// With no long-context tokens recorded this is exactly the flat-rate result, which is what every run
    /// predating tiered pricing must still produce.
    /// </summary>
    public static decimal ComputeCostFromTotals(
        ModelPricing pricing,
        long totalPromptTokens, long totalOutputTokens,
        long cacheReadTokens, long cacheCreationTokens,
        long longContextPromptTokens = 0, long longContextOutputTokens = 0,
        long longContextCacheReadTokens = 0, long longContextCacheCreationTokens = 0,
        string? actualServiceTier = null, string? requestedServiceTier = null)
        => ComputeCostBreakdownFromTotals(
            pricing, totalPromptTokens, totalOutputTokens, cacheReadTokens, cacheCreationTokens,
            longContextPromptTokens, longContextOutputTokens,
            longContextCacheReadTokens, longContextCacheCreationTokens,
            actualServiceTier, requestedServiceTier).Total;

    /// <summary>
    /// The bucket breakdown behind <see cref="ComputeCostFromTotals"/>, on the same arguments and with
    /// the same semantics. The long-context split and the service-tier multiplier are applied to every
    /// part, so a caller itemising the buckets gets figures that sum to the total the run is reported
    /// at rather than a flat-rate approximation of it.
    ///
    /// <para>A consumer must never rebuild these parts from a <see cref="ModelPricing"/> card and a
    /// token count: doing so drops the long-context card and the tier multiplier, and drops the
    /// distinction between a stored <c>Total*InputTokens</c> column — a prompt total that already
    /// contains the cache reads and cache writes beside it — and the uncached figure the flat overload
    /// takes.</para>
    /// </summary>
    public static ModelCostBreakdown ComputeCostBreakdownFromTotals(
        ModelPricing pricing,
        long totalPromptTokens, long totalOutputTokens,
        long cacheReadTokens, long cacheCreationTokens,
        long longContextPromptTokens = 0, long longContextOutputTokens = 0,
        long longContextCacheReadTokens = 0, long longContextCacheCreationTokens = 0,
        string? actualServiceTier = null, string? requestedServiceTier = null)
    {
        if (pricing == null) return default;

        decimal tierMultiplier =
            ResolveServiceTierMultiplier(pricing, actualServiceTier, requestedServiceTier);

        long lcPrompt = Math.Clamp(longContextPromptTokens, 0, totalPromptTokens);
        long lcCacheRead = Math.Clamp(longContextCacheReadTokens, 0, cacheReadTokens);
        long lcOutput = Math.Clamp(longContextOutputTokens, 0, totalOutputTokens);
        long lcCacheCreation = Math.Clamp(longContextCacheCreationTokens, 0, cacheCreationTokens);

        long stdPrompt = totalPromptTokens - lcPrompt;
        long stdCacheRead = cacheReadTokens - lcCacheRead;
        long stdOutput = totalOutputTokens - lcOutput;
        long stdCacheCreation = cacheCreationTokens - lcCacheCreation;

        var standard = ComputeCostParts(
            pricing,
            Math.Max(0, stdPrompt - stdCacheRead - stdCacheCreation), stdOutput, stdCacheRead, stdCacheCreation);

        var longContext = default(ModelCostBreakdown);
        if (lcPrompt > 0 && pricing.LongContext != null)
        {
            var card = pricing with
            {
                InputPerMillion = pricing.LongContext.InputPerMillion,
                OutputPerMillion = pricing.LongContext.OutputPerMillion,
                CachedInputPerMillion =
                    pricing.LongContext.CachedInputPerMillion ?? pricing.CachedInputPerMillion,
                CacheWritePerMillion =
                    pricing.LongContext.CacheWritePerMillion ?? pricing.CacheWritePerMillion
            };

            longContext = ComputeCostParts(
                card,
                Math.Max(0, lcPrompt - lcCacheRead - lcCacheCreation), lcOutput, lcCacheRead, lcCacheCreation);
        }

        // The long-context portion is carried as its own figure and is a subset of the four buckets, not
        // an addition to them, so it is set after the sum rather than accumulated into it.
        var combined = standard + longContext;
        return (combined with { LongContextPortion = longContext.Total }).Scale(tierMultiplier);
    }

    /// <summary>
    /// Whether a role spent anything billable. Cache reads and cache writes count: a role whose
    /// prompt was served entirely from cache reports no uncached input tokens and still costs money.
    /// </summary>
    public static bool RoleHasTokens(
        long inputTokens, long outputTokens, long cacheReadTokens = 0, long cacheCreationTokens = 0)
        => inputTokens > 0 || outputTokens > 0 || cacheReadTokens > 0 || cacheCreationTokens > 0;

    /// <summary>
    /// The service tier the provider served for this run's claim verifications — the most common
    /// non-null <see cref="BenchmarkRunAnswer.ClaimVerificationServiceTierUsed"/>, resolved as
    /// <see cref="Benchmarking.BenchmarkRunFinalizer.ResolveServedServiceTier"/> resolves the
    /// candidate's. Null when no answer recorded one.
    /// </summary>
    public static string? ResolveServedClaimVerifierServiceTier(IEnumerable<BenchmarkRunAnswer>? answers)
        => answers?
            .Select(a => a.ClaimVerificationServiceTierUsed)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .GroupBy(t => t!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

    /// <summary>
    /// The service tier the claim verifier's cost is scaled by: the served tier when the answers
    /// recorded one, else the tier its model snapshot requested; null when neither is set.
    /// </summary>
    public static string? ClaimVerifierCostServiceTier(BenchmarkRun run)
        => run == null
            ? null
            : ResolveServedClaimVerifierServiceTier(run.Answers) ?? run.ClaimVerifierModelSnapshot?.ServiceTier;

    /// <summary>
    /// The one costing of a benchmark run: five roles, their grading subtotal and their total, from
    /// the run's stored totals and the price cards resolved for it. Every surface that reports a run's
    /// cost — the run detail, the history list, the series estimate, the group analysis and the
    /// report — calls this, so none of them can hold a second copy of the arithmetic.
    ///
    /// <para>The candidate is costed from totals with its long-context subsets and the service tier the
    /// provider actually served, because its per-call evidence was bucketed at answer time and
    /// persisted. The claim verifier, whose tool loop can push single calls past a threshold, is
    /// bucketed the same way at verification time and costed with its subset. The other grading roles
    /// are single, tool-free calls costed flat from aggregate totals. Each grading role uses its own
    /// cache read and cache creation figures and its own service tier: the tier its model snapshot
    /// requested, and for the claim verifier the tier the provider reported serving.</para>
    ///
    /// <para>The final synthesis is priced on <see cref="BenchmarkRunPricing.Assessor"/>: it runs on the
    /// assessor's configuration, which is why <see cref="BenchmarkRunPricing"/> carries no synthesis
    /// member. It is a peer of the per-question assessments, not a component of them, and
    /// <see cref="BenchmarkRoleCosts.Assessor"/> excludes it. In a panel run member B's own
    /// synthesis is priced the same way on <see cref="BenchmarkRunPricing.CoAssessor"/>.</para>
    /// </summary>
    /// <param name="run">The run whose stored totals are costed.</param>
    /// <param name="pricing">The price cards resolved for the run's roles.</param>
    /// <param name="servedServiceTier">The tier the provider served for the candidate. Null resolves it
    /// from the run's answer rows, which a caller that did not load them must therefore pass itself.</param>
    /// <summary>
    /// The same five role costings as <see cref="ComputeRunRoleCosts"/>, each itemised into the buckets
    /// a provider bills. <see cref="ComputeRunRoleCosts"/> reads its role totals from here, so a surface
    /// printing the parts beside the totals is printing one costing rather than two.
    ///
    /// <para>The candidate and the claim verifier carry long-context subsets bucketed per call; the
    /// other grading roles are single, tool-free calls priced flat. Each role carries its own tier, as
    /// <see cref="ComputeRunRoleCosts"/> documents.</para>
    /// </summary>
    public static BenchmarkRoleCostBreakdowns ComputeRunRoleCostBreakdowns(
        BenchmarkRun run, BenchmarkRunPricing pricing, string? servedServiceTier = null)
    {
        if (run == null || pricing == null) return default;

        string? servedTier = servedServiceTier
            ?? Benchmarking.BenchmarkRunFinalizer.ResolveServedServiceTier(run.Answers);

        var candidateCard = pricing.Candidate;
        var assessorCard = pricing.Assessor;
        var secondOpinionCard = pricing.SecondOpinion;
        var verifierCard = pricing.ClaimVerifier;

        var candidate = candidateCard != null
            ? ComputeCostBreakdownFromTotals(
                candidateCard,
                run.TotalInputTokens, run.TotalOutputTokens,
                run.TotalCacheReadTokens, run.TotalCacheCreationTokens,
                run.TotalLongContextInputTokens, run.TotalLongContextOutputTokens,
                run.TotalLongContextCacheReadTokens, run.TotalLongContextCacheCreationTokens,
                actualServiceTier: servedTier,
                requestedServiceTier: run.TestedModelSnapshot.ServiceTier)
            : default;

        // Every stored Total*InputTokens column is a *total* prompt figure that already contains the
        // cache reads and cache writes beside it — the shape ComputeCostBreakdownFromTotals takes. The
        // claim verifier runs a tool loop whose single calls can cross a long-context threshold, so its
        // per-call subset is recorded and priced at that card. The other grading roles are single,
        // tool-free calls with no subset, priced flat over the four disjoint buckets. Each role is
        // scaled by its own service tier: the tier its model snapshot requested, and for the claim
        // verifier the tier the provider reported serving, which wins when present. A
        // synthesis runs on its member's configuration and takes that member's tier. With no tier, or
        // a card without multipliers, the multiplier is 1.
        string? assessorTier = run.AssessorModelSnapshot?.ServiceTier;
        string? coAssessorTier = run.CoAssessorModelSnapshot?.ServiceTier;

        var assessor = assessorCard != null && RoleHasTokens(
                run.TotalAssessmentInputTokens, run.TotalAssessmentOutputTokens,
                run.TotalAssessmentCacheReadTokens, run.TotalAssessmentCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                assessorCard,
                run.TotalAssessmentInputTokens, run.TotalAssessmentOutputTokens,
                run.TotalAssessmentCacheReadTokens, run.TotalAssessmentCacheCreationTokens,
                requestedServiceTier: assessorTier)
            : default;

        var secondOpinion = secondOpinionCard != null && RoleHasTokens(
                run.TotalSecondOpinionInputTokens, run.TotalSecondOpinionOutputTokens,
                run.TotalSecondOpinionCacheReadTokens, run.TotalSecondOpinionCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                secondOpinionCard,
                run.TotalSecondOpinionInputTokens, run.TotalSecondOpinionOutputTokens,
                run.TotalSecondOpinionCacheReadTokens, run.TotalSecondOpinionCacheCreationTokens,
                requestedServiceTier: run.SecondOpinionAssessorModelSnapshot?.ServiceTier)
            : default;

        var claimVerifier = verifierCard != null && RoleHasTokens(
                run.TotalClaimVerificationInputTokens, run.TotalClaimVerificationOutputTokens,
                run.TotalClaimVerificationCacheReadTokens, run.TotalClaimVerificationCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                verifierCard,
                run.TotalClaimVerificationInputTokens, run.TotalClaimVerificationOutputTokens,
                run.TotalClaimVerificationCacheReadTokens, run.TotalClaimVerificationCacheCreationTokens,
                run.TotalClaimVerificationLongContextInputTokens, run.TotalClaimVerificationLongContextOutputTokens,
                run.TotalClaimVerificationLongContextCacheReadTokens,
                run.TotalClaimVerificationLongContextCacheCreationTokens,
                actualServiceTier: ResolveServedClaimVerifierServiceTier(run.Answers),
                requestedServiceTier: run.ClaimVerifierModelSnapshot?.ServiceTier)
            : default;

        var synthesis = assessorCard != null && RoleHasTokens(
                run.TotalSynthesisInputTokens, run.TotalSynthesisOutputTokens,
                run.TotalSynthesisCacheReadTokens, run.TotalSynthesisCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                assessorCard,
                run.TotalSynthesisInputTokens, run.TotalSynthesisOutputTokens,
                run.TotalSynthesisCacheReadTokens, run.TotalSynthesisCacheCreationTokens,
                requestedServiceTier: assessorTier)
            : default;

        // Panel member B and its own synthesis, both on the co-assessor's card. Zero token totals
        // on a single-assessor run leave both at default.
        var coAssessorCard = pricing.CoAssessor;

        var coAssessor = coAssessorCard != null && RoleHasTokens(
                run.TotalCoAssessmentInputTokens, run.TotalCoAssessmentOutputTokens,
                run.TotalCoAssessmentCacheReadTokens, run.TotalCoAssessmentCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                coAssessorCard,
                run.TotalCoAssessmentInputTokens, run.TotalCoAssessmentOutputTokens,
                run.TotalCoAssessmentCacheReadTokens, run.TotalCoAssessmentCacheCreationTokens,
                requestedServiceTier: coAssessorTier)
            : default;

        var coSynthesis = coAssessorCard != null && RoleHasTokens(
                run.TotalCoSynthesisInputTokens, run.TotalCoSynthesisOutputTokens,
                run.TotalCoSynthesisCacheReadTokens, run.TotalCoSynthesisCacheCreationTokens)
            ? ComputeCostBreakdownFromTotals(
                coAssessorCard,
                run.TotalCoSynthesisInputTokens, run.TotalCoSynthesisOutputTokens,
                run.TotalCoSynthesisCacheReadTokens, run.TotalCoSynthesisCacheCreationTokens,
                requestedServiceTier: coAssessorTier)
            : default;

        return new BenchmarkRoleCostBreakdowns(
            candidate, assessor, secondOpinion, claimVerifier, synthesis, coAssessor, coSynthesis);
    }

    public static BenchmarkRoleCosts ComputeRunRoleCosts(
        BenchmarkRun run, BenchmarkRunPricing pricing, string? servedServiceTier = null)
    {
        if (run == null || pricing == null)
        {
            return new BenchmarkRoleCosts(0m, 0m, 0m, 0m, 0m, 0m, 0m, true, string.Empty);
        }

        string? servedTier = servedServiceTier
            ?? Benchmarking.BenchmarkRunFinalizer.ResolveServedServiceTier(run.Answers);

        var candidateCard = pricing.Candidate;
        var assessorCard = pricing.Assessor;
        var secondOpinionCard = pricing.SecondOpinion;
        var verifierCard = pricing.ClaimVerifier;

        bool hasAssessor = RoleHasTokens(
            run.TotalAssessmentInputTokens, run.TotalAssessmentOutputTokens,
            run.TotalAssessmentCacheReadTokens, run.TotalAssessmentCacheCreationTokens);
        bool hasSecondOpinion = RoleHasTokens(
            run.TotalSecondOpinionInputTokens, run.TotalSecondOpinionOutputTokens,
            run.TotalSecondOpinionCacheReadTokens, run.TotalSecondOpinionCacheCreationTokens);
        bool hasVerifier = RoleHasTokens(
            run.TotalClaimVerificationInputTokens, run.TotalClaimVerificationOutputTokens,
            run.TotalClaimVerificationCacheReadTokens, run.TotalClaimVerificationCacheCreationTokens);
        bool hasSynthesis = RoleHasTokens(
            run.TotalSynthesisInputTokens, run.TotalSynthesisOutputTokens,
            run.TotalSynthesisCacheReadTokens, run.TotalSynthesisCacheCreationTokens);

        var coAssessorCard = pricing.CoAssessor;
        bool hasCoAssessor = RoleHasTokens(
            run.TotalCoAssessmentInputTokens, run.TotalCoAssessmentOutputTokens,
            run.TotalCoAssessmentCacheReadTokens, run.TotalCoAssessmentCacheCreationTokens);
        bool hasCoSynthesis = RoleHasTokens(
            run.TotalCoSynthesisInputTokens, run.TotalCoSynthesisOutputTokens,
            run.TotalCoSynthesisCacheReadTokens, run.TotalCoSynthesisCacheCreationTokens);

        var breakdowns = ComputeRunRoleCostBreakdowns(run, pricing, servedTier);

        decimal candidate = breakdowns.Candidate.Total;
        decimal assessor = breakdowns.Assessor.Total;
        decimal secondOpinion = breakdowns.SecondOpinion.Total;
        decimal claimVerifier = breakdowns.ClaimVerifier.Total;
        decimal synthesis = breakdowns.Synthesis.Total;
        decimal coAssessor = breakdowns.CoAssessor.Total;
        decimal coSynthesis = breakdowns.CoSynthesis.Total;

        decimal grading = assessor + secondOpinion + claimVerifier + synthesis + coAssessor + coSynthesis;

        // The candidate's card is required whatever its token counts: a run whose model under test
        // cannot be priced has no total worth printing.
        bool incomplete = candidateCard == null
            || (hasAssessor && assessorCard == null)
            || (hasSecondOpinion && secondOpinionCard == null)
            || (hasVerifier && verifierCard == null)
            || (hasSynthesis && assessorCard == null)
            || (hasCoAssessor && coAssessorCard == null)
            || (hasCoSynthesis && coAssessorCard == null);

        var sources = new List<ModelPricingSource>(5);
        if (candidateCard != null) sources.Add(candidateCard.Source);
        if ((hasAssessor || hasSynthesis) && assessorCard != null) sources.Add(assessorCard.Source);
        if (hasSecondOpinion && secondOpinionCard != null) sources.Add(secondOpinionCard.Source);
        if (hasVerifier && verifierCard != null) sources.Add(verifierCard.Source);
        if ((hasCoAssessor || hasCoSynthesis) && coAssessorCard != null) sources.Add(coAssessorCard.Source);

        string source = string.Empty;
        if (sources.Count > 0)
        {
            if (sources.All(s => s == ModelPricingSource.Custom)) source = "custom";
            else if (sources.All(s => s == ModelPricingSource.Catalog)) source = "catalog";
            else source = "mixed";
        }

        return new BenchmarkRoleCosts(
            candidate, assessor, secondOpinion, claimVerifier, synthesis, grading,
            incomplete ? 0m : candidate + grading,
            incomplete, source, coAssessor, coSynthesis);
    }
}

/// <summary>
/// The subset of a turn's tokens billed at a model's long-context rate, plus how many calls produced it.
/// All zero for a flat-rate model.
/// </summary>
public readonly record struct LongContextTokenBuckets(
    int InputTokens,
    int OutputTokens,
    int CacheReadTokens,
    int CacheCreationTokens,
    int CallCount);
