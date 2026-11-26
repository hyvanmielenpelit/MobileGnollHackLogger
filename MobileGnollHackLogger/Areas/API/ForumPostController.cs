using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MobileGnollHackLogger.Data;
using GnollHackServer.Data.Security;

namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>
    /// <c>api/forumpost</c>: the game clients' Discord posts, relayed by <see cref="DiscordRelayService"/>. Takes the
    /// anti-forgery token and no credentials; a <c>UserName</c> or <c>Password</c> sent anyway is never read. The form is
    /// read directly, not model-bound, so files are taken by field name.
    /// </summary>
    [Route("api/forumpost")]
    [ApiController]
    public class ForumPostController : ControllerBase
    {
        private const string FileFieldPrefix = "files[";

        private readonly GameApiAuthenticator _authenticator;
        private readonly DiscordRelayService _relay;
        private readonly DbLogger _dbLogger;

        public ForumPostController(ApplicationDbContext dbContext, GameApiAuthenticator authenticator, DiscordRelayService relay)
        {
            _authenticator = authenticator;
            _relay = relay;
            _dbLogger = new DbLogger(dbContext)
            {
                LogType = LogType.ForumPost,
                LogSubType = RequestLogSubType.Default
            };
        }

        [HttpPost]
        [EnableRateLimiting(GameApiRateLimits.ForumPost)]
        [RequestSizeLimit(DiscordRelayService.RequestSizeCeiling)]
        [RequestFormLimits(MultipartBodyLengthLimit = DiscordRelayService.RequestSizeCeiling)]
        public async Task<IActionResult> Post()
        {
            _dbLogger.RequestMethod = Request.Method;
            _dbLogger.LastRequestId = Guid.NewGuid();
            _dbLogger.RequestPath = Request.GetEncodedUrl();
            _dbLogger.UserIPAddress = HttpContext.Connection.RemoteIpAddress?.ToString();

            if (!Request.HasFormContentType)
            {
                return await FailAsync(400, "The post must be a form.");
            }

            IFormCollection form;
            try
            {
                form = await Request.ReadFormAsync(HttpContext.RequestAborted);
            }
            catch (InvalidDataException)
            {
                return await FailAsync(400, "The form could not be read.");
            }

            string? token = form["AntiForgeryToken"].FirstOrDefault();
            if (string.IsNullOrEmpty(token))
            {
                return await FailAsync(400, "AntiForgeryToken is missing.");
            }
            bool matches = _authenticator.AntiForgeryTokenMatches(token);
            _dbLogger.AntiForgeryTokenMatched = matches;
            if (!matches)
            {
                await _dbLogger.LogRequestAsync("AntiForgeryToken is invalid.", Data.LogLevel.Warning, 401);
                return GameApiAuthenticator.AntiForgeryMismatchResponse(HttpContext);
            }

            string? kindText = form["Kind"].FirstOrDefault();
            if (!DiscordRelayService.TryParseKind(kindText, out DiscordPostKind kind))
            {
                return await FailAsync(400, "Kind is invalid.");
            }

            var files = new List<DiscordRelayFile>(form.Files.Count);
            foreach (IFormFile file in form.Files)
            {
                if (!TryParseFileIndex(file.Name, out int index))
                {
                    return await FailAsync(400, $"Files must be sent as files[0] to files[{DiscordRelayService.MaxFiles - 1}], each once.");
                }
                files.Add(new DiscordRelayFile(index, file.FileName, MediaType(file.ContentType), file.Length, file.OpenReadStream));
            }

            var result = await _relay.RelayAsync(kind, form["payload_json"].FirstOrDefault(), files, HttpContext.RequestAborted);

            _dbLogger.RequestData = "kind=" + (kind == DiscordPostKind.Game ? "game" : "diagnostic")
                + "; files=" + files.Count.ToString(CultureInfo.InvariantCulture)
                + (files.Count > 0 ? "; sizes=" + string.Join(",", files.Select(f => f.Length.ToString(CultureInfo.InvariantCulture))) : "");
            await _dbLogger.LogRequestAsync(result.LogMessage,
                result.StatusCode >= 500 ? Data.LogLevel.Error : result.StatusCode >= 400 ? Data.LogLevel.Warning : Data.LogLevel.Info,
                result.StatusCode);

            if (result.RetryAfterSeconds is int seconds)
            {
                Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            }
            if (result.StatusCode == 204)
            {
                return StatusCode(204);
            }
            return new ContentResult
            {
                StatusCode = result.StatusCode,
                Content = result.Body,
                ContentType = result.ContentType
            };
        }

        /// <summary><c>files[0]</c> to <c>files[9]</c>; the relay refuses an index of 4 or more.</summary>
        private static bool TryParseFileIndex(string? name, out int index)
        {
            index = -1;
            if (name == null || !name.StartsWith(FileFieldPrefix, StringComparison.Ordinal) || !name.EndsWith(']')
                || name.Length != FileFieldPrefix.Length + 2)
            {
                return false;
            }
            char digit = name[FileFieldPrefix.Length];
            if (!char.IsAsciiDigit(digit))
            {
                return false;
            }
            index = digit - '0';
            return true;
        }

        /// <summary>The media type without parameters, in lower case; empty when it cannot be parsed.</summary>
        private static string MediaType(string? contentType) =>
            MediaTypeHeaderValue.TryParse(contentType, out var parsed) && parsed.MediaType != null
                ? parsed.MediaType.ToLowerInvariant()
                : "";

        private async Task<IActionResult> FailAsync(int statusCode, string message)
        {
            await _dbLogger.LogRequestAsync(message, statusCode >= 500 ? Data.LogLevel.Error : Data.LogLevel.Warning, statusCode);
            return new ContentResult
            {
                StatusCode = statusCode,
                Content = message,
                ContentType = GameApiResponse.ContentType
            };
        }
    }
}
