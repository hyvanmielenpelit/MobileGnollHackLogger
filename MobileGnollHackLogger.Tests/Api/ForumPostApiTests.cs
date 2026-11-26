using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MobileGnollHackLogger.Areas.API;
using MobileGnollHackLogger.Data;
using MobileGnollHackLogger.Tests.Helpers;

namespace MobileGnollHackLogger.Tests.Api;

/// <summary>
/// <c>api/forumpost</c> with <see cref="RecordingHttpHandler"/> standing in for Discord. The relay remembers Discord's
/// waits and refusals per webhook for the life of the host, so the tests that script them get a host of their own.
/// </summary>
public class ForumPostApiTests : IClassFixture<ForumPostApiTests.RelayFactory>
{
    private const string Route = "/api/forumpost";
    private const string WebhookToken = "relay-test-webhook-token-value";
    public const string GameWebhook = "https://discord.example.invalid/api/webhooks/111/" + WebhookToken + "?thread_id=9";

    private readonly RelayFactory _factory;

    public ForumPostApiTests(RelayFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The website with the game webhook set, the diagnostic one empty, Discord replaced by <see cref="Discord"/>, files
    /// limited to 1000 bytes each and 2000 together, and the per-IP limit out of reach.
    /// </summary>
    public class RelayFactory : WebsiteWebApplicationFactory
    {
        public RecordingHttpHandler Discord { get; } = new();

        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["Discord:GameStatusWebhook"] = GameWebhook;
                settings["Discord:DiagnosticWebhook"] = "";
                settings["Discord:MaxFileBytes"] = "1000";
                settings["Discord:MaxTotalBytes"] = "2000";
                settings["GameApiSecurity:ForumPostsPerMinute"] = "100000";
                return settings;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
                services.AddHttpClient(DiscordRelayService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Discord));
        }
    }

    [Fact]
    public async Task Post_ForwardsOnlyTheAllowlistToTheConfiguredWebhook()
    {
        int before = _factory.Discord.Requests.Count;
        string payload = """
            {"content":"Hero ascended @everyone","username":"Impostor","avatar_url":"https://example.invalid/a.png",
             "embeds":[{"title":"x"}],"thread_name":"spam",
             "attachments":[{"id":0,"description":"Dumplog","filename":"dump.txt"}]}
            """;

        var response = await PostAsync(Form("game", payload, ("files[0]", "dump.txt", "text/plain", new byte[100])));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var request = _factory.Discord.Requests.Skip(before).Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(GameWebhook, request.Uri!.AbsoluteUri);

        var payloadPart = Assert.Single(request.Parts, p => p.Name == "payload_json");
        using var json = JsonDocument.Parse(payloadPart.Text);
        Assert.Equal(["content", "attachments", "allowed_mentions"], json.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Hero ascended @everyone", json.RootElement.GetProperty("content").GetString());
        Assert.Empty(json.RootElement.GetProperty("allowed_mentions").GetProperty("parse").EnumerateArray());

        var filePart = Assert.Single(request.Parts, p => p.Name == "files[0]");
        Assert.Equal("dump.txt", filePart.FileName);
        Assert.Equal("text/plain", filePart.ContentType);
        Assert.Equal(100, filePart.Content.Length);
    }

    [Fact]
    public async Task Post_WithoutFiles_IsForwarded()
    {
        int before = _factory.Discord.Requests.Count;

        var response = await PostAsync(Form("game", """{"content":"Hello","attachments":null}"""));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(before + 1, _factory.Discord.Requests.Count);
    }

    public static TheoryData<string> RefusedPosts => new() { "fifth file", "wrong type", "oversized", "2001 characters", "unknown kind" };

    [Theory]
    [MemberData(nameof(RefusedPosts))]
    public async Task Post_BreakingTheLimits_Returns400AndReachesNoHandler(string label)
    {
        int before = _factory.Discord.Requests.Count;
        var small = new byte[10];
        MultipartFormDataContent form = label switch
        {
            "fifth file" => Form("game", """{"content":"x"}""",
                ("files[0]", "a.txt", "text/plain", small), ("files[1]", "b.txt", "text/plain", small),
                ("files[2]", "c.txt", "text/plain", small), ("files[3]", "d.txt", "text/plain", small),
                ("files[4]", "e.txt", "text/plain", small)),
            "wrong type" => Form("game", """{"content":"x"}""", ("files[0]", "a.exe", "application/octet-stream", small)),
            "oversized" => Form("game", """{"content":"x"}""", ("files[0]", "a.zip", "application/zip", new byte[1001])),
            "2001 characters" => Form("game", JsonSerializer.Serialize(new { content = new string('x', 2001) })),
            _ => Form("other", """{"content":"x"}""")
        };

        var response = await PostAsync(form);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, label + " answered " + (int)response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(before, _factory.Discord.Requests.Count);
    }

    [Fact]
    public async Task Post_WrongToken_Returns401AndReachesNoHandler()
    {
        int before = _factory.Discord.Requests.Count;

        var response = await PostAsync(Form("game", """{"content":"x"}""", token: "wrong-token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("AntiForgeryToken is invalid.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, _factory.Discord.Requests.Count);
    }

    [Fact]
    public async Task Post_EmptyWebhookSetting_Returns503()
    {
        int before = _factory.Discord.Requests.Count;

        var response = await PostAsync(Form("diagnostic", """{"content":"x"}"""));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(DiscordRelayService.NotConfiguredMessage, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, _factory.Discord.Requests.Count);
    }

    [Fact]
    public async Task Post_CredentialsSent_AreIgnoredAndNeverLogged()
    {
        const string password = "Never-Logged-Passw0rd";
        var form = Form("game", """{"content":"x"}""");
        form.Add(new StringContent("some_player"), "UserName");
        form.Add(new StringContent(password), "Password");

        var response = await PostAsync(form);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(_factory.Logs.Messages, m => m.Contains(password, StringComparison.Ordinal));
        var rows = await _factory.WithScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().RequestLogs.AsNoTracking()
            .Where(r => r.Type == LogType.ForumPost).ToListAsync(Ct));
        Assert.DoesNotContain(rows, r => (r.Message + r.RequestData + r.RequestUserName).Contains(password, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Posts_NoLogLineOrRequestLogRowContainsTheWebhook()
    {
        await PostAsync(Form("game", """{"content":"leak check"}"""));

        Assert.DoesNotContain(_factory.Logs.Messages, m => m.Contains(WebhookToken, StringComparison.Ordinal));
        var rows = await _factory.WithScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().RequestLogs.AsNoTracking()
            .Where(r => r.Type == LogType.ForumPost).ToListAsync(Ct));
        Assert.NotEmpty(rows);
        Assert.DoesNotContain(rows, r => (r.Message + r.RequestData + r.RequestPath).Contains(WebhookToken, StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => (r.Message + r.RequestData).Contains("leak check", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DiscordRateLimit_NextPostIsAnswered429WithoutARequest()
    {
        using var factory = new RelayFactory();
        factory.Discord.Enqueue(() =>
        {
            var limited = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent("""{"message":"You are being rate limited.","retry_after":30}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
            limited.Headers.Add("Retry-After", "30");
            return limited;
        });

        var first = await PostAsync(factory, Form("game", """{"content":"one"}"""));
        var second = await PostAsync(factory, Form("game", """{"content":"two"}"""));

        Assert.Equal((HttpStatusCode)429, first.StatusCode);
        Assert.Equal((HttpStatusCode)429, second.StatusCode);
        Assert.Equal(DiscordRelayService.TooManyMessage, await second.Content.ReadAsStringAsync(Ct));
        Assert.True(second.Headers.TryGetValues("Retry-After", out var retryAfter));
        Assert.InRange(int.Parse(Assert.Single(retryAfter), System.Globalization.CultureInfo.InvariantCulture), 1, 30);
        Assert.Single(factory.Discord.Requests);
    }

    [Fact]
    public async Task DiscordBucketEmpty_NextPostWaitsForTheReset()
    {
        using var factory = new RelayFactory();
        factory.Discord.Enqueue(() =>
        {
            var ok = new HttpResponseMessage(HttpStatusCode.NoContent);
            ok.Headers.Add("X-RateLimit-Remaining", "0");
            ok.Headers.Add("X-RateLimit-Reset-After", "12.5");
            return ok;
        });

        var first = await PostAsync(factory, Form("game", """{"content":"one"}"""));
        var second = await PostAsync(factory, Form("game", """{"content":"two"}"""));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal((HttpStatusCode)429, second.StatusCode);
        Assert.Single(factory.Discord.Requests);
    }

    [Fact]
    public async Task DiscordWebhookGone_NextPostIs503WithoutARequest()
    {
        using var factory = new RelayFactory();
        factory.Discord.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"message":"Unknown Webhook","code":10015}""", System.Text.Encoding.UTF8, "application/json")
        });

        var first = await PostAsync(factory, Form("game", """{"content":"one"}"""));
        var second = await PostAsync(factory, Form("game", """{"content":"two"}"""));

        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Contains("Unknown Webhook", await first.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Single(factory.Discord.Requests);
        Assert.DoesNotContain(factory.Logs.Messages, m => m.Contains(WebhookToken, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GlobalCap_PerKind_Returns429()
    {
        using var factory = new GlobalCapFactory();

        var first = await PostAsync(factory, Form("game", """{"content":"one"}"""));
        var second = await PostAsync(factory, Form("game", """{"content":"two"}"""));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal((HttpStatusCode)429, second.StatusCode);
        Assert.True(second.Headers.Contains("Retry-After"));
        Assert.Single(factory.Discord.Requests);
    }

    /// <summary>One post per kind a minute across all callers.</summary>
    public sealed class GlobalCapFactory : RelayFactory
    {
        protected override IDictionary<string, string?> Settings
        {
            get
            {
                var settings = base.Settings;
                settings["GameApiSecurity:ForumPostsGlobalPerMinute"] = "1";
                return settings;
            }
        }
    }

    private Task<HttpResponseMessage> PostAsync(MultipartFormDataContent form) => PostAsync(_factory, form);

    private static async Task<HttpResponseMessage> PostAsync(RelayFactory factory, MultipartFormDataContent form)
    {
        using var client = factory.CreateGameClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = form };
        return await client.SendAsync(request, Ct);
    }

    /// <summary>The form the client sends: <c>Kind</c>, the token, <c>payload_json</c> as JSON, and the files by field name.</summary>
    private static MultipartFormDataContent Form(string kind, string payloadJson,
        params (string Field, string FileName, string ContentType, byte[] Content)[] files) =>
        Form(kind, payloadJson, WebsiteWebApplicationFactory.AntiForgeryToken, files);

    private static MultipartFormDataContent Form(string kind, string payloadJson, string token,
        params (string Field, string FileName, string ContentType, byte[] Content)[] files)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(kind), "Kind" },
            { new StringContent(token), "AntiForgeryToken" },
            { new StringContent(payloadJson, System.Text.Encoding.UTF8, "application/json"), "payload_json" }
        };
        foreach (var (field, fileName, contentType, content) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(part, field, fileName);
        }
        return form;
    }
}
