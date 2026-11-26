using System.Text.Json;
using MobileGnollHackLogger.Areas.API;

namespace MobileGnollHackLogger.Tests.Unit;

/// <summary>The relay's payload allowlist and attachment limits, without a host.</summary>
public class DiscordRelayPayloadTests
{
    private const long Mb = 1024 * 1024;

    private static DiscordRelayFile File(int index, string name = "dump.txt", string type = "text/plain", long length = 100) =>
        new(index, name, type, length, () => new MemoryStream());

    [Fact]
    public void BuildPayload_DropsEverythingButContentAttachmentsAndMentions()
    {
        string payload = """
            {
              "content": "Hero died @everyone <@123>",
              "username": "Impostor",
              "avatar_url": "https://example.invalid/a.png",
              "embeds": [ { "title": "x" } ],
              "components": [],
              "thread_name": "spam",
              "applied_tags": [ "1" ],
              "poll": { },
              "tts": true,
              "flags": 4,
              "allowed_mentions": { "parse": [ "everyone" ] },
              "attachments": [ { "id": 0, "filename": "dump.txt", "description": "Dumplog", "url": "attachment://x", "extra": 1 } ]
            }
            """;

        string? result = DiscordRelayService.BuildPayload(payload, [File(0)], out string? error);

        Assert.Null(error);
        Assert.NotNull(result);
        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        Assert.Equal(["content", "attachments", "allowed_mentions"], root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Hero died @everyone <@123>", root.GetProperty("content").GetString());
        var attachment = Assert.Single(root.GetProperty("attachments").EnumerateArray().ToList());
        Assert.Equal(["id", "filename", "description"], attachment.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(0, attachment.GetProperty("id").GetInt32());
        Assert.Equal("dump.txt", attachment.GetProperty("filename").GetString());
        Assert.Equal("Dumplog", attachment.GetProperty("description").GetString());
        Assert.Empty(root.GetProperty("allowed_mentions").GetProperty("parse").EnumerateArray());
        Assert.Single(root.GetProperty("allowed_mentions").EnumerateObject());
    }

    [Fact]
    public void BuildPayload_ClientShapeWithoutAttachments_IsAccepted()
    {
        // The client's DiscordWebHookPostWithAttachment serializes null fields as null.
        string? result = DiscordRelayService.BuildPayload("""{"content":"Hello","attachments":null}""", [], out string? error);

        Assert.Null(error);
        Assert.Equal("""{"content":"Hello","allowed_mentions":{"parse":[]}}""", result);
    }

    [Fact]
    public void BuildPayload_NullDescription_IsOmitted()
    {
        string? result = DiscordRelayService.BuildPayload(
            """{"content":"","attachments":[{"id":1,"description":null,"filename":"game.zip"}]}""",
            [File(1, "game.zip", "application/zip")], out string? error);

        Assert.Null(error);
        Assert.Equal("""{"content":"","attachments":[{"id":1,"filename":"game.zip"}],"allowed_mentions":{"parse":[]}}""", result);
    }

    [Fact]
    public void BuildPayload_MissingFilename_TakesTheFormFileName()
    {
        string? result = DiscordRelayService.BuildPayload("""{"content":"x","attachments":[{"id":0}]}""",
            [File(0, "from-form.txt")], out _);

        Assert.Contains("\"filename\":\"from-form.txt\"", result);
    }

    [Fact]
    public void BuildPayload_Content2000_Passes_2001_IsRefused()
    {
        Assert.NotNull(DiscordRelayService.BuildPayload(JsonSerializer.Serialize(new { content = new string('x', 2000) }), [], out _));
        Assert.Null(DiscordRelayService.BuildPayload(JsonSerializer.Serialize(new { content = new string('x', 2001) }), [], out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void BuildPayload_Description1024_Passes_1025_IsRefused()
    {
        string Payload(int length) => JsonSerializer.Serialize(new
        {
            content = "x",
            attachments = new[] { new { id = 0, filename = "a.txt", description = new string('d', length) } }
        });

        Assert.NotNull(DiscordRelayService.BuildPayload(Payload(1024), [File(0)], out _));
        Assert.Null(DiscordRelayService.BuildPayload(Payload(1025), [File(0)], out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("""{"content":5}""")]
    [InlineData("""{"content":null}""")]
    [InlineData("""{"content":"x","attachments":{}}""")]
    [InlineData("""{"content":"x","attachments":[{"id":1}]}""")]
    [InlineData("""{"content":"x","attachments":[{"id":"0"}]}""")]
    [InlineData("""{"content":"x","attachments":[{"id":0},{"id":0}]}""")]
    [InlineData("""{"content":"x","attachments":[{"id":0,"filename":5}]}""")]
    [InlineData("""{"content":"x","attachments":[{"id":0,"description":5}]}""")]
    [InlineData("""{"content":"x","attachments":[5]}""")]
    public void BuildPayload_Malformed_IsRefused(string? payload)
    {
        Assert.Null(DiscordRelayService.BuildPayload(payload, [File(0)], out string? error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void ValidateFiles_FourAllowedTypes_Pass()
    {
        Assert.Null(DiscordRelayService.ValidateFiles(
            [File(0), File(1, "a.zip", "application/zip"), File(2, "a.html", "text/html"), File(3)], 8 * Mb, 8 * Mb));
    }

    [Fact]
    public void ValidateFiles_FifthFile_IsRefused()
    {
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0), File(1), File(2), File(3), File(4)], 8 * Mb, 8 * Mb));
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(4)], 8 * Mb, 8 * Mb));
    }

    [Fact]
    public void ValidateFiles_SameIndexTwice_IsRefused()
    {
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0), File(0)], 8 * Mb, 8 * Mb));
    }

    [Theory]
    [InlineData("application/octet-stream")]
    [InlineData("image/png")]
    [InlineData("text/javascript")]
    [InlineData("")]
    public void ValidateFiles_OtherContentType_IsRefused(string type)
    {
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0, type: type)], 8 * Mb, 8 * Mb));
    }

    [Fact]
    public void ValidateFiles_SizeLimits_PerFileAndTotal()
    {
        Assert.Null(DiscordRelayService.ValidateFiles([File(0, length: 1000)], 1000, 2000));
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0, length: 1001)], 1000, 2000));
        Assert.Null(DiscordRelayService.ValidateFiles([File(0, length: 1000), File(1, length: 1000)], 1000, 2000));
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0, length: 1000), File(1, length: 1000), File(2, length: 1)], 1000, 2000));
    }

    [Fact]
    public void ValidateFiles_NoFileName_IsRefused()
    {
        Assert.NotNull(DiscordRelayService.ValidateFiles([File(0, name: "")], 8 * Mb, 8 * Mb));
    }

    [Theory]
    [InlineData("game", DiscordPostKind.Game)]
    [InlineData("diagnostic", DiscordPostKind.Diagnostic)]
    public void TryParseKind_KnownWords(string text, DiscordPostKind expected)
    {
        Assert.True(DiscordRelayService.TryParseKind(text, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Game")]
    [InlineData("other")]
    public void TryParseKind_AnythingElse_IsRefused(string? text)
    {
        Assert.False(DiscordRelayService.TryParseKind(text, out _));
    }
}
