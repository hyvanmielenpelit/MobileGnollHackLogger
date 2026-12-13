using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MobileGnollHackLogger.Data;
using Overseer.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Overseer.Tests.UnitTests;

public class SystemAiApiKeyHintBackfillTests
{
    private const string KeyA = "test-key-not-real-0001";
    private const string KeyB = "test-key-not-real-0002";
    private const string KeyC = "test-key-not-real-0003";

    private static (ApplicationDbContext Db, CryptoService Crypto) Create()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);

        var keyBytes = new byte[32];
        keyBytes[0] = 41;
        keyBytes[31] = 7;
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { { "AesEncryptionKey", Convert.ToBase64String(keyBytes) } })
            .Build();

        return (db, new CryptoService(config));
    }

    private static async Task<long> AddConfigAsync(
        ApplicationDbContext db, CryptoService crypto, string name, string? key, string? hint = null, string associatedData = "SYSTEM_API_KEY")
    {
        var config = new SystemAiApiConfiguration
        {
            DisplayName = name,
            Provider = "OpenAI",
            ModelId = "model-" + name,
            IsEnabled = true,
            KeyHint = hint
        };
        if (key != null)
        {
            var (c, n, t) = crypto.Encrypt(key, associatedData);
            config.EncryptedApiKey = c;
            config.ApiKeyNonce = n;
            config.ApiKeyTag = t;
        }
        db.SystemAiApiConfigurations.Add(config);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return config.Id;
    }

    private static async Task<string?> HintOfAsync(ApplicationDbContext db, long id) =>
        (await db.SystemAiApiConfigurations.AsNoTracking().SingleAsync(c => c.Id == id, TestContext.Current.CancellationToken)).KeyHint;

    private static Task<int> RunAsync(ApplicationDbContext db, CryptoService crypto) =>
        SystemAiApiKeyHintBackfill.BackfillAsync(db, crypto, NullLogger.Instance, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Backfill_GivesARowWithAKeyAndNoHintItsLastFour_AndCountsIt()
    {
        var (db, crypto) = Create();
        var id = await AddConfigAsync(db, crypto, "A", KeyA);

        var filled = await RunAsync(db, crypto);

        Assert.Equal(1, filled);
        Assert.Equal("0001", await HintOfAsync(db, id));
    }

    [Fact]
    public async Task Backfill_LeavesARowThatAlreadyHasAHint()
    {
        var (db, crypto) = Create();
        var id = await AddConfigAsync(db, crypto, "A", KeyA, hint: "zz99");

        var filled = await RunAsync(db, crypto);

        Assert.Equal(0, filled);
        Assert.Equal("zz99", await HintOfAsync(db, id));
    }

    [Fact]
    public async Task Backfill_SkipsARowThatDoesNotDecrypt_AndStillFillsTheOthers()
    {
        var (db, crypto) = Create();
        var before = await AddConfigAsync(db, crypto, "Before", KeyA);
        var broken = await AddConfigAsync(db, crypto, "Broken", KeyB, associatedData: "SOME_OTHER_DATA");
        var after = await AddConfigAsync(db, crypto, "After", KeyC);

        var filled = await RunAsync(db, crypto);

        Assert.Equal(2, filled);
        Assert.Equal("0001", await HintOfAsync(db, before));
        Assert.Null(await HintOfAsync(db, broken));
        Assert.Equal("0003", await HintOfAsync(db, after));
    }

    [Fact]
    public async Task Backfill_LeavesARowWithoutAKey_AndARowWithAShortKey_WithoutAHint()
    {
        var (db, crypto) = Create();
        var noKey = await AddConfigAsync(db, crypto, "No key", null);
        var shortKey = await AddConfigAsync(db, crypto, "Short key", "short12");

        var filled = await RunAsync(db, crypto);

        Assert.Equal(0, filled);
        Assert.Null(await HintOfAsync(db, noKey));
        Assert.Null(await HintOfAsync(db, shortKey));
    }
}
