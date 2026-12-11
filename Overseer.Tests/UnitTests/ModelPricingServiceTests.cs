namespace Overseer.Tests.UnitTests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MobileGnollHackLogger.Data;
using Overseer.Services;
using Overseer.Services.Providers;
using Xunit;

public class ModelPricingServiceTests
{
    private readonly ModelMetadataService _metadataService = new();

    // Catalog price pins resolve on a fixed date, so a schedule added to the catalog later cannot move them.
    private static readonly DateOnly PinDate = new(2026, 10, 14);

    private ApplicationDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    [Fact]
    public void ResolveDefault_ExactModelId_ReturnsCatalogPricingWithMetadata()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var result = service.ResolveDefault("OpenAI", "gpt-5.6-sol", PinDate);

        Assert.NotNull(result);
        Assert.Equal(4.00m, result.InputPerMillion);
        Assert.Equal(20.00m, result.OutputPerMillion);
        Assert.Equal(0.40m, result.CachedInputPerMillion);
        Assert.Equal(5.00m, result.CacheWritePerMillion);
        Assert.Equal(ModelPricingSource.Catalog, result.Source);
        Assert.Equal("2026-11-17", result.AsOf);
    }

    [Fact]
    public void ResolveDefault_VersionedSuffix_ResolvesCatalogPricing()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var day = new DateOnly(2026, 12, 31);
        var baseCard = service.ResolveDefault("Google", "gemini-3.8-flash", day);
        var result = service.ResolveDefault("Google", "gemini-3.8-flash-001", day);

        Assert.NotNull(baseCard);
        Assert.NotNull(result);
        Assert.Equal(baseCard.InputPerMillion, result.InputPerMillion);
        Assert.Equal(baseCard.OutputPerMillion, result.OutputPerMillion);
        Assert.Equal(baseCard.Source, result.Source);
    }

    [Fact]
    public void ResolveDefault_UnknownModel_ReturnsNull()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var result = service.ResolveDefault("OpenAI", "unknown-future-model");

        Assert.Null(result);
    }

    [Fact]
    public void Resolve_SystemConfig_CustomOverrideWinsOverCatalog()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var config = new SystemAiApiConfiguration
        {
            Provider = "OpenAI",
            ModelId = "gpt-5.6",
            PricingMode = "custom",
            InputPricePerMillion = 5.0m,
            OutputPricePerMillion = 15.0m,
            CachedInputPricePerMillion = 1.0m
        };

        var result = service.Resolve(config);

        Assert.NotNull(result);
        Assert.Equal(ModelPricingSource.Custom, result.Source);
        Assert.Equal(5.0m, result.InputPerMillion);
        Assert.Equal(15.0m, result.OutputPerMillion);
        Assert.Equal(1.0m, result.CachedInputPerMillion);
    }

    [Fact]
    public void Resolve_SystemConfig_HalfFilledCustom_FallsBackToCatalog()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(
            new FixedPricingMetadataService(new ModelCatalogPricing { InputPerMillion = 4.00m, OutputPerMillion = 20.00m }), db);

        var config = new SystemAiApiConfiguration
        {
            Provider = "OpenAI",
            ModelId = "gpt-5.6-sol",
            PricingMode = "custom",
            InputPricePerMillion = 5.0m,
            OutputPricePerMillion = null
        };

        var result = service.Resolve(config);

        Assert.NotNull(result);
        Assert.Equal(ModelPricingSource.Catalog, result.Source);
        Assert.Equal(4.00m, result.InputPerMillion);
        Assert.Equal(20.00m, result.OutputPerMillion);
    }

    [Fact]
    public void Resolve_UserAiModel_CustomOverrideWins()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var userModel = new UserAiModel
        {
            Provider = "Anthropic",
            ModelId = "claude-3-7-sonnet-20250219",
            PricingMode = "custom",
            InputPricePerMillion = 4.0m,
            OutputPricePerMillion = 18.0m
        };

        var result = service.Resolve(userModel);

        Assert.NotNull(result);
        Assert.Equal(ModelPricingSource.Custom, result.Source);
        Assert.Equal(4.0m, result.InputPerMillion);
        Assert.Equal(18.0m, result.OutputPerMillion);
    }

    [Fact]
    public void ComputeCost_PricesCacheReads_AndCacheCreationAtTheInputRateWhenNoWriteRate()
    {
        // Rate with cache write
        var pricingWithWrite = new ModelPricing(
            InputPerMillion: 3.0m,
            OutputPerMillion: 15.0m,
            CachedInputPerMillion: 0.30m,
            CacheWritePerMillion: 3.75m);

        decimal cost1 = ModelPricingService.ComputeCost(
            pricingWithWrite,
            inputTokens: 1_000_000,
            outputTokens: 1_000_000,
            cacheReadTokens: 1_000_000,
            cacheCreationTokens: 1_000_000);

        // 3.0 + 15.0 + 0.30 + 3.75 = 22.05
        Assert.Equal(22.05m, cost1);

        // Rate without cache write
        var pricingNoWrite = new ModelPricing(
            InputPerMillion: 3.0m,
            OutputPerMillion: 15.0m,
            CachedInputPerMillion: 0.30m,
            CacheWritePerMillion: null);

        decimal cost2 = ModelPricingService.ComputeCost(
            pricingNoWrite,
            inputTokens: 1_000_000,
            outputTokens: 1_000_000,
            cacheReadTokens: 1_000_000,
            cacheCreationTokens: 1_000_000);

        // 3.0 + 15.0 + 0.30 + 3.0 (cache writes at the input rate) = 21.30
        Assert.Equal(21.30m, cost2);
    }

    [Fact]
    public void ComputeCost_OpenAiThirtyMinuteCacheWrites_AreCostedAtTheWriteRate()
    {
        // OpenAI's worked example on the 30-minute write rate: 12,000 prompt tokens, 4,000 read from the
        // cache and 7,000 written, leaving 1,000 at the base input rate.
        var pricing = new ModelPricing(
            InputPerMillion: 1.00m,
            OutputPerMillion: 4.00m,
            CachedInputPerMillion: 0.10m,
            CacheWritePerMillion: 1.25m);
        var call = new TokenUsageReport
        {
            TotalPromptTokens = 12_000,
            CacheReadTokens = 4_000,
            CacheCreationTokens = 7_000,
            UncachedInputTokens = 8_000,
            OutputTokens = 0
        };

        decimal cost = ModelPricingService.ComputeCost(pricing, new List<TokenUsageReport> { call });

        // (1,000 x 1.00 + 4,000 x 0.10 + 7,000 x 1.25) / 1e6
        Assert.Equal(0.01015m, cost);
    }

    [Fact]
    public void ComputeCost_Gpt63Astra_CostsCacheWritesAtTheCatalogWriteRate()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);
        var pricing = service.ResolveDefault("OpenAI", "gpt-6.3-astra", new DateOnly(2026, 12, 11));
        Assert.NotNull(pricing);
        var call = new TokenUsageReport
        {
            TotalPromptTokens = 100_000,
            CacheReadTokens = 40_000,
            CacheCreationTokens = 50_000,
            UncachedInputTokens = 60_000,
            OutputTokens = 0
        };

        decimal cost = ModelPricingService.ComputeCost(pricing!, new List<TokenUsageReport> { call });

        // (10,000 x 8 + 40,000 x 0.40 + 50,000 x 10) / 1e6
        Assert.Equal(0.596m, cost);
    }

    [Fact]
    public void ComputeCost_LongContextWithNoWriteRateOnEitherCard_CostsCacheWritesAtTheLongContextInputRate()
    {
        var pricing = new ModelPricing(
            InputPerMillion: 5.00m,
            OutputPerMillion: 20.00m,
            CachedInputPerMillion: 0.50m,
            CacheWritePerMillion: null,
            LongContext: new LongContextPricing(
                ThresholdInputTokens: 272_000,
                InputPerMillion: 10.00m,
                OutputPerMillion: 30.00m));
        var call = new TokenUsageReport
        {
            TotalPromptTokens = 300_000,
            CacheReadTokens = 0,
            CacheCreationTokens = 100_000,
            UncachedInputTokens = 300_000,
            OutputTokens = 0
        };

        decimal cost = ModelPricingService.ComputeCost(pricing, new List<TokenUsageReport> { call });

        // (200,000 x 10 + 100,000 x 10) / 1e6
        Assert.Equal(3.00m, cost);
    }

    [Fact]
    public void ComputeCostFromTotals_NoWriteRate_CostsCacheCreationAtTheInputRate()
    {
        var pricing = new ModelPricing(
            InputPerMillion: 2.00m,
            OutputPerMillion: 8.00m,
            CachedInputPerMillion: 0.20m,
            CacheWritePerMillion: null);

        decimal cost = ModelPricingService.ComputeCostFromTotals(
            pricing, totalPromptTokens: 1_000_000, totalOutputTokens: 0,
            cacheReadTokens: 200_000, cacheCreationTokens: 300_000);

        // 500,000 base x 2.00 + 200,000 read x 0.20 + 300,000 written x 2.00, per 1M tokens
        Assert.Equal(1.00m + 0.04m + 0.60m, cost);
    }

    [Fact]
    public async Task ResolveForConfigurationAsync_CachesLookups()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = CreateInMemoryDb();
        var config = new SystemAiApiConfiguration
        {
            Id = 42,
            DisplayName = "Test Config",
            Provider = "OpenAI",
            ModelId = "gpt-5.6-sol",
            PricingMode = "default"
        };
        db.SystemAiApiConfigurations.Add(config);
        await db.SaveChangesAsync(ct);

        var service = new ModelPricingService(
            new FixedPricingMetadataService(new ModelCatalogPricing { InputPerMillion = 4.00m, OutputPerMillion = 20.00m }), db);

        var first = await service.ResolveForConfigurationAsync(42, null, null);
        Assert.NotNull(first);
        Assert.Equal(4.00m, first.InputPerMillion);

        // Remove from db to verify cached lookup succeeds
        db.SystemAiApiConfigurations.Remove(config);
        await db.SaveChangesAsync(ct);

        var second = await service.ResolveForConfigurationAsync(42, null, null);
        Assert.Same(first, second);
    }

    // ---------------------------------------------------------------------------------------------
    // Long-context rate cards. The threshold is a property of a single request, never of a turn's sum.
    // ---------------------------------------------------------------------------------------------

    private static ModelPricing LongContextPricingFixture() => new ModelPricing(
        InputPerMillion: 10.00m,
        OutputPerMillion: 50.00m,
        CachedInputPerMillion: 1.00m,
        CacheWritePerMillion: 12.50m,
        LongContext: new LongContextPricing(
            ThresholdInputTokens: 272_000,
            InputPerMillion: 20.00m,
            OutputPerMillion: 75.00m,
            CachedInputPerMillion: 2.00m,
            CacheWritePerMillion: 25.00m));

    private static TokenUsageReport Call(int promptTokens, int outputTokens = 0, int cacheRead = 0, int cacheCreation = 0) =>
        new TokenUsageReport
        {
            TotalPromptTokens = promptTokens,
            CacheReadTokens = cacheRead,
            CacheCreationTokens = cacheCreation,
            UncachedInputTokens = promptTokens - cacheRead,
            OutputTokens = outputTokens
        };

    [Fact]
    public void ComputeCost_ThirtySmallCalls_AreNotSurcharged_EvenThoughTheirSumExceedsTheThreshold()
    {
        // R2, the regression this whole overload exists for. Thirty calls of 100,000 prompt tokens sum to
        // 3,000,000 against a 272,000 threshold; not one of them is a long-context request. Costing the sum
        // would surcharge nearly every agentic turn Overseer makes, by about 2x.
        var pricing = LongContextPricingFixture();
        var calls = Enumerable.Range(0, 30).Select(_ => Call(100_000, outputTokens: 1_000)).ToList();

        decimal tiered = ModelPricingService.ComputeCost(pricing, calls);
        decimal flat = ModelPricingService.ComputeCost(pricing, 3_000_000, 30_000);

        Assert.Equal(flat, tiered);
        Assert.Equal((3_000_000 / 1_000_000m * 10.00m) + (30_000 / 1_000_000m * 50.00m), tiered);
    }

    [Fact]
    public void ComputeCost_SingleLongCall_ChargesAllFourComponentsAtTheLongContextCard()
    {
        var pricing = LongContextPricingFixture();
        var calls = new List<TokenUsageReport>
        {
            Call(300_000, outputTokens: 10_000, cacheRead: 100_000, cacheCreation: 50_000)
        };

        decimal cost = ModelPricingService.ComputeCost(pricing, calls);

        // The four buckets partition the 300,000-token prompt: base in 150,000 @ 20.00 (the prompt less the
        // 100,000 read from cache and the 50,000 written to it); out 10,000 @ 75.00; cache read 100,000 @
        // 2.00; cache write 50,000 @ 25.00.
        decimal expected = (150_000 / 1_000_000m * 20.00m)
            + (10_000 / 1_000_000m * 75.00m)
            + (100_000 / 1_000_000m * 2.00m)
            + (50_000 / 1_000_000m * 25.00m);
        Assert.Equal(expected, cost);
    }

    [Fact]
    public void ComputeCost_MixedTurn_ChargesOnlyTheLargeCallAtTheLongContextCard()
    {
        var pricing = LongContextPricingFixture();
        var calls = new List<TokenUsageReport>
        {
            Call(50_000, outputTokens: 1_000),
            Call(60_000, outputTokens: 2_000),
            Call(300_000, outputTokens: 4_000)
        };

        decimal cost = ModelPricingService.ComputeCost(pricing, calls);

        decimal expected =
            (50_000 / 1_000_000m * 10.00m) + (1_000 / 1_000_000m * 50.00m)
            + (60_000 / 1_000_000m * 10.00m) + (2_000 / 1_000_000m * 50.00m)
            + (300_000 / 1_000_000m * 20.00m) + (4_000 / 1_000_000m * 75.00m);
        Assert.Equal(expected, cost);
    }

    [Fact]
    public void ComputeCost_ThresholdBoundary_IsExclusive()
    {
        var pricing = LongContextPricingFixture();

        decimal atThreshold = ModelPricingService.ComputeCost(
            pricing, new List<TokenUsageReport> { Call(272_000) });
        decimal oneOver = ModelPricingService.ComputeCost(
            pricing, new List<TokenUsageReport> { Call(272_001) });

        Assert.Equal(272_000 / 1_000_000m * 10.00m, atThreshold);
        Assert.Equal(272_001 / 1_000_000m * 20.00m, oneOver);
    }

    [Fact]
    public void ComputeCost_LongContextCardWithoutACacheWriteRate_FallsBackToTheBaseRate()
    {
        // A provider page that says only "2x input and 1.5x output" is not saying cache writes double, so
        // the base rate is the conservative reading rather than a guessed multiplier.
        var pricing = new ModelPricing(
            InputPerMillion: 10.00m,
            OutputPerMillion: 50.00m,
            CachedInputPerMillion: 1.00m,
            CacheWritePerMillion: 12.50m,
            LongContext: new LongContextPricing(272_000, 20.00m, 75.00m, CachedInputPerMillion: 2.00m));

        decimal cost = ModelPricingService.ComputeCost(
            pricing, new List<TokenUsageReport> { Call(300_000, cacheCreation: 100_000) });

        // Base in 200,000 @ 20.00 (the 300,000-token prompt less the 100,000 written to cache), cache write
        // 100,000 @ the base card's 12.50.
        decimal expected = (200_000 / 1_000_000m * 20.00m) + (100_000 / 1_000_000m * 12.50m);
        Assert.Equal(expected, cost);
    }

    // ---------------------------------------------------------------------------------------------
    // Service tiers. A scalar on all four rates, keyed on the tier the provider actually served.
    // ---------------------------------------------------------------------------------------------

    private static ModelPricing TieredPricingFixture() => new ModelPricing(
        InputPerMillion: 10.00m,
        OutputPerMillion: 50.00m,
        ServiceTierMultipliers: new Dictionary<string, decimal>
        {
            ["flex"] = 0.5m,
            ["priority"] = 2.0m
        });

    [Fact]
    public void ComputeCost_ServiceTier_ScalesTheWholeTurn()
    {
        var pricing = TieredPricingFixture();
        var calls = new List<TokenUsageReport> { Call(1_000_000, outputTokens: 1_000_000) };

        decimal standard = ModelPricingService.ComputeCost(pricing, calls);
        decimal flex = ModelPricingService.ComputeCost(pricing, calls, actualServiceTier: "flex");
        decimal priority = ModelPricingService.ComputeCost(pricing, calls, actualServiceTier: "priority");

        Assert.Equal(60.00m, standard);
        Assert.Equal(30.00m, flex);
        Assert.Equal(120.00m, priority);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("default")]
    [InlineData("standard")]
    [InlineData("some-tier-nobody-declared")]
    public void ResolveServiceTierMultiplier_UnknownOrUnlistedTier_IsExactlyOne(string? tier)
    {
        // Never zero: an unlisted tier means "no multiplier published", not "free".
        Assert.Equal(1.0m, ModelPricingService.ResolveServiceTierMultiplier(TieredPricingFixture(), tier, null));
    }

    [Fact]
    public void ResolveServiceTierMultiplier_ServedTierBeatsRequestedTier()
    {
        // R3. OpenAI requests "auto"/"fast" and serves "default"/"priority"; a priority request that was
        // served as default must be billed as default.
        var pricing = TieredPricingFixture();

        Assert.Equal(1.0m, ModelPricingService.ResolveServiceTierMultiplier(pricing, "default", "priority"));
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(pricing, "priority", "default"));
        // A served tier the catalog does not list is 1.0x and must not fall through to the requested one:
        // "default" is exactly such a tier, and falling through is the R3 defect.
        Assert.Equal(1.0m, ModelPricingService.ResolveServiceTierMultiplier(pricing, "standard", "flex"));
        // Falls back to the requested tier only when the provider reported none at all.
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(pricing, null, "priority"));
    }

    [Fact]
    public void ResolveServiceTierMultiplier_NormalizesThePrefixedForm()
    {
        var pricing = TieredPricingFixture();
        Assert.Equal(0.5m, ModelPricingService.ResolveServiceTierMultiplier(pricing, "SERVICE_TIER_FLEX", null));
    }

    [Fact]
    public void ComputeCost_LongContextAndServiceTier_ComposeMultiplicatively()
    {
        var pricing = LongContextPricingFixture() with
        {
            ServiceTierMultipliers = new Dictionary<string, decimal> { ["priority"] = 2.0m }
        };

        decimal cost = ModelPricingService.ComputeCost(
            pricing, new List<TokenUsageReport> { Call(300_000) }, actualServiceTier: "priority");

        Assert.Equal(300_000 / 1_000_000m * 20.00m * 2.0m, cost);
    }

    [Fact]
    public void ShippedCatalogs_DeclareOnlyTierKeysThatNormalizeToThemselves()
    {
        // R4: a mistyped tier key produces no error, just quiet 1.0x mispricing. Every key the shipped
        // catalogs declare must be reachable through the normalization the provider readers apply.
        var providers = new[] { "OpenAI", "Anthropic", "Google" };
        int checkedKeys = 0;

        foreach (var provider in providers)
        {
            foreach (var entry in _metadataService.GetCatalogEntries(provider))
            {
                var multipliers = entry.Pricing?.ServiceTierMultipliers;
                if (multipliers == null) continue;

                foreach (var key in multipliers.Keys)
                {
                    Assert.Equal(key, ProviderHelper.NormalizeServiceTier(key));
                    checkedKeys++;
                }
            }
        }

        Assert.True(checkedKeys > 0, "No service-tier multipliers were found in the shipped catalogs.");
    }

    [Fact]
    public void ShippedCatalogs_EveryScheduledChange_ParsesAndTakesEffectOnItsDate()
    {
        // A mistyped effectiveFrom produces no error, just the base card left in force. Holds for any
        // number of schedules, none included.
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        foreach (var provider in new[] { "OpenAI", "Anthropic", "Google" })
        {
            foreach (var entry in _metadataService.GetCatalogEntries(provider))
            {
                var raw = entry.Pricing?.ScheduledChange;
                if (raw == null) continue;

                var scheduled = ModelPricingService.ParseScheduled(raw);
                Assert.True(scheduled != null, $"{provider} {entry.Prefixes[0]}: effectiveFrom '{raw.EffectiveFrom}' does not parse.");

                var before = service.ResolveDefault(provider, entry.Prefixes[0], scheduled.EffectiveFrom.AddDays(-1));
                Assert.NotNull(before);
                Assert.Equal(entry.Pricing!.InputPerMillion, before.InputPerMillion);
                Assert.Equal(entry.Pricing.OutputPerMillion, before.OutputPerMillion);
                Assert.Equal(entry.Pricing.CacheWritePerMillion, before.CacheWritePerMillion);
                Assert.False(before.ScheduleElapsed);

                var onDate = service.ResolveDefault(provider, entry.Prefixes[0], scheduled.EffectiveFrom);
                Assert.NotNull(onDate);
                // A schedule that names no rates leaves the base rates in force.
                Assert.Equal(scheduled.InputPerMillion ?? entry.Pricing.InputPerMillion, onDate.InputPerMillion);
                Assert.Equal(scheduled.OutputPerMillion ?? entry.Pricing.OutputPerMillion, onDate.OutputPerMillion);
                Assert.Equal(scheduled.CacheWritePerMillion ?? entry.Pricing.CacheWritePerMillion, onDate.CacheWritePerMillion);
                Assert.True(onDate.ScheduleElapsed);

                foreach (var (key, value) in scheduled.ServiceTierMultipliers ?? new Dictionary<string, decimal>())
                {
                    Assert.Equal(value, ModelPricingService.ResolveServiceTierMultiplier(onDate, key, null));

                    decimal baseValue = entry.Pricing.ServiceTierMultipliers != null
                        && entry.Pricing.ServiceTierMultipliers.TryGetValue(key, out var b) ? b : 1.0m;
                    Assert.Equal(baseValue, ModelPricingService.ResolveServiceTierMultiplier(before, key, null));
                }

                var baseLongContext = ModelPricingService.ToLongContext(entry.Pricing.LongContext);
                Assert.Equal(baseLongContext, before.LongContext);
                Assert.Equal(scheduled.LongContext ?? baseLongContext, onDate.LongContext);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // What a scheduled change may name: base rates, cache rates, tier multipliers, a long-context card.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ParseScheduled_CacheWriteOnly_Parses()
    {
        var parsed = ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-01-12",
            CacheWritePerMillion = 3.75m,
            Note = "Paid cache writes (1.25x input) from 2027-01-12"
        });

        Assert.NotNull(parsed);
        Assert.Equal(new DateOnly(2027, 1, 12), parsed.EffectiveFrom);
        Assert.Null(parsed.InputPerMillion);
        Assert.Null(parsed.OutputPerMillion);
        Assert.Null(parsed.CachedInputPerMillion);
        Assert.Equal(3.75m, parsed.CacheWritePerMillion);
        Assert.Null(parsed.ServiceTierMultipliers);
        Assert.Null(parsed.LongContext);
        Assert.True(ModelPricingService.ScheduleAffects(parsed, null));
    }

    [Fact]
    public void ParseScheduled_TierOnly_ParsesWithNoRates()
    {
        var parsed = ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            ServiceTierMultipliers = new Dictionary<string, decimal> { ["ultrafast"] = 6.0m }
        });

        Assert.NotNull(parsed);
        Assert.Null(parsed.InputPerMillion);
        Assert.Null(parsed.OutputPerMillion);
        Assert.NotNull(parsed.ServiceTierMultipliers);
        Assert.Equal(6.0m, parsed.ServiceTierMultipliers["ULTRAFAST"]);
        Assert.Null(parsed.LongContext);
    }

    [Fact]
    public void ParseScheduled_LongContextOnly_ParsesWithNoRates()
    {
        var parsed = ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            LongContext = new ModelCatalogLongContextPricing
            {
                ThresholdInputTokens = 272_000, InputPerMillion = 10.00m, OutputPerMillion = 45.00m
            }
        });

        Assert.NotNull(parsed);
        Assert.Null(parsed.InputPerMillion);
        Assert.Null(parsed.OutputPerMillion);
        Assert.Null(parsed.ServiceTierMultipliers);
        Assert.Equal(new LongContextPricing(272_000, 10.00m, 45.00m), parsed.LongContext);
    }

    [Fact]
    public void ParseScheduled_InputWithoutOutput_YieldsNoSchedule()
    {
        Assert.Null(ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            InputPerMillion = 5.00m
        }));
        Assert.Null(ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            OutputPerMillion = 30.00m,
            ServiceTierMultipliers = new Dictionary<string, decimal> { ["ultrafast"] = 6.0m }
        }));
    }

    [Fact]
    public void ParseScheduled_NothingNamed_YieldsNoSchedule()
    {
        Assert.Null(ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            ServiceTierMultipliers = new Dictionary<string, decimal>(),
            Note = "Nothing changes."
        }));
    }

    [Fact]
    public void ParseScheduled_UnparseableDateOnATierSchedule_YieldsNoSchedule()
    {
        Assert.Null(ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "March 2027",
            ServiceTierMultipliers = new Dictionary<string, decimal> { ["ultrafast"] = 6.0m }
        }));
    }

    private static ModelCatalogPricing TierScheduleCatalogCard(Dictionary<string, decimal>? baseTiers) => new()
    {
        InputPerMillion = 2.00m,
        OutputPerMillion = 10.00m,
        CachedInputPerMillion = 0.10m,
        ServiceTierMultipliers = baseTiers,
        ScheduledChange = new ModelCatalogScheduledPricing
        {
            EffectiveFrom = "2027-03-01",
            ServiceTierMultipliers = new Dictionary<string, decimal> { ["ultrafast"] = 6.0m }
        }
    };

    [Fact]
    public void ResolveDefault_TierOnlySchedule_MergesTheTierAndKeepsTheBaseCard()
    {
        var baseTiers = new Dictionary<string, decimal> { ["batch"] = 0.5m, ["fast"] = 2.0m, ["ultrafast"] = 3.0m };
        var catalogCard = TierScheduleCatalogCard(baseTiers);

        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(new FixedPricingMetadataService(catalogCard), db);

        var before = service.ResolveDefault("OpenAI", "tier-probe", new DateOnly(2027, 2, 28));
        Assert.NotNull(before);
        Assert.False(before.ScheduleElapsed);
        Assert.Equal(2.00m, before.InputPerMillion);
        Assert.Equal(3.0m, ModelPricingService.ResolveServiceTierMultiplier(before, "ultrafast", null));

        var onDate = service.ResolveDefault("OpenAI", "tier-probe", new DateOnly(2027, 3, 1));
        Assert.NotNull(onDate);
        Assert.True(onDate.ScheduleElapsed);
        Assert.Equal(2.00m, onDate.InputPerMillion);
        Assert.Equal(10.00m, onDate.OutputPerMillion);
        Assert.Equal(0.10m, onDate.CachedInputPerMillion);
        Assert.Equal(6.0m, ModelPricingService.ResolveServiceTierMultiplier(onDate, "ultrafast", null));
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(onDate, "fast", null));
        Assert.Equal(0.5m, ModelPricingService.ResolveServiceTierMultiplier(onDate, "batch", null));

        // The catalog's own map is never mutated.
        Assert.Equal(3.0m, baseTiers["ultrafast"]);
        Assert.Equal(3, baseTiers.Count);
    }

    [Fact]
    public void ResolveDefault_TierOnlySchedule_WithNoBaseMap_BecomesTheWholeMap()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(new FixedPricingMetadataService(TierScheduleCatalogCard(null)), db);

        var before = service.ResolveDefault("OpenAI", "tier-probe", new DateOnly(2027, 2, 28));
        Assert.NotNull(before);
        Assert.Null(before.ServiceTierMultipliers);

        var onDate = service.ResolveDefault("OpenAI", "tier-probe", new DateOnly(2027, 3, 1));
        Assert.NotNull(onDate);
        Assert.NotNull(onDate.ServiceTierMultipliers);
        Assert.Single(onDate.ServiceTierMultipliers);
        Assert.Equal(6.0m, ModelPricingService.ResolveServiceTierMultiplier(onDate, "ultrafast", null));
    }

    [Fact]
    public void ResolveDefault_LongContextOnlySchedule_ReplacesTheLongContextCardAlone()
    {
        var catalogCard = new ModelCatalogPricing
        {
            InputPerMillion = 4.00m,
            OutputPerMillion = 20.00m,
            LongContext = new ModelCatalogLongContextPricing
            {
                ThresholdInputTokens = 272_000, InputPerMillion = 8.00m, OutputPerMillion = 30.00m
            },
            ScheduledChange = new ModelCatalogScheduledPricing
            {
                EffectiveFrom = "2027-03-01",
                LongContext = new ModelCatalogLongContextPricing
                {
                    ThresholdInputTokens = 272_000, InputPerMillion = 10.00m, OutputPerMillion = 45.00m,
                    CachedInputPerMillion = 1.00m
                }
            }
        };

        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(new FixedPricingMetadataService(catalogCard), db);

        var before = service.ResolveDefault("OpenAI", "lc-probe", new DateOnly(2027, 2, 28));
        Assert.NotNull(before);
        Assert.Equal(new LongContextPricing(272_000, 8.00m, 30.00m), before.LongContext);

        var onDate = service.ResolveDefault("OpenAI", "lc-probe", new DateOnly(2027, 3, 1));
        Assert.NotNull(onDate);
        Assert.True(onDate.ScheduleElapsed);
        Assert.Equal(4.00m, onDate.InputPerMillion);
        Assert.Equal(20.00m, onDate.OutputPerMillion);
        Assert.Equal(new LongContextPricing(272_000, 10.00m, 45.00m, 1.00m), onDate.LongContext);
    }

    [Theory]
    [InlineData(2027, 2, 28, 3.0)]
    [InlineData(2027, 3, 1, 6.0)]
    public void ResolveDefault_Gpt62Sol_UltrafastFollowsItsSchedule(int year, int month, int day, double expected)
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var card = service.ResolveDefault("OpenAI", "gpt-6.2-sol", new DateOnly(year, month, day));

        Assert.NotNull(card);
        Assert.Equal((decimal)expected, ModelPricingService.ResolveServiceTierMultiplier(card, "ultrafast", null));
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(card, "fast", null));
        Assert.Equal(2.00m, card.InputPerMillion);
    }

    [Fact]
    public void ResolveDefault_Gpt56Sol_OnTheLastPromotionalDay_ResolvesThePromotionalCard()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var card = service.ResolveDefault("OpenAI", "gpt-5.6-sol", new DateOnly(2026, 11, 30));

        Assert.NotNull(card);
        Assert.False(card.ScheduleElapsed);
        Assert.Equal(4.00m, card.InputPerMillion);
        Assert.Equal(20.00m, card.OutputPerMillion);
        Assert.Equal(0.40m, card.CachedInputPerMillion);
        Assert.Equal(5.00m, card.CacheWritePerMillion);
        Assert.Equal(new LongContextPricing(272_000, 8.00m, 30.00m, 0.80m, 10.00m), card.LongContext);
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(card, "fast", null));
        Assert.Equal(0.5m, ModelPricingService.ResolveServiceTierMultiplier(card, "flex", null));
    }

    [Fact]
    public void ResolveDefault_Gpt56Sol_AfterThePromotion_ResolvesTheScheduledCard()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var card = service.ResolveDefault("OpenAI", "gpt-5.6-sol", new DateOnly(2026, 12, 1));

        Assert.NotNull(card);
        Assert.True(card.ScheduleElapsed);
        Assert.Equal(5.00m, card.InputPerMillion);
        Assert.Equal(30.00m, card.OutputPerMillion);
        Assert.Equal(0.50m, card.CachedInputPerMillion);
        Assert.Equal(6.25m, card.CacheWritePerMillion);
        Assert.Equal(new LongContextPricing(272_000, 10.00m, 45.00m, 1.00m, 12.50m), card.LongContext);
        Assert.Equal(2.0m, ModelPricingService.ResolveServiceTierMultiplier(card, "fast", null));
        Assert.Equal(0.5m, ModelPricingService.ResolveServiceTierMultiplier(card, "flex", null));
    }

    [Fact]
    public void ResolveDefault_Gpt61Sol_PricesUltrafastAtSixTimes()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var card = service.ResolveDefault("OpenAI", "gpt-6.1-sol", new DateOnly(2026, 11, 17));

        Assert.NotNull(card);
        Assert.Equal(6.0m, ModelPricingService.ResolveServiceTierMultiplier(card, "ultrafast", null));
    }

    [Fact]
    public void ComputeCost_Gpt62AstraServedUltrafast_IsThreeTimesDefault_AtShortAndLongContext()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);
        var card = service.ResolveDefault("OpenAI", "gpt-6.2-astra", new DateOnly(2026, 11, 17));
        Assert.NotNull(card);

        foreach (var call in new[] { Call(100_000, 2_000, cacheRead: 20_000), Call(300_000, 2_000, cacheRead: 20_000) })
        {
            var calls = new List<TokenUsageReport> { call };
            decimal standard = ModelPricingService.ComputeCost(card, calls, actualServiceTier: "default");
            decimal ultrafast = ModelPricingService.ComputeCost(card, calls, actualServiceTier: "ultrafast");

            Assert.True(standard > 0m);
            Assert.Equal(standard * 3.0m, ultrafast);
        }
    }

    [Fact]
    public async Task ResolveForRunAsync_SnapshotWithAnUltrafastMultiplier_CostsAServedUltrafastCallAtSixTimes()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var run = new BenchmarkRun
        {
            PricingSnapshotJson = """
            {
              "candidate": {
                "inputPerMillion": 2.00,
                "outputPerMillion": 10.00,
                "source": "catalog",
                "asOf": "2026-11-17",
                "serviceTierMultipliers": { "fast": 2.0, "ultrafast": 6.0 }
              }
            }
            """
        };

        var pricing = await service.ResolveForRunAsync(run);

        Assert.NotNull(pricing.Candidate);
        var calls = new List<TokenUsageReport> { Call(10_000, 1_000) };
        decimal standard = ModelPricingService.ComputeCost(pricing.Candidate, calls, actualServiceTier: "default");
        decimal ultrafast = ModelPricingService.ComputeCost(pricing.Candidate, calls, actualServiceTier: "ultrafast");
        Assert.Equal(standard * 6.0m, ultrafast);
    }

    [Fact]
    public void ScheduleAffects_RatesAndLongContext_AffectEveryTier()
    {
        var rates = new ScheduledPricingChange(new DateOnly(2027, 1, 1), 5.00m, 30.00m);
        var longContext = new ScheduledPricingChange(
            new DateOnly(2027, 1, 1), null, null, LongContext: new LongContextPricing(272_000, 10.00m, 45.00m));

        foreach (var tier in new[] { null, "default", "ultrafast" })
        {
            Assert.True(ModelPricingService.ScheduleAffects(rates, tier));
            Assert.True(ModelPricingService.ScheduleAffects(longContext, tier));
        }
    }

    [Fact]
    public void ScheduleAffects_TierOnly_AffectsOnlyItsTier()
    {
        var change = new ScheduledPricingChange(
            new DateOnly(2027, 3, 1), null, null,
            ServiceTierMultipliers: new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["ultrafast"] = 6.0m });

        Assert.True(ModelPricingService.ScheduleAffects(change, "ultrafast"));
        Assert.True(ModelPricingService.ScheduleAffects(change, "SERVICE_TIER_ULTRAFAST"));
        Assert.False(ModelPricingService.ScheduleAffects(change, "default"));
        Assert.False(ModelPricingService.ScheduleAffects(change, null));
    }

    [Fact]
    public void ResolveDefault_ReviewCorrections_ProModelsAndGpt55()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);
        var day = new DateOnly(2026, 11, 17);

        var gpt55 = service.ResolveDefault("OpenAI", "gpt-5.5", day);
        Assert.NotNull(gpt55);
        Assert.Equal(2.5m, ModelPricingService.ResolveServiceTierMultiplier(gpt55, "priority", null));
        Assert.Equal(2.5m, ModelPricingService.ResolveServiceTierMultiplier(gpt55, "fast", null));
        Assert.NotNull(gpt55.LongContext);
        Assert.Equal(1.00m, gpt55.LongContext.CachedInputPerMillion);

        var gpt55Pro = service.ResolveDefault("OpenAI", "gpt-5.5-pro", day);
        Assert.NotNull(gpt55Pro);
        Assert.Null(gpt55Pro.CachedInputPerMillion);
        Assert.Equal(new LongContextPricing(272_000, 60.00m, 270.00m), gpt55Pro.LongContext);

        var gpt54Pro = service.ResolveDefault("OpenAI", "gpt-5.4-pro", day);
        Assert.NotNull(gpt54Pro);
        Assert.Null(gpt54Pro.CachedInputPerMillion);
    }

    [Fact]
    public void ResolveDefault_LongContextCacheRates_OfTheAuditedEntries()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);
        var day = new DateOnly(2026, 11, 17);

        var gpt54 = service.ResolveDefault("OpenAI", "gpt-5.4", day)?.LongContext;
        Assert.NotNull(gpt54);
        Assert.Equal(0.50m, gpt54.CachedInputPerMillion);

        var terra = service.ResolveDefault("OpenAI", "gpt-5.6-terra", day)?.LongContext;
        Assert.NotNull(terra);
        Assert.Equal(0.40m, terra.CachedInputPerMillion);
        Assert.Equal(5.00m, terra.CacheWritePerMillion);

        var luna = service.ResolveDefault("OpenAI", "gpt-5.6-luna", day)?.LongContext;
        Assert.NotNull(luna);
        Assert.Equal(0.04m, luna.CachedInputPerMillion);
        Assert.Equal(0.50m, luna.CacheWritePerMillion);
    }

    // ---------------------------------------------------------------------------------------------
    // Scheduled price changes. The base card is always the rate in force today.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ResolveDefault_BeforeAScheduledChange_ResolvesTheBaseCard()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var result = service.ResolveDefault("Google", "gemini-3.8-flash", new DateOnly(2026, 12, 31));

        Assert.NotNull(result);
        Assert.Equal(0.75m, result.InputPerMillion);
        Assert.Equal(3.75m, result.OutputPerMillion);
        Assert.False(result.ScheduleElapsed);
        Assert.NotNull(result.ScheduledChange);
        Assert.Equal(new DateOnly(2027, 1, 1), result.ScheduledChange.EffectiveFrom);
    }

    [Theory]
    [InlineData(2027, 1, 1)]
    [InlineData(2027, 6, 15)]
    public void ResolveDefault_OnOrAfterAScheduledChange_ResolvesTheScheduledCard(int year, int month, int day)
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var result = service.ResolveDefault("Google", "gemini-3.8-flash", new DateOnly(year, month, day));

        Assert.NotNull(result);
        Assert.Equal(1.50m, result.InputPerMillion);
        Assert.Equal(7.50m, result.OutputPerMillion);
        Assert.True(result.ScheduleElapsed);
    }

    /// <summary>Returns the same hand-built catalog card for every model.</summary>
    private sealed class FixedPricingMetadataService(ModelCatalogPricing pricing) : ModelMetadataService
    {
        public override ModelMetadata GetMetadata(string provider, string modelId) =>
            new() { Id = modelId, Description = modelId, DefaultPricing = pricing };
    }

    [Fact]
    public void ResolveDefault_AfterAScheduledChangeWithoutCacheRates_InheritsTheBaseCacheRates()
    {
        var catalogEntry = new ModelCatalogPricing
        {
            InputPerMillion = 1.00m,
            OutputPerMillion = 4.00m,
            CachedInputPerMillion = 0.10m,
            CacheWritePerMillion = 1.25m,
            ScheduledChange = new ModelCatalogScheduledPricing
            {
                EffectiveFrom = "2027-01-01",
                InputPerMillion = 2.00m,
                OutputPerMillion = 8.00m
            }
        };

        var scheduled = ModelPricingService.ParseScheduled(catalogEntry.ScheduledChange);
        Assert.NotNull(scheduled);
        Assert.Null(scheduled.CachedInputPerMillion);
        Assert.Null(scheduled.CacheWritePerMillion);

        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(new FixedPricingMetadataService(catalogEntry), db);

        var result = service.ResolveDefault("OpenAI", "scheduled-probe", new DateOnly(2027, 2, 1));

        // The scheduled card replaces the rates it states and inherits the two it omits.
        Assert.NotNull(result);
        Assert.True(result.ScheduleElapsed);
        Assert.Equal(2.00m, result.InputPerMillion);
        Assert.Equal(8.00m, result.OutputPerMillion);
        Assert.Equal(0.10m, result.CachedInputPerMillion);
        Assert.Equal(1.25m, result.CacheWritePerMillion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2027-13-01")]
    [InlineData("01/01/2027")]
    [InlineData("soon")]
    public void ParseScheduled_UnparseableDate_YieldsNoSchedule(string effectiveFrom)
    {
        // R6: a malformed date must never silently change a price. No schedule means the base card stands.
        var parsed = ModelPricingService.ParseScheduled(new ModelCatalogScheduledPricing
        {
            EffectiveFrom = effectiveFrom,
            InputPerMillion = 99.00m,
            OutputPerMillion = 99.00m
        });

        Assert.Null(parsed);
    }

    [Fact]
    public void Resolve_CustomOverride_HasNoLongContextCardNoTiersAndNoSchedule()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        // gemini-3.8-flash carries tier multipliers and a scheduled change in the catalog; a custom price
        // replaces all of it, because both override entities store four flat rates and nothing else.
        var config = new SystemAiApiConfiguration
        {
            Id = 7,
            DisplayName = "Custom priced",
            Provider = "Google",
            ModelId = "gemini-3.8-flash",
            PricingMode = "custom",
            InputPricePerMillion = 1.11m,
            OutputPricePerMillion = 2.22m
        };

        var result = service.Resolve(config);

        Assert.NotNull(result);
        Assert.Equal(ModelPricingSource.Custom, result.Source);
        Assert.Equal(1.11m, result.InputPerMillion);
        Assert.Null(result.LongContext);
        Assert.Null(result.ServiceTierMultipliers);
        Assert.Null(result.ScheduledChange);
        Assert.False(result.ScheduleElapsed);
    }

    // ---------------------------------------------------------------------------------------------
    // Pricing snapshot round-trip. A run replays at the rates that applied when it ran.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ResolveForRunAsync_SnapshotRoundTripsTheLongContextCardAndTierMultipliers()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var run = new BenchmarkRun
        {
            PricingSnapshotJson = """
            {
              "candidate": {
                "inputPerMillion": 10.00,
                "outputPerMillion": 50.00,
                "cachedInputPerMillion": 1.00,
                "cacheWritePerMillion": 12.50,
                "source": "catalog",
                "asOf": "2026-09-06",
                "longContext": {
                  "thresholdInputTokens": 272000,
                  "inputPerMillion": 20.00,
                  "outputPerMillion": 75.00,
                  "cachedInputPerMillion": 2.00,
                  "cacheWritePerMillion": 25.00
                },
                "serviceTierMultipliers": { "flex": 0.5, "priority": 2.0 }
              }
            }
            """
        };

        var pricing = await service.ResolveForRunAsync(run);

        Assert.True(pricing.IsSnapshot);
        Assert.NotNull(pricing.Candidate);
        Assert.NotNull(pricing.Candidate.LongContext);
        Assert.Equal(272_000, pricing.Candidate.LongContext.ThresholdInputTokens);
        Assert.Equal(20.00m, pricing.Candidate.LongContext.InputPerMillion);
        Assert.Equal(25.00m, pricing.Candidate.LongContext.CacheWritePerMillion);
        Assert.NotNull(pricing.Candidate.ServiceTierMultipliers);
        Assert.Equal(0.5m, pricing.Candidate.ServiceTierMultipliers["flex"]);
        // The schedule is deliberately absent: the snapshot stores the already-resolved card.
        Assert.Null(pricing.Candidate.ScheduledChange);
    }

    [Fact]
    public async Task ResolveForRunAsync_SnapshotWithoutTheNewKeys_ParsesToFlatPricing()
    {
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var run = new BenchmarkRun
        {
            PricingSnapshotJson = """
            {
              "candidate": {
                "inputPerMillion": 4.00,
                "outputPerMillion": 20.00,
                "source": "catalog",
                "asOf": "2026-09-05"
              }
            }
            """
        };

        var pricing = await service.ResolveForRunAsync(run);

        Assert.NotNull(pricing.Candidate);
        Assert.Null(pricing.Candidate.LongContext);
        Assert.Null(pricing.Candidate.ServiceTierMultipliers);
        Assert.Equal(4.00m, pricing.Candidate.InputPerMillion);
    }

    // ---------------------------------------------------------------------------------------------
    // Costing from stored benchmark totals.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void ComputeCostFromTotals_WithNoLongContextTokens_MatchesFlatRateCosting()
    {
        // Every run recorded before tiered pricing existed must recost to exactly what it did before.
        var pricing = LongContextPricingFixture();

        decimal fromTotals = ModelPricingService.ComputeCostFromTotals(
            pricing, totalPromptTokens: 1_000_000, totalOutputTokens: 100_000,
            cacheReadTokens: 400_000, cacheCreationTokens: 50_000);

        // 1,000,000 prompt less 400,000 cache reads and 50,000 cache writes leaves 550,000 at the base rate.
        decimal flat = ModelPricingService.ComputeCost(pricing, 550_000, 100_000, 400_000, 50_000);

        Assert.Equal(flat, fromTotals);
    }

    [Fact]
    public void ComputeCostFromTotals_SplitsTheLongContextPortionOntoItsOwnCard()
    {
        var pricing = LongContextPricingFixture();

        decimal cost = ModelPricingService.ComputeCostFromTotals(
            pricing,
            totalPromptTokens: 1_000_000, totalOutputTokens: 100_000,
            cacheReadTokens: 400_000, cacheCreationTokens: 50_000,
            longContextPromptTokens: 300_000, longContextOutputTokens: 20_000,
            longContextCacheReadTokens: 100_000, longContextCacheCreationTokens: 10_000);

        // Standard portion: 700,000 prompt less 300,000 cache reads and 40,000 cache writes = 360,000 base.
        decimal standard = ModelPricingService.ComputeCost(pricing, 360_000, 80_000, 300_000, 40_000);
        // Long-context portion: 300,000 prompt less 100,000 cache reads and 10,000 cache writes = 190,000 base.
        decimal longCard = (190_000 / 1_000_000m * 20.00m)
            + (20_000 / 1_000_000m * 75.00m)
            + (100_000 / 1_000_000m * 2.00m)
            + (10_000 / 1_000_000m * 25.00m);

        Assert.Equal(standard + longCard, cost);
    }

    [Fact]
    public void ComputeLongContextBuckets_FlatRateModel_IsAllZero()
    {
        var flat = new ModelPricing(10.00m, 50.00m);
        var buckets = ModelPricingService.ComputeLongContextBuckets(
            flat, new List<TokenUsageReport> { Call(900_000, outputTokens: 5_000) });

        Assert.Equal(0, buckets.InputTokens);
        Assert.Equal(0, buckets.OutputTokens);
        Assert.Equal(0, buckets.CallCount);
    }

    [Fact]
    public void ComputeLongContextBuckets_CountsOnlyTheCallsOverTheThreshold()
    {
        var pricing = LongContextPricingFixture();
        var calls = new List<TokenUsageReport>
        {
            Call(100_000, outputTokens: 1_000, cacheRead: 40_000),
            Call(300_000, outputTokens: 4_000, cacheRead: 200_000, cacheCreation: 5_000),
            Call(272_000, outputTokens: 2_000)
        };

        var buckets = ModelPricingService.ComputeLongContextBuckets(pricing, calls);

        Assert.Equal(1, buckets.CallCount);
        Assert.Equal(300_000, buckets.InputTokens);
        Assert.Equal(4_000, buckets.OutputTokens);
        Assert.Equal(200_000, buckets.CacheReadTokens);
        Assert.Equal(5_000, buckets.CacheCreationTokens);
    }

    // ---------------------------------------------------------------------------------------------
    // The cache-creation partition. The four billed buckets — base input, output, cache read, cache
    // write — are disjoint, so a cache-written token is charged at the write rate and nowhere else.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A usage report shaped the way AnthropicProvider shapes one: the API reports three separate prompt
    /// figures, so the total is their sum and UncachedInputTokens is the total less the cache reads —
    /// which still contains the cache-creation tokens.
    /// </summary>
    private static TokenUsageReport AnthropicCall(
        int inputTokens, int cacheCreationTokens, int cacheReadTokens, int outputTokens) =>
        new TokenUsageReport
        {
            TotalPromptTokens = inputTokens + cacheCreationTokens + cacheReadTokens,
            CacheReadTokens = cacheReadTokens,
            CacheCreationTokens = cacheCreationTokens,
            UncachedInputTokens = inputTokens + cacheCreationTokens,
            OutputTokens = outputTokens
        };

    [Fact]
    public void ComputeCost_AnthropicShapedCall_ChargesEachOfTheFourBucketsExactlyOnce()
    {
        var pricing = new ModelPricing(
            InputPerMillion: 2.00m,
            OutputPerMillion: 10.00m,
            CachedInputPerMillion: 0.20m,
            CacheWritePerMillion: 2.50m);

        var call = AnthropicCall(
            inputTokens: 40_000, cacheCreationTokens: 60_000,
            cacheReadTokens: 500_000, outputTokens: 8_000);

        // The report's own arithmetic: the provider's three prompt figures partition the prompt total, and
        // the property that names the base-input bucket recovers the first of them.
        Assert.Equal(600_000, call.TotalPromptTokens);
        Assert.Equal(100_000, call.UncachedInputTokens);
        Assert.Equal(40_000, call.BillableUncachedInputTokens);

        decimal cost = ModelPricingService.ComputeCost(
            pricing, new List<TokenUsageReport> { call });

        decimal expected = (40_000 / 1_000_000m * 2.00m)
            + (8_000 / 1_000_000m * 10.00m)
            + (500_000 / 1_000_000m * 0.20m)
            + (60_000 / 1_000_000m * 2.50m);
        Assert.Equal(expected, cost);

        // Billing the 60,000 written tokens at the base rate as well overcharges by exactly their base-rate
        // price, which is what makes the buckets' disjointness load-bearing rather than cosmetic.
        Assert.Equal(
            expected + (60_000 / 1_000_000m * 2.00m),
            ModelPricingService.ComputeCost(
                pricing, call.UncachedInputTokens, call.OutputTokens,
                call.CacheReadTokens, call.CacheCreationTokens));
    }

    [Fact]
    public void ComputeCost_Run27Totals_ChargeCacheWritesOnlyAtTheWriteRate()
    {
        // Benchmark run 27: a cache-heavy agentic run against Claude 5 Sonnet, whose 291,680 cache-written
        // tokens are nearly all of what is left of the prompt once the cache reads are taken off. Only 176
        // tokens are genuinely new input, so charging the written tokens twice inflates the run by ~41%.
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var pricing = service.ResolveDefault("Anthropic", "claude-sonnet-5", PinDate);
        Assert.NotNull(pricing);
        Assert.Equal(2.00m, pricing.InputPerMillion);
        Assert.Equal(10.00m, pricing.OutputPerMillion);
        Assert.Equal(0.20m, pricing.CachedInputPerMillion);
        Assert.Equal(2.50m, pricing.CacheWritePerMillion);
        Assert.Null(pricing.LongContext);

        const int promptTokens = 2_123_059;
        const int outputTokens = 31_844;
        const int cacheReadTokens = 1_831_203;
        const int cacheCreationTokens = 291_680;

        int baseInputTokens = promptTokens - cacheReadTokens - cacheCreationTokens;
        Assert.Equal(176, baseInputTokens);

        decimal expected = (baseInputTokens / 1_000_000m * 2.00m)
            + (outputTokens / 1_000_000m * 10.00m)
            + (cacheReadTokens / 1_000_000m * 0.20m)
            + (cacheCreationTokens / 1_000_000m * 2.50m);

        decimal fromTotals = ModelPricingService.ComputeCostFromTotals(
            pricing,
            totalPromptTokens: promptTokens, totalOutputTokens: outputTokens,
            cacheReadTokens: cacheReadTokens, cacheCreationTokens: cacheCreationTokens);
        Assert.Equal(expected, fromTotals);

        // The per-call path agrees: with no long-context card a single call costs the same either way.
        decimal perCall = ModelPricingService.ComputeCost(
            pricing,
            new List<TokenUsageReport>
            {
                AnthropicCall(baseInputTokens, cacheCreationTokens, cacheReadTokens, outputTokens)
            });
        Assert.Equal(expected, perCall);

        // The overcharge is the cache-written tokens at the base input rate, and nothing else.
        Assert.Equal(
            expected + (cacheCreationTokens / 1_000_000m * 2.00m),
            ModelPricingService.ComputeCost(
                pricing, promptTokens - cacheReadTokens, outputTokens,
                cacheReadTokens, cacheCreationTokens));
        Assert.True(fromTotals < 1.50m);
    }

    [Fact]
    public void ComputeCost_ReportWithoutCacheCreation_IsExactlyTheUncachedInputFigure()
    {
        // For a call that reports no cache-creation tokens, the base-input bucket and the uncached
        // figure coincide and costing is bit-identical. Flat rates, so
        // that the per-call path and the four-argument path are reading the same card.
        var pricing = new ModelPricing(
            InputPerMillion: 10.00m,
            OutputPerMillion: 50.00m,
            CachedInputPerMillion: 1.00m,
            CacheWritePerMillion: 12.50m);
        var call = AnthropicCall(
            inputTokens: 150_000, cacheCreationTokens: 0,
            cacheReadTokens: 250_000, outputTokens: 12_000);

        Assert.Equal(call.UncachedInputTokens, call.BillableUncachedInputTokens);

        decimal perCall = ModelPricingService.ComputeCost(pricing, new List<TokenUsageReport> { call });
        decimal byUncachedFigure = ModelPricingService.ComputeCost(
            pricing, call.UncachedInputTokens, call.OutputTokens,
            call.CacheReadTokens, call.CacheCreationTokens);

        Assert.Equal(byUncachedFigure, perCall);
        Assert.Equal(
            (150_000 / 1_000_000m * 10.00m)
                + (12_000 / 1_000_000m * 50.00m)
                + (250_000 / 1_000_000m * 1.00m),
            perCall);

        // Same for the totals overload: with no cache writes recorded the extra subtraction is a no-op.
        Assert.Equal(
            ModelPricingService.ComputeCost(pricing, 600_000, 100_000, 400_000, 0),
            ModelPricingService.ComputeCostFromTotals(
                pricing, totalPromptTokens: 1_000_000, totalOutputTokens: 100_000,
                cacheReadTokens: 400_000, cacheCreationTokens: 0));
    }

    // ---------------------------------------------------------------------------------------------
    // Service tiers of the grading roles.
    // ---------------------------------------------------------------------------------------------

    private static readonly IReadOnlyDictionary<string, decimal> FlexAndPriority =
        new Dictionary<string, decimal> { ["flex"] = 0.5m, ["priority"] = 2.0m };

    /// <summary>
    /// A run whose assessor and claim verifier each spent 1,000,000 input and 100,000 output tokens:
    /// $1.00 + $0.40 = $1.40 per role at the standard price of the card below.
    /// </summary>
    private static BenchmarkRun GradingTierRun(string? assessorTier, string? verifierTier, params string?[] servedVerifierTiers)
    {
        var run = new BenchmarkRun
        {
            TestedModelSnapshot = new SystemAiConfigurationSnapshot { Provider = "OpenAI", ModelId = "candidate" },
            AssessorModelSnapshot = new SystemAiConfigurationSnapshot { Provider = "OpenAI", ModelId = "assessor", ServiceTier = assessorTier },
            ClaimVerifierModelSnapshot = new SystemAiConfigurationSnapshot { Provider = "Google", ModelId = "verifier", ServiceTier = verifierTier },
            TotalAssessmentInputTokens = 1_000_000,
            TotalAssessmentOutputTokens = 100_000,
            TotalClaimVerificationInputTokens = 1_000_000,
            TotalClaimVerificationOutputTokens = 100_000
        };
        int orderIndex = 1;
        foreach (var served in servedVerifierTiers)
        {
            run.Answers.Add(new BenchmarkRunAnswer { OrderIndex = orderIndex++, ClaimVerificationServiceTierUsed = served });
        }
        return run;
    }

    private static BenchmarkRunPricing GradingTierPricing(IReadOnlyDictionary<string, decimal>? tiers)
    {
        var card = new ModelPricing(1.00m, 4.00m, ServiceTierMultipliers: tiers);
        return new BenchmarkRunPricing(Candidate: new ModelPricing(1.00m, 4.00m), Assessor: card, ClaimVerifier: card);
    }

    [Fact]
    public void ComputeRunRoleCosts_AClaimVerifierOnFlex_CostsHalf()
    {
        var costs = ModelPricingService.ComputeRunRoleCosts(GradingTierRun(null, "flex"), GradingTierPricing(FlexAndPriority));

        Assert.Equal(0.70m, costs.ClaimVerifier);
        Assert.Equal(1.40m, costs.Assessor);
    }

    [Fact]
    public void ComputeRunRoleCosts_TheVerifiersServedTier_WinsOverTheRequestedOne()
    {
        // Requested flex, served priority on two of three answers.
        var run = GradingTierRun(null, "flex", "priority", "priority", "flex");

        Assert.Equal("priority", ModelPricingService.ResolveServedClaimVerifierServiceTier(run.Answers));
        Assert.Equal("priority", ModelPricingService.ClaimVerifierCostServiceTier(run));
        Assert.Equal(2.80m, ModelPricingService.ComputeRunRoleCosts(run, GradingTierPricing(FlexAndPriority)).ClaimVerifier);
    }

    [Fact]
    public void ComputeRunRoleCosts_TheAssessorsRequestedTier_ScalesTheAssessorAndItsSynthesis()
    {
        var run = GradingTierRun("priority", null);
        run.TotalSynthesisInputTokens = 1_000_000;
        run.TotalSynthesisOutputTokens = 100_000;

        var costs = ModelPricingService.ComputeRunRoleCosts(run, GradingTierPricing(FlexAndPriority));

        Assert.Equal(2.80m, costs.Assessor);
        Assert.Equal(2.80m, costs.Synthesis);
        Assert.Equal(1.40m, costs.ClaimVerifier);
    }

    [Fact]
    public void ComputeRunRoleCosts_NoTier_OrACardWithoutMultipliers_IsUnchanged()
    {
        var untiered = ModelPricingService.ComputeRunRoleCosts(GradingTierRun(null, null), GradingTierPricing(FlexAndPriority));
        Assert.Equal(1.40m, untiered.ClaimVerifier);
        Assert.Equal(1.40m, untiered.Assessor);
        Assert.Null(ModelPricingService.ClaimVerifierCostServiceTier(GradingTierRun(null, null)));

        var noMultipliers = ModelPricingService.ComputeRunRoleCosts(GradingTierRun("priority", "flex"), GradingTierPricing(null));
        Assert.Equal(1.40m, noMultipliers.ClaimVerifier);
        Assert.Equal(1.40m, noMultipliers.Assessor);
    }

    // ---------------------------------------------------------------------------------------------
    // Claude Haiku 5.5: the one Anthropic model priced by prompt length.
    // ---------------------------------------------------------------------------------------------

    private static ModelPricing HaikuCard() => new(
        InputPerMillion: 0.10m,
        OutputPerMillion: 0.50m,
        CachedInputPerMillion: 0.01m,
        CacheWritePerMillion: 0.125m,
        LongContext: new LongContextPricing(100_000, 0.50m, 2.50m, 0.05m, 0.625m));

    [Fact]
    public void ResolveDefault_ClaudeHaiku55_CarriesThePublishedLongContextCard()
    {
        // Pinned to Anthropic's pricing page (read 2026-10-12): prompts over 100,000 tokens bill at 5x on
        // every rate.
        using var db = CreateInMemoryDb();
        var service = new ModelPricingService(_metadataService, db);

        var pricing = service.ResolveDefault("Anthropic", "claude-haiku-5-5", PinDate);

        Assert.NotNull(pricing);
        Assert.Equal(0.10m, pricing.InputPerMillion);
        Assert.Equal(0.50m, pricing.OutputPerMillion);
        Assert.Equal(0.01m, pricing.CachedInputPerMillion);
        Assert.Equal(0.125m, pricing.CacheWritePerMillion);
        Assert.NotNull(pricing.LongContext);
        Assert.Equal(100_000, pricing.LongContext.ThresholdInputTokens);
        Assert.Equal(0.50m, pricing.LongContext.InputPerMillion);
        Assert.Equal(2.50m, pricing.LongContext.OutputPerMillion);
        Assert.Equal(0.05m, pricing.LongContext.CachedInputPerMillion);
        Assert.Equal(0.625m, pricing.LongContext.CacheWritePerMillion);
    }

    [Fact]
    public void EstimateSingleRequestCost_BelowTheThreshold_IsTheBaseCard()
    {
        decimal cost = ModelPricingService.EstimateSingleRequestCost(HaikuCard(), 80_000, 4_000);

        Assert.Equal((80_000 / 1_000_000m * 0.10m) + (4_000 / 1_000_000m * 0.50m), cost);
    }

    [Fact]
    public void EstimateSingleRequestCost_AboveTheThreshold_IsTheLongContextCard()
    {
        decimal cost = ModelPricingService.EstimateSingleRequestCost(HaikuCard(), 150_000, 4_000);

        Assert.Equal((150_000 / 1_000_000m * 0.50m) + (4_000 / 1_000_000m * 2.50m), cost);
    }

    [Fact]
    public void EstimateSingleRequestCost_FlatCard_EqualsTheFlatOverload()
    {
        var flat = HaikuCard() with { LongContext = null };

        Assert.Equal(
            ModelPricingService.ComputeCost(flat, 150_000, 4_000, 0, 0),
            ModelPricingService.EstimateSingleRequestCost(flat, 150_000, 4_000));
    }
}
