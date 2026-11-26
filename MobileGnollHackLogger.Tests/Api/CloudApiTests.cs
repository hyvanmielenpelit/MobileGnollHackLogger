using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MobileGnollHackLogger.Areas.API;
using MobileGnollHackLogger.Data;
using MobileGnollHackLogger.Tests.Helpers;

namespace MobileGnollHackLogger.Tests.Api;

/// <summary>
/// <c>api/cloud/savetransfer/*</c> and <c>api/cloud/replay/*</c> against <see cref="FakeCloudBlobStore"/>. Each test
/// uses its own <c>VersionCompat</c>, so the containers of one test are not another's.
/// </summary>
public class CloudApiTests : IClassFixture<CloudApiTests.CloudFactory>
{
    private const string SaveTransferList = "/api/cloud/savetransfer/list";
    private const string SaveTransferAccess = "/api/cloud/savetransfer/access";
    private const string ReplayList = "/api/cloud/replay/list";
    private const string ReplayAccess = "/api/cloud/replay/access";

    private static int _versionCounter = 1000;

    private readonly CloudFactory _factory;

    public CloudApiTests(CloudFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The website with <see cref="FakeCloudBlobStore"/> and the per-IP limits out of reach.</summary>
    public class CloudFactory : WebsiteWebApplicationFactory
    {
        public FakeCloudBlobStore Store { get; } = new();

        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["GameApiSecurity:FloodRequestsPerMinute"] = "100000";
                settings["GameApiSecurity:CloudAnonymousPerMinute"] = "100000";
                return settings;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICloudBlobStore>();
                services.AddSingleton<ICloudBlobStore>(Store);
            });
        }
    }

    public static TheoryData<string> AllRoutes => new() { SaveTransferList, SaveTransferAccess, ReplayList, ReplayAccess };

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task WrongAntiForgeryToken_Returns401(string route)
    {
        string userName = await CreateUserAsync("cl_token");
        var fields = new List<(string, string)>
        {
            ("UserName", userName), ("Password", WebsiteTestData.Password), ("AntiForgeryToken", "wrong-token"),
            ("VersionCompat", NextVersion()), ("Access", route == ReplayAccess ? "read" : "write"), ("Paths", "f/save.ghs")
        };

        var response = await PostAsync(route, fields);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await AssertPlainTextAsync(response, "AntiForgeryToken is invalid.");
    }

    [Fact]
    public async Task SaveTransferList_WrongPassword_Returns403SignInFailed()
    {
        string userName = await CreateUserAsync("cl_pw");

        var response = await PostAsync(SaveTransferList, Credentials(userName, "Wrong-Passw0rd", ("VersionCompat", NextVersion())));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertPlainTextAsync(response, "Sign-in failed.");
    }

    public static TheoryData<string, string[]> BadAccessForms => new()
    {
        { "missing VersionCompat", ["Access", "write", "Paths", "f/a"] },
        { "VersionCompat -1", ["VersionCompat", "-1", "Access", "write", "Paths", "f/a"] },
        { "VersionCompat 0x1", ["VersionCompat", "0x1", "Access", "write", "Paths", "f/a"] },
        { "bad path", ["VersionCompat", "1", "Access", "write", "Paths", "../other/x"] },
        { "unknown Access", ["VersionCompat", "1", "Access", "list", "Paths", "f/a"] },
        { "no Paths", ["VersionCompat", "1", "Access", "write"] },
    };

    [Theory]
    [MemberData(nameof(BadAccessForms))]
    public async Task SaveTransferAccess_MalformedForm_Returns400PlainText(string label, string[] pairs)
    {
        string userName = await CreateUserAsync("cl_bad");
        var extra = new List<(string, string)>();
        for (int i = 0; i < pairs.Length; i += 2)
        {
            extra.Add((pairs[i], pairs[i + 1]));
        }

        var response = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password, extra.ToArray()));

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, label + " answered " + (int)response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.False(string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain(_factory.Store.Grants, g => g.BlobNames.Any(n => n.StartsWith(userName + "/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SaveTransferAccess_33Paths_Returns400()
    {
        string userName = await CreateUserAsync("cl_33");
        var fields = Credentials(userName, WebsiteTestData.Password, ("VersionCompat", NextVersion()), ("Access", "read")).ToList();
        fields.AddRange(Enumerable.Range(0, 33).Select(i => ("Paths", "f/file" + i.ToString(CultureInfo.InvariantCulture))));

        var response = await PostAsync(SaveTransferAccess, fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPlainTextAsync(response, "Paths must have 1 to 32 entries.");
    }

    [Fact]
    public async Task SaveTransferAccess_UserNameNotMatchingPattern_Returns400()
    {
        var response = await PostAsync(SaveTransferAccess, Credentials("bad name!", WebsiteTestData.Password,
            ("VersionCompat", NextVersion()), ("Access", "read"), ("Paths", "f/a")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPlainTextAsync(response, "UserName is invalid.");
    }

    [Fact]
    public async Task SaveTransferAccess_SubmittedNameIsAnotherAccounts_Returns400()
    {
        // The account found for the submitted name has another user name: only its normalized name matches.
        string accountName = await CreateUserAsync("cl_owner");
        string submitted = WebsiteTestData.UniqueUserName("cl_alias");
        await _factory.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == accountName, Ct);
            user.NormalizedUserName = sp.GetRequiredService<UserManager<ApplicationUser>>().NormalizeName(submitted);
            await db.SaveChangesAsync(Ct);
        });
        string version = NextVersion();

        var response = await PostAsync(SaveTransferAccess, Credentials(submitted, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "f/a")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPlainTextAsync(response, "UserName does not match the account.");
        Assert.False(_factory.Store.HasContainer("savetransfers-" + version));
    }

    [Fact]
    public async Task SaveTransferAccess_Write_CreatesContainerOnceAndNamesBlobsUnderTheUser()
    {
        string userName = await CreateUserAsync("cl_write");
        string version = NextVersion();
        string container = "savetransfers-" + version;

        var first = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "Hero Folder/Save.GHS"), ("Paths", "Hero Folder/manifest.json")));
        var second = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "create"), ("Paths", "Hero Folder/lock")));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var created = Assert.Single(_factory.Store.CreatedContainers, c => c.Container == container);
        Assert.Equal(userName, created.UserName);

        var grant = Assert.Single(_factory.Store.Grants, g => g.Container == container && g.Access == CloudAccess.Write);
        Assert.Equal([userName + "/Hero Folder/Save.GHS", userName + "/Hero Folder/manifest.json"], grant.BlobNames);

        using var json = JsonDocument.Parse(await first.Content.ReadAsStringAsync(Ct));
        var urls = json.RootElement.GetProperty("urls");
        Assert.Equal(["Hero Folder/Save.GHS", "Hero Folder/manifest.json"], urls.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.StartsWith("https://fake.blob.example/" + container + "/" + userName + "/Hero%20Folder/Save.GHS?sig=",
            urls.GetProperty("Hero Folder/Save.GHS").GetString());
        Assert.True(json.RootElement.TryGetProperty("expiresOn", out _));
    }

    [Fact]
    public async Task SaveTransferAccess_DuplicatePaths_CollapseToOne()
    {
        string userName = await CreateUserAsync("cl_dup");
        string version = NextVersion();

        var response = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "f/a"), ("Paths", "f/a"), ("Paths", "f/A")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["f/a", "f/A"], json.RootElement.GetProperty("urls").EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task SaveTransferAccess_NameDifferingInCase_UsesTheSubmittedFolder()
    {
        string userName = await CreateUserAsync("Cl_Case");
        string submitted = userName.ToLowerInvariant();
        string version = NextVersion();

        var response = await PostAsync(SaveTransferAccess, Credentials(submitted, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "f/a")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var grant = Assert.Single(_factory.Store.Grants, g => g.Container == "savetransfers-" + version);
        Assert.Equal([submitted + "/f/a"], grant.BlobNames);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("delete")]
    public async Task SaveTransferAccess_ReadOrDeleteInMissingContainer_Returns404AndCreatesNothing(string access)
    {
        string userName = await CreateUserAsync("cl_miss");
        string version = NextVersion();

        var response = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", access), ("Paths", "f/a")));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertPlainTextAsync(response, CloudController.ContainerMissingMessage);
        Assert.False(_factory.Store.HasContainer("savetransfers-" + version));
    }

    [Fact]
    public async Task SaveTransferList_ReturnsOnlyTheUsersBlobsRelativeToTheFolder()
    {
        string userName = await CreateUserAsync("cl_list");
        string version = NextVersion();
        string container = "savetransfers-" + version;
        _factory.Store.AddBlob(container, userName + "/f1/save.ghs", 123);
        _factory.Store.AddBlob(container, userName + "/f2/save.ghs");
        _factory.Store.AddBlob(container, "someone_else/f1/save.ghs");

        var response = await PostAsync(SaveTransferList, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Prefix", "f1/")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal("f1/save.ghs", item.GetProperty("name").GetString());
        Assert.Equal(123, item.GetProperty("length").GetInt64());
        Assert.False(json.RootElement.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task SaveTransferList_MissingContainer_ReturnsEmptyAndCreatesNothing()
    {
        string userName = await CreateUserAsync("cl_lmiss");
        string version = NextVersion();

        var response = await PostAsync(SaveTransferList, Credentials(userName, WebsiteTestData.Password, ("VersionCompat", version)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.False(_factory.Store.HasContainer("savetransfers-" + version));
    }

    [Fact]
    public async Task ReplayAccess_WriteWithoutCredentials_Returns403()
    {
        string version = NextVersion();

        var response = await PostAsync(ReplayAccess, TokenOnly(("VersionCompat", version), ("Access", "write"), ("Paths", "r.ghrec")));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertPlainTextAsync(response, CloudController.ReplayUploadNeedsAccountMessage);
        Assert.False(_factory.Store.HasContainer("replays-" + version));
    }

    [Fact]
    public async Task ReplayAccess_Write_NamesTheBlobUnderTheUserAndRefusesFolders()
    {
        string userName = await CreateUserAsync("cl_rw");
        string version = NextVersion();

        var nested = await PostAsync(ReplayAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "other/r.ghrec")));
        var flat = await PostAsync(ReplayAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "r.ghrec")));

        Assert.Equal(HttpStatusCode.BadRequest, nested.StatusCode);
        Assert.Equal(HttpStatusCode.OK, flat.StatusCode);
        var grant = Assert.Single(_factory.Store.Grants, g => g.Container == "replays-" + version);
        Assert.Equal([userName + "/r.ghrec"], grant.BlobNames);
        Assert.Equal(CloudAccess.Write, grant.Access);
    }

    [Fact]
    public async Task ReplayListAndRead_MissingContainer_EmptyListAnd404_CreateNothing()
    {
        string version = NextVersion();

        var list = await PostAsync(ReplayList, TokenOnly(("VersionCompat", version)));
        var read = await PostAsync(ReplayAccess, TokenOnly(("VersionCompat", version), ("Access", "read"), ("Paths", "u/r.ghrec")));

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using (var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct)))
        {
            Assert.Empty(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("continuationToken").ValueKind);
        }
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.False(_factory.Store.HasContainer("replays-" + version));
        Assert.DoesNotContain(_factory.Store.CreatedContainers, c => c.Container == "replays-" + version);
    }

    [Fact]
    public async Task ReplayList_TokenOnly_ReturnsFoldersWithTrailingSlashAndBlobs()
    {
        string version = NextVersion();
        string container = "replays-" + version;
        _factory.Store.AddBlob(container, "player_a/r1.ghrec");
        _factory.Store.AddBlob(container, "player_a/sub/r2.ghrec");
        _factory.Store.AddBlob(container, "player_b/r3.ghrec");

        var top = await PostAsync(ReplayList, TokenOnly(("VersionCompat", version)));
        var inside = await PostAsync(ReplayList, TokenOnly(("VersionCompat", version), ("Prefix", "player_a/")));

        using var topJson = JsonDocument.Parse(await top.Content.ReadAsStringAsync(Ct));
        var topItems = topJson.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.All(topItems, i => Assert.True(i.GetProperty("isPrefix").GetBoolean()));
        Assert.Equal(["player_a/", "player_b/"], topItems.Select(i => i.GetProperty("name").GetString()).ToArray());
        Assert.Equal(JsonValueKind.Null, topItems[0].GetProperty("createdOn").ValueKind);

        using var insideJson = JsonDocument.Parse(await inside.Content.ReadAsStringAsync(Ct));
        var insideItems = insideJson.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["player_a/sub/", "player_a/r1.ghrec"], insideItems.Select(i => i.GetProperty("name").GetString()).ToArray());
    }

    [Fact]
    public async Task ReplayList_RejectedContinuationToken_Returns400()
    {
        string version = NextVersion();
        _factory.Store.AddContainer("replays-" + version);

        var response = await PostAsync(ReplayList, TokenOnly(("VersionCompat", version),
            ("ContinuationToken", FakeCloudBlobStore.RejectedContinuationToken)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertPlainTextAsync(response, "ContinuationToken is invalid.");
    }

    [Fact]
    public async Task ReplayAccess_Read_TokenOnly_SignsFullPaths()
    {
        string version = NextVersion();
        string container = "replays-" + version;
        _factory.Store.AddContainer(container);

        var response = await PostAsync(ReplayAccess, TokenOnly(("VersionCompat", version), ("Access", "read"),
            ("Paths", "_Anonymous/old.ghrec"), ("Paths", "player_a/sub/r2.ghrec")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var grant = Assert.Single(_factory.Store.Grants, g => g.Container == container);
        Assert.Equal(["_Anonymous/old.ghrec", "player_a/sub/r2.ghrec"], grant.BlobNames);
        Assert.Equal(CloudAccess.Read, grant.Access);
    }

    [Fact]
    public async Task Unconfigured_Returns503()
    {
        string userName = await CreateUserAsync("cl_503");
        _factory.Store.IsConfigured = false;
        try
        {
            var response = await PostAsync(SaveTransferList, Credentials(userName, WebsiteTestData.Password, ("VersionCompat", NextVersion())));
            var replay = await PostAsync(ReplayList, TokenOnly(("VersionCompat", NextVersion())));

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            await AssertPlainTextAsync(response, CloudController.NotConfiguredMessage);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, replay.StatusCode);
        }
        finally
        {
            _factory.Store.IsConfigured = true;
        }
    }

    [Fact]
    public async Task SaveTransferAccess_Success_LogsBlobNamesButNoUrl()
    {
        string userName = await CreateUserAsync("cl_log");
        string version = NextVersion();

        var response = await PostAsync(SaveTransferAccess, Credentials(userName, WebsiteTestData.Password,
            ("VersionCompat", version), ("Access", "write"), ("Paths", "f/a")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await _factory.WithScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().RequestLogs.AsNoTracking()
            .Where(r => r.RequestUserName == userName).ToListAsync(Ct));
        var row = Assert.Single(rows, r => r.Type == LogType.CloudStorage && r.ResponseCode == 200);
        Assert.Contains(userName + "/f/a", row.RequestData);
        Assert.DoesNotContain(rows, r => (r.Message + r.RequestData).Contains("sig=", StringComparison.Ordinal));
        Assert.DoesNotContain(_factory.Logs.Messages, m => m.Contains("sig=fake", StringComparison.Ordinal));
    }

    private async Task<string> CreateUserAsync(string prefix)
    {
        string userName = WebsiteTestData.UniqueUserName(prefix);
        await _factory.WithScopeAsync(sp => WebsiteTestData.CreateUserAsync(sp, userName));
        return userName;
    }

    private static string NextVersion() => Interlocked.Increment(ref _versionCounter).ToString(CultureInfo.InvariantCulture);

    private static (string, string)[] Credentials(string userName, string password, params (string, string)[] fields) =>
        [("UserName", userName), ("Password", password), ("AntiForgeryToken", WebsiteWebApplicationFactory.AntiForgeryToken), .. fields];

    private static (string, string)[] TokenOnly(params (string, string)[] fields) =>
        [("AntiForgeryToken", WebsiteWebApplicationFactory.AntiForgeryToken), .. fields];

    private async Task<HttpResponseMessage> PostAsync(string route, IEnumerable<(string Name, string Value)> fields)
    {
        using var client = _factory.CreateGameClient();
        return await PostFormAsync(client, route, fields, ip: null);
    }

    /// <summary>A multipart form; repeated names, such as <c>Paths</c>, are sent once per entry.</summary>
    internal static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string route,
        IEnumerable<(string Name, string Value)> fields, string? ip)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = form };
        if (ip != null)
        {
            request.Headers.Add(WebsiteWebApplicationFactory.RemoteIpHeader, ip);
        }
        return await client.SendAsync(request, Ct);
    }

    private static async Task AssertPlainTextAsync(HttpResponseMessage response, string expected)
    {
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Ct));
    }
}

/// <summary>The <c>CloudAnonymous</c> policy: 60 replay listings per address a minute.</summary>
public class CloudApiRateLimitTests : IClassFixture<CloudApiRateLimitTests.LimitFactory>
{
    private readonly LimitFactory _factory;

    public CloudApiRateLimitTests(LimitFactory factory)
    {
        _factory = factory;
    }

    public class LimitFactory : CloudApiTests.CloudFactory
    {
        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["GameApiSecurity:CloudAnonymousPerMinute"] = "60";
                return settings;
            }
        }
    }

    [Fact]
    public async Task ReplayList_61stFromOneIpWithinMinute_Returns429()
    {
        using var client = _factory.CreateGameClient();
        string ip = BrowserSession.NextIp(0x20);
        (string, string)[] fields = [("AntiForgeryToken", WebsiteWebApplicationFactory.AntiForgeryToken), ("VersionCompat", "1")];

        for (int i = 0; i < 60; i++)
        {
            var allowed = await CloudApiTests.PostFormAsync(client, "/api/cloud/replay/list", fields, ip);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        var rejected = await CloudApiTests.PostFormAsync(client, "/api/cloud/replay/list", fields, ip);

        Assert.Equal((HttpStatusCode)429, rejected.StatusCode);
        Assert.True(rejected.Headers.Contains("Retry-After"));
        Assert.Equal("Too many requests. Please wait a minute and try again.", await rejected.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
