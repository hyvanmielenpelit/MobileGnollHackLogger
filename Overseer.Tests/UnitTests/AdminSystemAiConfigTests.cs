using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MobileGnollHackLogger.Data;
using Overseer.Controllers;
using Overseer.Models;
using Overseer.Services;
using Overseer.Services.Providers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Overseer.Tests.UnitTests;

public class AdminSystemAiConfigTests
{
    private static (AdminController controller, ApplicationDbContext db, CryptoService crypto) CreateTestController(
        ModelPricingService? pricingService = null)
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        var db = new ApplicationDbContext(dbOptions);

        var keyBytes = new byte[32];
        keyBytes[0] = 77;
        keyBytes[31] = 99;
        var inMemorySettings = new Dictionary<string, string?>
        {
            { "AesEncryptionKey", Convert.ToBase64String(keyBytes) },
            { "AiRateLimitSettings:MaxConcurrentModelCalls", "2" },
            { "AiRateLimitSettings:MaxRetryAfterSeconds", "90" }
        };

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        var cryptoService = new CryptoService(config);
        var governor = new AiRequestGovernor(config, NullLogger<AiRequestGovernor>.Instance);
        var metadataService = new ModelMetadataService();
        pricingService ??= new ModelPricingService(metadataService, db);
        var endpointPolicy = new Overseer.Services.Privacy.EndpointPolicy(config);
        var usageGuard = new SystemConfigUsageGuard(
            db,
            new Overseer.Services.Benchmarking.BenchmarkDifficultyJobManager(),
            new Overseer.Services.Benchmarking.BenchmarkGenerationJobManager(),
            new Overseer.Services.Benchmarking.BenchmarkRubricCheckJobManager(),
            new Overseer.Services.Benchmarking.BenchmarkRubricGapAuthorJobManager(),
            new Overseer.Services.Benchmarking.BenchmarkReportPackJobManager());
        var controller = new AdminController(db, config, null!, cryptoService, governor, endpointPolicy, usageGuard, pricingService,
            new ModelAvailabilityService(metadataService), new ModelResolutionService(metadataService), metadataService);

        return (controller, db, cryptoService);
    }

    [Fact]
    public async Task CreateSystemConfig_WithApiKey_EncryptsAndPersistsApiKey_And_HasApiKeyIsTrue()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var request = new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "GPT-5 Test",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            IsSystemWide = true,
            ApiKey = "sk-test-secret-key-123"
        };

        var result = await controller.CreateSystemConfig(request, TestContext.Current.CancellationToken);
        var okResult = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(okResult.Value);

        var saved = await db.SystemAiApiConfigurations.FirstOrDefaultAsync(ct);
        Assert.NotNull(saved);
        Assert.Equal("GPT-5 Test", saved.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(saved.EncryptedApiKey));
        Assert.False(string.IsNullOrWhiteSpace(saved.ApiKeyNonce));
        Assert.False(string.IsNullOrWhiteSpace(saved.ApiKeyTag));

        var decrypted = crypto.Decrypt(saved.EncryptedApiKey!, saved.ApiKeyNonce!, saved.ApiKeyTag!, "SYSTEM_API_KEY");
        Assert.Equal("sk-test-secret-key-123", decrypted);
        Assert.Equal("-123", saved.KeyHint);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First();
        Assert.True(dto.HasApiKey);
        Assert.Equal("-123", dto.KeyHint);
    }

    [Fact]
    public async Task CreateSystemConfig_WithShortApiKey_StoresNoHint()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var result = await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Short Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            ApiKey = "short12"
        }, ct);
        Assert.IsType<OkObjectResult>(result);

        var saved = await db.SystemAiApiConfigurations.SingleAsync(ct);
        Assert.Equal("short12", DecryptConfigKey(crypto, saved));
        Assert.Null(saved.KeyHint);

        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(
            Assert.IsType<OkObjectResult>(await controller.GetSystemConfigs()).Value);
        var dto = configs.Single();
        Assert.True(dto.HasApiKey);
        Assert.Null(dto.KeyHint);
    }

    [Fact]
    public async Task CreateSystemConfig_WithoutApiKey_LeavesApiKeyNull_And_HasApiKeyIsFalse()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var request = new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Claude Test",
            Provider = "Anthropic",
            ModelId = "claude-4",
            IsEnabled = true,
            ApiKey = null
        };

        var result = await controller.CreateSystemConfig(request, TestContext.Current.CancellationToken);
        Assert.IsType<OkObjectResult>(result);

        var saved = await db.SystemAiApiConfigurations.FirstOrDefaultAsync(ct);
        Assert.NotNull(saved);
        Assert.Null(saved.EncryptedApiKey);
        Assert.Null(saved.ApiKeyNonce);
        Assert.Null(saved.ApiKeyTag);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First();
        Assert.False(dto.HasApiKey);
    }

    [Fact]
    public async Task UpdateSystemConfig_WithNewApiKey_ReEncryptsAndUpdatesFields()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var (oldCiphertext, oldNonce, oldTag) = crypto.Encrypt("google-old-api-0000", "SYSTEM_API_KEY");
        var initial = new SystemAiApiConfiguration
        {
            DisplayName = "Initial Config",
            Provider = "Google",
            ModelId = "gemini-3-flash",
            IsEnabled = true,
            OrderIndex = 0,
            EncryptedApiKey = oldCiphertext,
            ApiKeyNonce = oldNonce,
            ApiKeyTag = oldTag,
            KeyHint = "0000"
        };
        db.SystemAiApiConfigurations.Add(initial);
        await db.SaveChangesAsync(ct);

        var updateRequest = new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Initial Config",
            Provider = "Google",
            ModelId = "gemini-3-flash",
            IsEnabled = true,
            ApiKey = "google-new-api-key"
        };

        var updateResult = await controller.UpdateSystemConfig(initial.Id, updateRequest, TestContext.Current.CancellationToken);
        Assert.IsType<OkResult>(updateResult);

        var updated = await ReloadAsync(db, initial.Id);
        Assert.NotNull(updated);
        Assert.False(string.IsNullOrWhiteSpace(updated.EncryptedApiKey));
        Assert.False(string.IsNullOrWhiteSpace(updated.ApiKeyNonce));
        Assert.False(string.IsNullOrWhiteSpace(updated.ApiKeyTag));

        var decrypted = crypto.Decrypt(updated.EncryptedApiKey!, updated.ApiKeyNonce!, updated.ApiKeyTag!, "SYSTEM_API_KEY");
        Assert.Equal("google-new-api-key", decrypted);
        Assert.Equal("-key", updated.KeyHint);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First();
        Assert.True(dto.HasApiKey);
        Assert.Equal("-key", dto.KeyHint);
    }

    [Fact]
    public async Task UpdateSystemConfig_WithEmptyApiKey_ClearsApiKeyFields()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var (ciphertext, nonce, tag) = crypto.Encrypt("initial-key", "SYSTEM_API_KEY");
        var initial = new SystemAiApiConfiguration
        {
            DisplayName = "Existing Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            OrderIndex = 0,
            EncryptedApiKey = ciphertext,
            ApiKeyNonce = nonce,
            ApiKeyTag = tag,
            KeyHint = "-key"
        };
        db.SystemAiApiConfigurations.Add(initial);
        await db.SaveChangesAsync(ct);

        var updateRequest = new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Existing Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            ApiKey = "   " // Whitespace to clear
        };

        var updateResult = await controller.UpdateSystemConfig(initial.Id, updateRequest, TestContext.Current.CancellationToken);
        Assert.IsType<OkResult>(updateResult);

        var updated = await ReloadAsync(db, initial.Id);
        Assert.NotNull(updated);
        Assert.Null(updated.EncryptedApiKey);
        Assert.Null(updated.ApiKeyNonce);
        Assert.Null(updated.ApiKeyTag);
        Assert.Null(updated.KeyHint);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First();
        Assert.False(dto.HasApiKey);
        Assert.Null(dto.KeyHint);
    }

    [Fact]
    public async Task UpdateSystemConfig_WithNullApiKey_RetainsExistingKey()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var (ciphertext, nonce, tag) = crypto.Encrypt("original-preserved-key", "SYSTEM_API_KEY");
        var initial = new SystemAiApiConfiguration
        {
            DisplayName = "Original Name",
            Provider = "Anthropic",
            ModelId = "claude-4",
            IsEnabled = true,
            OrderIndex = 0,
            EncryptedApiKey = ciphertext,
            ApiKeyNonce = nonce,
            ApiKeyTag = tag,
            KeyHint = "-key"
        };
        db.SystemAiApiConfigurations.Add(initial);
        await db.SaveChangesAsync(ct);

        var updateRequest = new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Updated Name",
            Provider = "Anthropic",
            ModelId = "claude-4",
            IsEnabled = true,
            ApiKey = null // null means do not modify key
        };

        var updateResult = await controller.UpdateSystemConfig(initial.Id, updateRequest, TestContext.Current.CancellationToken);
        Assert.IsType<OkResult>(updateResult);

        var updated = await ReloadAsync(db, initial.Id);
        Assert.NotNull(updated);
        Assert.Equal("Updated Name", updated.DisplayName);
        Assert.Equal(ciphertext, updated.EncryptedApiKey);
        Assert.Equal(nonce, updated.ApiKeyNonce);
        Assert.Equal(tag, updated.ApiKeyTag);

        var decrypted = crypto.Decrypt(updated.EncryptedApiKey!, updated.ApiKeyNonce!, updated.ApiKeyTag!, "SYSTEM_API_KEY");
        Assert.Equal("original-preserved-key", decrypted);
        Assert.Equal("-key", updated.KeyHint);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First();
        Assert.True(dto.HasApiKey);
        Assert.Equal("-key", dto.KeyHint);
    }

    [Fact]
    public async Task CreateSystemConfig_WithCustomPricing_PersistsOverrides_AndReturnsEffectivePricing()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var request = new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Custom Pricing Config",
            Provider = "OpenAI",
            ModelId = "gpt-5.6",
            IsEnabled = true,
            PricingMode = "custom",
            InputPricePerMillion = 3.50m,
            OutputPricePerMillion = 12.00m,
            CachedInputPricePerMillion = 0.50m
        };

        var result = await controller.CreateSystemConfig(request, TestContext.Current.CancellationToken);
        Assert.IsType<OkObjectResult>(result);

        var saved = await db.SystemAiApiConfigurations.FirstOrDefaultAsync(c => c.DisplayName == "Custom Pricing Config", ct);
        Assert.NotNull(saved);
        Assert.Equal("custom", saved.PricingMode);
        Assert.Equal(3.50m, saved.InputPricePerMillion);
        Assert.Equal(12.00m, saved.OutputPricePerMillion);
        Assert.Equal(0.50m, saved.CachedInputPricePerMillion);

        var listResult = await controller.GetSystemConfigs();
        var okList = Assert.IsType<OkObjectResult>(listResult);
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First(c => c.DisplayName == "Custom Pricing Config");
        Assert.Equal("custom", dto.PricingMode);
        Assert.Equal(3.50m, dto.EffectiveInputPricePerMillion);
        Assert.Equal(12.00m, dto.EffectiveOutputPricePerMillion);
        Assert.Equal(0.50m, dto.EffectiveCachedInputPricePerMillion);
        Assert.Equal("custom", dto.PricingSource);
    }

    /// <summary>A catalog card whose schedule changes only the two cache rates, as Gemini 4's does.</summary>
    private sealed class ScheduledCacheRatesPricingService : ModelPricingService
    {
        public ScheduledCacheRatesPricingService()
            : base(new ModelMetadataService(), new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options))
        {
        }

        public override ModelPricing? ResolveDefault(string? provider, string? modelId, DateOnly? today = null) =>
            new(3.00m, 15.00m, 0.15m,
                Source: ModelPricingSource.Catalog,
                AsOf: "2026-11-19",
                ScheduledChange: new ScheduledPricingChange(new DateOnly(2027, 1, 12), null, null, 0.30m, 3.75m, "note", null, null));
    }

    [Fact]
    public async Task GetSystemConfigs_CatalogPricedConfig_CarriesScheduledCacheRates()
    {
        var (controller, _, _) = CreateTestController(new ScheduledCacheRatesPricingService());

        var request = new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Scheduled Cache Rates",
            Provider = "Google",
            ModelId = "gemini-4-neon",
            IsEnabled = true
        };
        Assert.IsType<OkObjectResult>(await controller.CreateSystemConfig(request, TestContext.Current.CancellationToken));

        var okList = Assert.IsType<OkObjectResult>(await controller.GetSystemConfigs());
        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(okList.Value);
        var dto = configs.First(c => c.DisplayName == "Scheduled Cache Rates");
        Assert.Equal("catalog", dto.PricingSource);
        Assert.Equal("2027-01-12", dto.PricingScheduledChangeFrom);
        Assert.Equal(0.30m, dto.PricingScheduledChangeCachedInputPricePerMillion);
        Assert.Equal(3.75m, dto.PricingScheduledChangeCacheWritePricePerMillion);
        Assert.Null(dto.PricingScheduledChangeInputPricePerMillion);
        Assert.Null(dto.PricingScheduledChangeOutputPricePerMillion);
    }

    public static TheoryData<decimal?, decimal?, string> InvalidCustomPricing => new()
    {
        { -1.00m, 10.00m, "Prices cannot be negative." },
        { 2.50m, null, "Custom pricing requires both input and output prices per million." }
    };

    [Theory]
    [MemberData(nameof(InvalidCustomPricing))]
    public async Task CreateSystemConfig_WithInvalidCustomPricing_ReturnsBadRequest(decimal? input, decimal? output, string message)
    {
        var (controller, _, _) = CreateTestController();

        var request = new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Invalid Custom Pricing",
            Provider = "OpenAI",
            ModelId = "gpt-5.6",
            IsEnabled = true,
            PricingMode = "custom",
            InputPricePerMillion = input,
            OutputPricePerMillion = output
        };

        var result = await controller.CreateSystemConfig(request, TestContext.Current.CancellationToken);
        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(message, badRequest.Value);
    }

    [Fact]
    public async Task UpdateSystemConfig_WithCustomPricing_UpdatesFields()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var initial = new SystemAiApiConfiguration
        {
            DisplayName = "Initial Default Config",
            Provider = "Anthropic",
            ModelId = "claude-sonnet-4-6",
            IsEnabled = true,
            OrderIndex = 0,
            PricingMode = "default"
        };
        db.SystemAiApiConfigurations.Add(initial);
        await db.SaveChangesAsync(ct);

        var updateRequest = new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Initial Default Config",
            Provider = "Anthropic",
            ModelId = "claude-sonnet-4-6",
            IsEnabled = true,
            PricingMode = "custom",
            InputPricePerMillion = 4.00m,
            OutputPricePerMillion = 18.00m,
            CachedInputPricePerMillion = 0.40m
        };

        var updateResult = await controller.UpdateSystemConfig(initial.Id, updateRequest, TestContext.Current.CancellationToken);
        Assert.IsType<OkResult>(updateResult);

        var updated = await ReloadAsync(db, initial.Id);
        Assert.NotNull(updated);
        Assert.Equal("custom", updated.PricingMode);
        Assert.Equal(4.00m, updated.InputPricePerMillion);
        Assert.Equal(18.00m, updated.OutputPricePerMillion);
        Assert.Equal(0.40m, updated.CachedInputPricePerMillion);
    }

    [Fact]
    public async Task UpdateSystemConfig_WithNegativePrice_ReturnsBadRequest()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var initial = new SystemAiApiConfiguration
        {
            DisplayName = "Initial Config",
            Provider = "OpenAI",
            ModelId = "gpt-5.6",
            IsEnabled = true,
            OrderIndex = 0
        };
        db.SystemAiApiConfigurations.Add(initial);
        await db.SaveChangesAsync(ct);

        var updateRequest = new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Initial Config",
            Provider = "OpenAI",
            ModelId = "gpt-5.6",
            IsEnabled = true,
            PricingMode = "custom",
            InputPricePerMillion = 2.00m,
            OutputPricePerMillion = -5.00m
        };

        var updateResult = await controller.UpdateSystemConfig(initial.Id, updateRequest, TestContext.Current.CancellationToken);
        var badRequest = Assert.IsType<BadRequestObjectResult>(updateResult);
        Assert.Equal("Prices cannot be negative.", badRequest.Value);
    }

    // -- Deleting a configuration ---------------------------------------------------------------

    private static async Task<SystemAiApiConfiguration> AddConfigAsync(ApplicationDbContext db)
    {
        var config = new SystemAiApiConfiguration { DisplayName = "Doomed Model", Provider = "OpenAI", ModelId = "gpt-doomed", IsEnabled = true, ModelRole = 7 };
        db.SystemAiApiConfigurations.Add(config);
        await db.SaveChangesAsync();
        return config;
    }

    private static async Task<BenchmarkRun> AddRunAsync(ApplicationDbContext db, long configId, BenchmarkRunStatus status)
    {
        var run = new BenchmarkRun
        {
            SuiteName = "Sokoban basics",
            Status = status,
            TestedModelConfigurationId = configId,
            AssessorModelConfigurationId = configId,
            TestedModelSnapshot = Overseer.Tests.Helpers.BenchmarkModelSnapshots.Model(provider: "OpenAI", modelId: "gpt-doomed", displayName: "Doomed Model"),
            AssessorModelSnapshot = Overseer.Tests.Helpers.BenchmarkModelSnapshots.Model(provider: "OpenAI", modelId: "gpt-doomed", displayName: "Doomed Model")
        };
        db.BenchmarkRuns.Add(run);
        await db.SaveChangesAsync();
        return run;
    }

    [Fact]
    public async Task DeleteSystemConfig_Unreferenced_DeletesIt()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddConfigAsync(db);

        Assert.IsType<OkResult>(await controller.DeleteSystemConfig(config.Id));

        Assert.False(await db.SystemAiApiConfigurations.AnyAsync(c => c.Id == config.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteSystemConfig_ReturnsUsersWhoChoseItForTitles_ToDefault()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        var doomed = await AddConfigAsync(db);
        var kept = await AddConfigAsync(db);
        db.UserAiSettings.AddRange(
            new UserAiSettings { AspNetUserId = "title-user-1", TitleGenerationSystemModelId = doomed.Id },
            new UserAiSettings { AspNetUserId = "title-user-2", TitleGenerationSystemModelId = doomed.Id },
            new UserAiSettings { AspNetUserId = "title-user-3", TitleGenerationSystemModelId = kept.Id });
        await db.SaveChangesAsync(ct);

        Assert.IsType<OkResult>(await controller.DeleteSystemConfig(doomed.Id));

        var titleModels = await db.UserAiSettings.AsNoTracking()
            .ToDictionaryAsync(s => s.AspNetUserId, s => s.TitleGenerationSystemModelId, ct);
        Assert.Null(titleModels["title-user-1"]);
        Assert.Null(titleModels["title-user-2"]);
        Assert.Equal(kept.Id, titleModels["title-user-3"]);
    }

    [Fact]
    public async Task DeleteSystemConfig_UsedByACompletedRun_Succeeds_AndLeavesTheRunsHistoryIntact()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddConfigAsync(db);
        var run = await AddRunAsync(db, config.Id, BenchmarkRunStatus.Completed);
        long testedSnapshotId = run.TestedModelSnapshotId;

        Assert.IsType<OkResult>(await controller.DeleteSystemConfig(config.Id));

        db.ChangeTracker.Clear();
        var reloaded = await db.BenchmarkRuns.SingleAsync(r => r.Id == run.Id, TestContext.Current.CancellationToken);
        Assert.Equal(config.Id, reloaded.TestedModelConfigurationId);
        Assert.Equal(config.Id, reloaded.AssessorModelConfigurationId);
        Assert.Equal(testedSnapshotId, reloaded.TestedModelSnapshotId);
        Assert.Equal("gpt-doomed", reloaded.TestedModelSnapshot.ModelId);
        Assert.Equal("Doomed Model", reloaded.AssessorModelSnapshot.DisplayName);
    }

    [Fact]
    public async Task DeleteSystemConfig_UsedByARunningRun_IsRefusedWithItsBlockers()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddConfigAsync(db);
        var run = await AddRunAsync(db, config.Id, BenchmarkRunStatus.Running);

        var conflict = Assert.IsType<ConflictObjectResult>(await controller.DeleteSystemConfig(config.Id));

        var blockers = Assert.IsType<List<SystemConfigBlockerDto>>(conflict.Value!.GetType().GetProperty("blockers")!.GetValue(conflict.Value));
        var blocker = Assert.Single(blockers);
        Assert.Equal(run.Id, blocker.RunId);
        Assert.Equal(new[] { "model under test", "assessor" }, blocker.Roles);
        Assert.True(await db.SystemAiApiConfigurations.AnyAsync(c => c.Id == config.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeletionCheck_CountsWhatADeleteKeepsAndRemoves()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddConfigAsync(db);
        await AddRunAsync(db, config.Id, BenchmarkRunStatus.Completed);
        db.UserSystemAiApiConfigurations.Add(new UserSystemAiApiConfiguration { AspNetUserId = "u1", SystemAiApiConfigurationId = config.Id });
        db.GroupSystemAiApiConfigurations.Add(new GroupSystemAiApiConfiguration { GroupId = 1, SystemAiApiConfigurationId = config.Id });
        db.UserSystemModelConfidentialTrusts.Add(new UserSystemModelConfidentialTrust { AspNetUserId = "u1", SystemAiApiConfigurationId = config.Id, UserTrustsForConfidential = true });
        db.UserSystemModelConfidentialTrusts.Add(new UserSystemModelConfidentialTrust { AspNetUserId = "u2", SystemAiApiConfigurationId = config.Id });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ok = Assert.IsType<OkObjectResult>(await controller.GetSystemConfigDeletionCheck(config.Id, TestContext.Current.CancellationToken));
        var check = Assert.IsType<SystemConfigDeletionCheckDto>(ok.Value);

        Assert.True(check.CanDelete);
        Assert.Equal("Doomed Model", check.DisplayName);
        Assert.Equal(1, check.BenchmarkRunReferenceCount);
        Assert.Equal(1, check.UserAssignmentCount);
        Assert.Equal(1, check.GroupAssignmentCount);
        Assert.Equal(2, check.ConfidentialTrustCount);
        Assert.Equal(0, check.StoppedSeriesCount);
    }

    [Fact]
    public async Task DeleteSystemConfig_KeepsItsUsageAndErrorLogs_AndErrorsStillListUnderTheCopiedName()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddConfigAsync(db);
        var configService = new SystemAiConfigService(db, NullLogger<SystemAiConfigService>.Instance);
        await configService.RecordErrorAsync(config.Id, new string('x', 3000));
        db.SystemAiUsageLogs.Add(new SystemAiUsageLog
        {
            SystemAiApiConfigurationId = config.Id, AspNetUserId = "u1", Provider = "OpenAI", ModelId = "gpt-doomed",
            ModelDisplayName = "Doomed Model", TimestampUtc = DateTime.UtcNow, InputTokens = 10, OutputTokens = 5
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.IsType<OkResult>(await controller.DeleteSystemConfig(config.Id));

        Assert.Equal(1, await db.SystemAiUsageLogs.CountAsync(l => l.SystemAiApiConfigurationId == config.Id, TestContext.Current.CancellationToken));
        var errorLog = await db.SystemAiErrorLogs.SingleAsync(l => l.SystemAiApiConfigurationId == config.Id, TestContext.Current.CancellationToken);
        Assert.Equal(2048, errorLog.ErrorMessage!.Length);

        var errors = Assert.IsAssignableFrom<IEnumerable<SystemAiErrorLogDto>>(Assert.IsType<OkObjectResult>(await controller.GetErrors()).Value);
        Assert.Equal("Doomed Model", Assert.Single(errors).ConfigurationName);
    }

    // -- Default API keys -----------------------------------------------------------------------

    private const string OpenAiDefaultKey = "test-key-not-real-0001";
    private const string AnthropicDefaultKey = "test-key-not-real-0002";

    private static async Task SeedDefaultKeyAsync(ApplicationDbContext db, CryptoService crypto, string provider, string apiKey)
    {
        var (ciphertext, nonce, tag) = crypto.Encrypt(apiKey, "SYSTEM_DEFAULT_API_KEY:" + provider);
        db.SystemDefaultApiKeys.Add(new SystemDefaultApiKey
        {
            Provider = provider,
            EncryptedApiKey = ciphertext,
            ApiKeyNonce = nonce,
            ApiKeyTag = tag,
            KeyHint = apiKey[^4..]
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static string DecryptConfigKey(CryptoService crypto, SystemAiApiConfiguration config)
        => crypto.Decrypt(config.EncryptedApiKey!, config.ApiKeyNonce!, config.ApiKeyTag!, "SYSTEM_API_KEY");

    private static async Task<SystemAiApiConfiguration> CreateDefaultKeyConfigAsync(
        AdminController controller, ApplicationDbContext db, string provider)
    {
        var result = await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = provider,
            ModelId = "model-x",
            IsEnabled = true,
            UseDefaultApiKey = true
        }, TestContext.Current.CancellationToken);
        Assert.IsType<OkObjectResult>(result);
        return await db.SystemAiApiConfigurations.SingleAsync(
            c => c.DisplayName == "Default Key Config", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateSystemConfig_WithDefaultKey_StoresACopyOfTheDefaultKey_AndIgnoresTheRequestKey()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        await SeedDefaultKeyAsync(db, crypto, "OpenAI", OpenAiDefaultKey);

        var result = await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            UseDefaultApiKey = true,
            ApiKey = "test-key-not-real-ignored"
        }, ct);
        Assert.IsType<OkObjectResult>(result);

        var saved = await db.SystemAiApiConfigurations.SingleAsync(ct);
        Assert.True(saved.UseDefaultApiKey);
        Assert.Equal(OpenAiDefaultKey, DecryptConfigKey(crypto, saved));
        Assert.Equal("0001", saved.KeyHint);

        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(
            Assert.IsType<OkObjectResult>(await controller.GetSystemConfigs()).Value);
        var dto = configs.Single();
        Assert.True(dto.UseDefaultApiKey);
        Assert.True(dto.HasApiKey);
        Assert.Equal("0001", dto.KeyHint);
    }

    [Fact]
    public async Task CreateSystemConfig_WithDefaultKey_WhenNoneIsStored_ReturnsBadRequest()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        var result = await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            UseDefaultApiKey = true
        }, ct);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("There is no default OpenAI key. Add one with API Keys in System Configs, or choose Custom.", badRequest.Value);
        Assert.False(await db.SystemAiApiConfigurations.AnyAsync(ct));
    }

    [Fact]
    public async Task CreateSystemConfig_WithDefaultKey_AndABaseUrl_ReturnsBadRequest()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        await SeedDefaultKeyAsync(db, crypto, "OpenAI", OpenAiDefaultKey);

        var result = await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "OpenAI",
            ModelId = "gpt-5",
            IsEnabled = true,
            UseDefaultApiKey = true,
            BaseUrl = "https://llm.example.com/v1"
        }, ct);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("A default key works only with the provider's own endpoint.", badRequest.Value);
        Assert.False(await db.SystemAiApiConfigurations.AnyAsync(ct));
    }

    [Fact]
    public async Task UpdateSystemConfig_FromDefaultToCustom_WithoutAKey_ClearsTheCopy()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        await SeedDefaultKeyAsync(db, crypto, "OpenAI", OpenAiDefaultKey);
        var config = await CreateDefaultKeyConfigAsync(controller, db, "OpenAI");

        var result = await controller.UpdateSystemConfig(config.Id, new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "OpenAI",
            ModelId = "model-x",
            IsEnabled = true,
            UseDefaultApiKey = false,
            ApiKey = null
        }, ct);
        Assert.IsType<OkResult>(result);

        var updated = await ReloadAsync(db, config.Id);
        Assert.False(updated.UseDefaultApiKey);
        Assert.Null(updated.EncryptedApiKey);
        Assert.Null(updated.ApiKeyNonce);
        Assert.Null(updated.ApiKeyTag);
        Assert.Null(updated.KeyHint);
    }

    [Fact]
    public async Task UpdateSystemConfig_FromDefaultToCustom_WithAKey_StoresThatKey()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        await SeedDefaultKeyAsync(db, crypto, "OpenAI", OpenAiDefaultKey);
        var config = await CreateDefaultKeyConfigAsync(controller, db, "OpenAI");

        var result = await controller.UpdateSystemConfig(config.Id, new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "OpenAI",
            ModelId = "model-x",
            IsEnabled = true,
            UseDefaultApiKey = false,
            ApiKey = "test-key-not-real-custom"
        }, ct);
        Assert.IsType<OkResult>(result);

        var updated = await ReloadAsync(db, config.Id);
        Assert.False(updated.UseDefaultApiKey);
        Assert.Equal("test-key-not-real-custom", DecryptConfigKey(crypto, updated));
    }

    [Fact]
    public async Task UpdateSystemConfig_ProviderChangeOnADefaultConfig_CopiesTheNewProvidersDefaultKey()
    {
        var (controller, db, crypto) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        await SeedDefaultKeyAsync(db, crypto, "OpenAI", OpenAiDefaultKey);
        await SeedDefaultKeyAsync(db, crypto, "Anthropic", AnthropicDefaultKey);
        var config = await CreateDefaultKeyConfigAsync(controller, db, "OpenAI");
        Assert.Equal(OpenAiDefaultKey, DecryptConfigKey(crypto, config));

        var result = await controller.UpdateSystemConfig(config.Id, new UpdateSystemAiApiConfigurationRequest
        {
            DisplayName = "Default Key Config",
            Provider = "Anthropic",
            ModelId = "model-x",
            IsEnabled = true,
            UseDefaultApiKey = true
        }, ct);
        Assert.IsType<OkResult>(result);

        var updated = await ReloadAsync(db, config.Id);
        Assert.True(updated.UseDefaultApiKey);
        Assert.Equal("Anthropic", updated.Provider);
        Assert.Equal(AnthropicDefaultKey, DecryptConfigKey(crypto, updated));
    }

    // -- Model availability and resolution ------------------------------------------------------

    private static async Task<SystemAiApiConfiguration> AddGoogleConfigAsync(
        ApplicationDbContext db, string modelId, string? catalogMode = ModelCatalogModes.Catalog, string? baseUrl = null, string displayName = "Gemini 3.7 Flash")
    {
        var config = new SystemAiApiConfiguration
        {
            DisplayName = displayName,
            DisplayNameMode = DisplayNameModes.ModelName,
            Provider = "Google",
            ModelId = modelId,
            ThinkingLevel = "high",
            BaseUrl = baseUrl,
            ModelCatalogMode = catalogMode,
            IsEnabled = true,
            ModelRole = 7
        };
        db.SystemAiApiConfigurations.Add(config);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return config;
    }

    private static UpdateSystemAiApiConfigurationRequest UpdateRequestFor(SystemAiApiConfiguration config, string modelId, string displayName) => new()
    {
        DisplayName = displayName,
        DisplayNameMode = DisplayNameModes.Custom,
        Provider = config.Provider,
        ModelId = modelId,
        IsEnabled = true,
        ModelRole = 7
    };

    private static async Task<SystemAiApiConfiguration> ReloadAsync(ApplicationDbContext db, long id)
    {
        db.ChangeTracker.Clear();
        return await db.SystemAiApiConfigurations.SingleAsync(c => c.Id == id, TestContext.Current.CancellationToken);
    }

    private static List<SystemConfigBlockerDto> BlockersOf(ConflictObjectResult conflict)
        => Assert.IsType<List<SystemConfigBlockerDto>>(conflict.Value!.GetType().GetProperty("blockers")!.GetValue(conflict.Value));

    [Fact]
    public async Task GetSystemConfigs_CarriesTheCatalogModeAndModelAvailability()
    {
        var (controller, db, _) = CreateTestController();
        var retired = await AddGoogleConfigAsync(db, "gemini-3.7-flash");
        var gateway = await AddGoogleConfigAsync(db, "gemini-3.7-flash", baseUrl: "https://llm.example.com/v1", displayName: "Gateway");
        var custom = await AddGoogleConfigAsync(db, "my-tuned-flash", ModelCatalogModes.Custom, displayName: "Tuned");
        var legacy = await AddGoogleConfigAsync(db, "gemini-3.8-flash", catalogMode: null, displayName: "Legacy");

        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(
            Assert.IsType<OkObjectResult>(await controller.GetSystemConfigs()).Value).ToList();

        var retiredDto = configs.Single(c => c.Id == retired.Id);
        Assert.Equal("retired", retiredDto.ModelAvailability?.Status);
        Assert.Equal("gemini-3.8-flash", retiredDto.ModelAvailability?.Replacement?.ModelId);
        Assert.Equal("customEndpoint", configs.Single(c => c.Id == gateway.Id).ModelAvailability?.Status);

        var customDto = configs.Single(c => c.Id == custom.Id);
        Assert.Equal(ModelCatalogModes.Custom, customDto.ModelCatalogMode);
        Assert.Equal("custom", customDto.ModelAvailability?.Status);
        Assert.NotNull(customDto.ModelAvailability?.SuggestedCustom);

        var legacyDto = configs.Single(c => c.Id == legacy.Id);
        Assert.Equal(ModelCatalogModes.Catalog, legacyDto.ModelCatalogMode);
        Assert.Equal("available", legacyDto.ModelAvailability?.Status);
    }

    /// <summary>A Google catalog model ID whose release date the catalog declares, and that date.</summary>
    private static (string ModelId, string ReleaseDate) GoogleModelWithReleaseDate()
    {
        var metadata = new ModelMetadataService();
        var modelId = metadata.GetCatalogTargets("Google")
            .Select(t => t.ModelId)
            .First(id => metadata.GetReleaseDate("Google", id) != null);
        return (modelId, metadata.GetReleaseDate("Google", modelId)!);
    }

    [Fact]
    public async Task GetSystemConfigs_CarriesTheCatalogReleaseDate_AndNullForAModelOutsideTheCatalog()
    {
        var (controller, db, _) = CreateTestController();
        var (modelId, releaseDate) = GoogleModelWithReleaseDate();
        var catalogued = await AddGoogleConfigAsync(db, modelId, displayName: "Catalogued");
        var madeUp = await AddGoogleConfigAsync(db, "made-up-model-x", ModelCatalogModes.Custom, displayName: "Made Up");

        var configs = Assert.IsAssignableFrom<IEnumerable<SystemAiApiConfigurationDto>>(
            Assert.IsType<OkObjectResult>(await controller.GetSystemConfigs()).Value).ToList();

        Assert.False(string.IsNullOrEmpty(releaseDate));
        Assert.Equal(releaseDate, configs.Single(c => c.Id == catalogued.Id).ReleaseDate);
        Assert.Null(configs.Single(c => c.Id == madeUp.Id).ReleaseDate);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_DryRunSwitch_CarriesTheTargetsReleaseDate()
    {
        var (controller, db, _) = CreateTestController();
        var (modelId, releaseDate) = GoogleModelWithReleaseDate();
        var config = await AddGoogleConfigAsync(db, "made-up-model-x", ModelCatalogModes.Custom, displayName: "Made Up");

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = modelId, DryRun = true },
            TestContext.Current.CancellationToken));

        var dto = Assert.IsType<SystemAiApiConfigurationDto>(Assert.IsType<ModelResolutionResult>(ok.Value).Model);
        Assert.Equal(modelId, dto.ModelId);
        Assert.Equal(releaseDate, dto.ReleaseDate);
    }

    [Fact]
    public async Task CreateSystemConfig_DerivesCustomForAnUncataloguedId_AndCatalogForACataloguedOne()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;

        foreach (var (name, modelId) in new[] { ("Uncatalogued", "my-tuned-flash"), ("Catalogued", "gemini-3.8-flash") })
        {
            Assert.IsType<OkObjectResult>(await controller.CreateSystemConfig(new CreateSystemAiApiConfigurationRequest
            {
                DisplayName = name,
                Provider = "Google",
                ModelId = modelId,
                IsEnabled = true,
                ModelRole = 7
            }, ct));
        }

        Assert.Equal(ModelCatalogModes.Custom, (await db.SystemAiApiConfigurations.SingleAsync(c => c.DisplayName == "Uncatalogued", ct)).ModelCatalogMode);
        Assert.Equal(ModelCatalogModes.Catalog, (await db.SystemAiApiConfigurations.SingleAsync(c => c.DisplayName == "Catalogued", ct)).ModelCatalogMode);
    }

    [Fact]
    public async Task UpdateSystemConfig_ReDerivesTheCatalogModeOnlyWhenTheModelChanges()
    {
        var (controller, db, _) = CreateTestController();
        var ct = TestContext.Current.CancellationToken;
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");

        Assert.IsType<OkResult>(await controller.UpdateSystemConfig(config.Id, UpdateRequestFor(config, "gemini-3.7-flash", "Renamed"), ct));
        var renamed = await ReloadAsync(db, config.Id);
        Assert.Equal("Renamed", renamed.DisplayName);
        Assert.Equal(ModelCatalogModes.Catalog, renamed.ModelCatalogMode);

        Assert.IsType<OkResult>(await controller.UpdateSystemConfig(config.Id, UpdateRequestFor(config, "my-tuned-flash", "Renamed"), ct));
        Assert.Equal(ModelCatalogModes.Custom, (await ReloadAsync(db, config.Id)).ModelCatalogMode);

        Assert.IsType<OkResult>(await controller.UpdateSystemConfig(config.Id, UpdateRequestFor(config, "gemini-3.8-flash", "Renamed"), ct));
        Assert.Equal(ModelCatalogModes.Catalog, (await ReloadAsync(db, config.Id)).ModelCatalogMode);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_Switch_MovesTheConfigurationToTheCatalogModel()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-3.8-flash" },
            TestContext.Current.CancellationToken));

        var result = Assert.IsType<ModelResolutionResult>(ok.Value);
        Assert.Contains(result.Changes, c => c.Field == "Model" && c.To == "gemini-3.8-flash");
        Assert.Empty(result.Blockers);
        var dto = Assert.IsType<SystemAiApiConfigurationDto>(result.Model);
        Assert.Equal("gemini-3.8-flash", dto.ModelId);
        Assert.Equal("available", dto.ModelAvailability?.Status);

        var saved = await ReloadAsync(db, config.Id);
        Assert.Equal("gemini-3.8-flash", saved.ModelId);
        Assert.Equal("Gemini 3.8 Flash", saved.DisplayName);
        Assert.Equal(ModelCatalogModes.Catalog, saved.ModelCatalogMode);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_KeepCustom_SavesTheCustomLimitsAndPrices()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest
            {
                Action = ModelResolutionActions.KeepCustom,
                MaxOutputTokens = 65536,
                InputPricePerMillion = 0.75m,
                OutputPricePerMillion = 3.75m
            },
            TestContext.Current.CancellationToken));

        Assert.Equal("custom", Assert.IsType<SystemAiApiConfigurationDto>(Assert.IsType<ModelResolutionResult>(ok.Value).Model).ModelAvailability?.Status);

        var saved = await ReloadAsync(db, config.Id);
        Assert.Equal("gemini-3.7-flash", saved.ModelId);
        Assert.Equal(ModelCatalogModes.Custom, saved.ModelCatalogMode);
        Assert.Equal(65536, saved.MaxOutputTokens);
        Assert.Equal(PricingModes.Custom, saved.PricingMode);
        Assert.Equal(0.75m, saved.InputPricePerMillion);
        Assert.Equal(3.75m, saved.OutputPricePerMillion);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_DryRun_ReturnsTheChangedConfiguration_AndSavesNothing()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-3.8-flash", DryRun = true },
            TestContext.Current.CancellationToken));

        var result = Assert.IsType<ModelResolutionResult>(ok.Value);
        Assert.Equal("gemini-3.8-flash", Assert.IsType<SystemAiApiConfigurationDto>(result.Model).ModelId);

        var unchanged = await ReloadAsync(db, config.Id);
        Assert.Equal("gemini-3.7-flash", unchanged.ModelId);
        Assert.Equal("Gemini 3.7 Flash", unchanged.DisplayName);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_UnknownId_IsNotFound()
    {
        var (controller, _, _) = CreateTestController();

        var result = await controller.ResolveSystemConfigModel(424242,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-3.8-flash" },
            TestContext.Current.CancellationToken);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_ATargetOutsideTheCatalog_IsABadRequest()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");

        var result = await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-9-ultra" },
            TestContext.Current.CancellationToken);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var message = Assert.IsType<string>(badRequest.Value!.GetType().GetProperty("message")!.GetValue(badRequest.Value));
        Assert.Contains("gemini-9-ultra", message);
        Assert.Equal("gemini-3.7-flash", (await ReloadAsync(db, config.Id)).ModelId);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_SwitchWhileARunIsRunning_IsAConflictWithItsBlockers()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");
        var run = await AddRunAsync(db, config.Id, BenchmarkRunStatus.Running);

        var conflict = Assert.IsType<ConflictObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-3.8-flash" },
            TestContext.Current.CancellationToken));

        var blocker = Assert.Single(BlockersOf(conflict));
        Assert.Equal(run.Id, blocker.RunId);
        Assert.NotNull(conflict.Value!.GetType().GetProperty("message")!.GetValue(conflict.Value));
        Assert.Equal("gemini-3.7-flash", (await ReloadAsync(db, config.Id)).ModelId);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_DryRunSwitchWhileARunIsRunning_ListsTheBlockers()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");
        var run = await AddRunAsync(db, config.Id, BenchmarkRunStatus.Running);

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.Switch, TargetModelId = "gemini-3.8-flash", DryRun = true },
            TestContext.Current.CancellationToken));

        var blocker = Assert.Single(Assert.IsType<ModelResolutionResult>(ok.Value).Blockers);
        Assert.Equal(run.Id, blocker.RunId);
        Assert.Equal("gemini-3.7-flash", (await ReloadAsync(db, config.Id)).ModelId);
    }

    [Fact]
    public async Task ResolveSystemConfigModel_KeepCustomWhileARunIsRunning_IsAllowed()
    {
        var (controller, db, _) = CreateTestController();
        var config = await AddGoogleConfigAsync(db, "gemini-3.7-flash");
        await AddRunAsync(db, config.Id, BenchmarkRunStatus.Running);

        var ok = Assert.IsType<OkObjectResult>(await controller.ResolveSystemConfigModel(config.Id,
            new ModelResolutionRequest { Action = ModelResolutionActions.KeepCustom },
            TestContext.Current.CancellationToken));

        Assert.Empty(Assert.IsType<ModelResolutionResult>(ok.Value).Blockers);
        Assert.Equal(ModelCatalogModes.Custom, (await ReloadAsync(db, config.Id)).ModelCatalogMode);
    }
}