using System.Diagnostics;
using Microsoft.Data.SqlClient;
using MobileGnollHackLogger.Startup;

namespace MobileGnollHackLogger.Tests.Unit;

public class DatabaseStartupWaitTests
{
    [Fact]
    public async Task WaitAsync_ProbeSucceedsAtOnce_ReturnsTrueAfterOneAttempt()
    {
        int attempts = 0;

        bool connected = await DatabaseStartupWait.WaitAsync(_ => { attempts++; return Task.FromResult(true); },
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(10));

        Assert.True(connected);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task WaitAsync_ProbeSucceedsOnThirdAttempt_ReturnsTrue()
    {
        int attempts = 0;

        bool connected = await DatabaseStartupWait.WaitAsync(_ => Task.FromResult(++attempts == 3),
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(10));

        Assert.True(connected);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task WaitAsync_ProbeNeverSucceeds_ReturnsFalseWithinBudgetPlusSlack()
    {
        int attempts = 0;
        var stopwatch = Stopwatch.StartNew();

        bool connected = await DatabaseStartupWait.WaitAsync(_ => { attempts++; return Task.FromResult(false); },
            TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));

        Assert.False(connected);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"The wait took {stopwatch.Elapsed}.");
        Assert.True(attempts > 1, $"Only {attempts} attempt ran.");
    }

    [Fact]
    public async Task WaitAsync_ProbeHonorsCancellation_ReturnsFalse()
    {
        bool connected = await DatabaseStartupWait.WaitAsync(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            },
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10));

        Assert.False(connected);
    }

    [Fact]
    public async Task WaitAsync_ZeroBudget_StillAttemptsOnce()
    {
        int attempts = 0;

        bool connected = await DatabaseStartupWait.WaitAsync(_ => { attempts++; return Task.FromResult(false); },
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10));

        Assert.False(connected);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void BuildProbeConnectionString_DisablesPoolingAndCapsTimeout_KeepsOtherKeys()
    {
        var probe = new SqlConnectionStringBuilder(DatabaseStartupWait.BuildProbeConnectionString(
            @"Server=.\SQLEXPRESS;Database=Db;Trusted_Connection=True;Connect Timeout=30;Encrypt=False"));

        Assert.False(probe.Pooling);
        Assert.Equal(DatabaseStartupWait.ProbeConnectTimeoutSeconds, probe.ConnectTimeout);
        Assert.Equal(@".\SQLEXPRESS", probe.DataSource);
        Assert.Equal("Db", probe.InitialCatalog);
        Assert.True(probe.IntegratedSecurity);
    }

    [Fact]
    public void BuildProbeConnectionString_ShorterTimeout_IsKept()
    {
        var probe = new SqlConnectionStringBuilder(DatabaseStartupWait.BuildProbeConnectionString(
            @"Server=.\SQLEXPRESS;Database=Db;Trusted_Connection=True;Connect Timeout=2"));

        Assert.Equal(2, probe.ConnectTimeout);
    }

    [Fact]
    public async Task SqlServerProbe_NoServer_ReturnsFalseWithoutThrowing()
    {
        var probe = DatabaseStartupWait.SqlServerProbe(
            "Server=tcp:127.0.0.1,1;Database=Db;Integrated Security=True;Connect Timeout=1;Encrypt=False");

        Assert.False(await probe(CancellationToken.None));
    }
}
