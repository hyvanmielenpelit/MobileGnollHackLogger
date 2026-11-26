using System.Text.Json;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MobileGnollHackLogger.Data;
using GnollHackServer.Data.Security;
using Sentry;

namespace MobileGnollHackLogger.Areas.API
{
    /// <summary>
    /// Cloud save transfers and replays for the game clients: listings and per-blob SAS URLs. Save transfers and
    /// replay uploads need the player's account and stay inside the player's own folder, whose name the server builds;
    /// replay browsing and downloads need only the anti-forgery token. Every refusal is plain text; a SAS URL is never
    /// logged.
    /// </summary>
    [Route("api/cloud")]
    [ApiController]
    public class CloudController : ControllerBase
    {
        public const string NotConfiguredMessage = "Cloud storage is not configured.";
        public const string ReplayUploadNeedsAccountMessage = "Uploading replays needs a GnollHack account.";
        public const string ContainerMissingMessage = "Nothing is stored for this game version.";
        public const string StorageFailedMessage = "Cloud storage failed. Please try again later.";

        private const int SaveTransferListMax = 1000;
        private const int ReplayPageSize = 500;

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly GameApiAuthenticator _authenticator;
        private readonly ICloudBlobStore _store;
        private readonly DbLogger _dbLogger;
        private readonly ILogger<CloudController> _logger;

        public CloudController(ApplicationDbContext dbContext, GameApiAuthenticator authenticator, ICloudBlobStore store,
            ILogger<CloudController> logger)
        {
            _authenticator = authenticator;
            _store = store;
            _logger = logger;
            _dbLogger = new DbLogger(dbContext)
            {
                LogType = LogType.CloudStorage,
                LogSubType = RequestLogSubType.Default
            };
        }

        private CancellationToken Ct => HttpContext.RequestAborted;

        [HttpPost("savetransfer/list")]
        [EnableRateLimiting(GameApiRateLimits.GameApiFlood)]
        public async Task<IActionResult> SaveTransferList([FromForm] CloudListFormModel model)
        {
            SetDbLoggerInfo();
            var refused = await RequireAsync(("UserName", model.UserName), ("Password", model.Password),
                ("AntiForgeryToken", model.AntiForgeryToken), ("VersionCompat", model.VersionCompat))
                ?? await CheckCredentialFormatAsync(model.UserName!, model.Password!);
            if (refused != null)
            {
                return refused;
            }

            var (signInRefusal, userName) = await SignInAsync(model.UserName!, model.Password!, model.AntiForgeryToken!,
                "cloud-savetransfer-list");
            if (signInRefusal != null)
            {
                return signInRefusal;
            }

            if (!CloudPathRules.TryParseVersionCompat(model.VersionCompat, out uint versionCompat))
            {
                return await FailAsync(400, "VersionCompat is invalid.");
            }
            string prefix = model.Prefix ?? "";
            if (!CloudPathRules.IsValidPrefix(prefix))
            {
                return await FailAsync(400, "Prefix is invalid.");
            }
            if (!_store.IsConfigured)
            {
                return await FailAsync(503, NotConfiguredMessage);
            }

            string container = CloudPathRules.ContainerName(CloudArea.SaveTransfer, versionCompat);
            string userFolder = userName + "/";
            _dbLogger.RequestData = container + "/" + userFolder + prefix;
            try
            {
                var items = new List<SaveTransferListItem>();
                bool truncated = false;
                if (await _store.ContainerExistsAsync(CloudArea.SaveTransfer, versionCompat, Ct))
                {
                    var listing = await _store.ListFlatAsync(container, userFolder + prefix, SaveTransferListMax, Ct);
                    truncated = listing.Truncated;
                    foreach (var item in listing.Items)
                    {
                        if (item.Name.StartsWith(userFolder, StringComparison.Ordinal))
                        {
                            items.Add(new SaveTransferListItem(item.Name[userFolder.Length..], item.Length, item.CreatedOn, item.LastModified));
                        }
                    }
                }

                await _dbLogger.LogRequestAsync($"savetransfer/list: {items.Count} items{(truncated ? ", truncated" : "")}.",
                    Data.LogLevel.Info, 200);
                return Json(new SaveTransferListResponse(items, truncated));
            }
            catch (CloudStorageException ex)
            {
                return await StorageFailureAsync(ex, "savetransfer/list");
            }
        }

        [HttpPost("savetransfer/access")]
        [EnableRateLimiting(GameApiRateLimits.GameApiFlood)]
        public async Task<IActionResult> SaveTransferAccess([FromForm] CloudAccessFormModel model)
        {
            SetDbLoggerInfo();
            var refused = await RequireAsync(("UserName", model.UserName), ("Password", model.Password),
                ("AntiForgeryToken", model.AntiForgeryToken), ("VersionCompat", model.VersionCompat), ("Access", model.Access))
                ?? await CheckCredentialFormatAsync(model.UserName!, model.Password!)
                ?? await CheckPathCountAsync(model.Paths);
            if (refused != null)
            {
                return refused;
            }
            if (!TryParseAccess(model.Access, out CloudAccess access))
            {
                return await FailAsync(400, "Access is invalid.");
            }

            var (signInRefusal, userName) = await SignInAsync(model.UserName!, model.Password!, model.AntiForgeryToken!,
                "cloud-savetransfer-access");
            if (signInRefusal != null)
            {
                return signInRefusal;
            }

            if (!CloudPathRules.TryParseVersionCompat(model.VersionCompat, out uint versionCompat))
            {
                return await FailAsync(400, "VersionCompat is invalid.");
            }
            var paths = DistinctPaths(model.Paths!);
            if (paths.Any(p => !CloudPathRules.IsValidPath(p)))
            {
                return await FailAsync(400, "A path is invalid.");
            }
            if (!_store.IsConfigured)
            {
                return await FailAsync(503, NotConfiguredMessage);
            }

            var blobNames = paths.ToDictionary(p => p, p => CloudPathRules.UserBlobName(userName!, p), StringComparer.Ordinal);
            return await GrantAsync(CloudArea.SaveTransfer, versionCompat, access, blobNames, userName!, "savetransfer/access",
                logSuccess: true);
        }

        [HttpPost("replay/list")]
        [EnableRateLimiting(GameApiRateLimits.CloudAnonymous)]
        public async Task<IActionResult> ReplayList([FromForm] CloudListFormModel model)
        {
            SetDbLoggerInfo();
            var refused = await RequireAsync(("AntiForgeryToken", model.AntiForgeryToken), ("VersionCompat", model.VersionCompat))
                ?? await CheckTokenAsync(model.AntiForgeryToken);
            if (refused != null)
            {
                return refused;
            }

            if (!CloudPathRules.TryParseVersionCompat(model.VersionCompat, out uint versionCompat))
            {
                return await FailAsync(400, "VersionCompat is invalid.");
            }
            string prefix = model.Prefix ?? "";
            if (!CloudPathRules.IsValidPrefix(prefix))
            {
                return await FailAsync(400, "Prefix is invalid.");
            }
            string? continuationToken = string.IsNullOrEmpty(model.ContinuationToken) ? null : model.ContinuationToken;
            if (continuationToken != null && continuationToken.Length > CloudPathRules.MaxContinuationTokenLength)
            {
                return await FailAsync(400, "ContinuationToken is invalid.");
            }
            if (!_store.IsConfigured)
            {
                return await FailAsync(503, NotConfiguredMessage);
            }

            string container = CloudPathRules.ContainerName(CloudArea.Replay, versionCompat);
            _dbLogger.RequestData = container + "/" + prefix;
            try
            {
                if (!await _store.ContainerExistsAsync(CloudArea.Replay, versionCompat, Ct))
                {
                    return Json(new ReplayListResponse(Array.Empty<ReplayListItem>(), null));
                }

                var page = await _store.ListHierarchyPageAsync(container, prefix, continuationToken, ReplayPageSize, Ct);
                var items = page.Items
                    .Select(i => new ReplayListItem(i.IsPrefix, i.Name, i.Length, i.CreatedOn, i.LastModified))
                    .ToList();
                return Json(new ReplayListResponse(items, page.ContinuationToken));
            }
            catch (CloudStorageException ex) when (ex.IsBadRequest)
            {
                return await FailAsync(400, "ContinuationToken is invalid.", "replay/list: Azure refused the listing: " + ex.Message);
            }
            catch (CloudStorageException ex)
            {
                return await StorageFailureAsync(ex, "replay/list");
            }
        }

        [HttpPost("replay/access")]
        [EnableRateLimiting(GameApiRateLimits.CloudAnonymous)]
        public async Task<IActionResult> ReplayAccess([FromForm] CloudAccessFormModel model)
        {
            SetDbLoggerInfo();
            var refused = await RequireAsync(("AntiForgeryToken", model.AntiForgeryToken), ("VersionCompat", model.VersionCompat),
                ("Access", model.Access))
                ?? await CheckPathCountAsync(model.Paths);
            if (refused != null)
            {
                return refused;
            }
            if (!TryParseAccess(model.Access, out CloudAccess access) || access is not (CloudAccess.Read or CloudAccess.Write))
            {
                return await FailAsync(400, "Access is invalid.");
            }

            string? userName = null;
            if (access == CloudAccess.Read)
            {
                refused = await CheckTokenAsync(model.AntiForgeryToken);
                if (refused != null)
                {
                    return refused;
                }
            }
            else
            {
                if (string.IsNullOrEmpty(model.UserName))
                {
                    refused = await CheckTokenAsync(model.AntiForgeryToken);
                    return refused ?? await FailAsync(403, ReplayUploadNeedsAccountMessage);
                }

                refused = await RequireAsync(("Password", model.Password))
                    ?? await CheckCredentialFormatAsync(model.UserName, model.Password!);
                if (refused != null)
                {
                    return refused;
                }

                IActionResult? signInRefusal;
                (signInRefusal, userName) = await SignInAsync(model.UserName, model.Password!, model.AntiForgeryToken!,
                    "cloud-replay-access");
                if (signInRefusal != null)
                {
                    return signInRefusal;
                }
            }

            if (!CloudPathRules.TryParseVersionCompat(model.VersionCompat, out uint versionCompat))
            {
                return await FailAsync(400, "VersionCompat is invalid.");
            }
            var paths = DistinctPaths(model.Paths!);
            int maxSegments = access == CloudAccess.Write ? 1 : CloudPathRules.MaxSegments;
            if (paths.Any(p => !CloudPathRules.IsValidPath(p, maxSegments)))
            {
                return await FailAsync(400, "A path is invalid.");
            }
            if (!_store.IsConfigured)
            {
                return await FailAsync(503, NotConfiguredMessage);
            }

            var blobNames = paths.ToDictionary(p => p,
                p => access == CloudAccess.Write ? CloudPathRules.UserBlobName(userName!, p) : p, StringComparer.Ordinal);
            return await GrantAsync(CloudArea.Replay, versionCompat, access, blobNames, userName, "replay/access",
                logSuccess: access == CloudAccess.Write);
        }

        /// <summary>
        /// Looks up or creates the container and signs one URL per blob. Only an authenticated write or create may
        /// create a container; a read or delete in a missing one is 404.
        /// </summary>
        private async Task<IActionResult> GrantAsync(CloudArea area, uint versionCompat, CloudAccess access,
            IReadOnlyDictionary<string, string> blobNamesByPath, string? userName, string action, bool logSuccess)
        {
            string container = CloudPathRules.ContainerName(area, versionCompat);
            _dbLogger.RequestData = container + ": " + string.Join("\n", blobNamesByPath.Values);
            try
            {
                if (access is CloudAccess.Write or CloudAccess.Create)
                {
                    var outcome = await _store.EnsureContainerAsync(area, versionCompat, userName!, Ct);
                    if (outcome == CreateOutcome.CapReached)
                    {
                        return await FailAsync(400, "Cloud storage for this game version cannot be created.",
                            $"{action}: container {container} refused, the area is at its cap.");
                    }
                }
                else if (!await _store.ContainerExistsAsync(area, versionCompat, Ct))
                {
                    return await FailAsync(404, ContainerMissingMessage, $"{action}: container {container} does not exist.");
                }

                var grant = await _store.CreateSasUrisAsync(container, blobNamesByPath.Values.ToList(), access, Ct);
                var urls = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (path, blobName) in blobNamesByPath)
                {
                    urls[path] = grant.Urls[blobName].AbsoluteUri;
                }

                if (logSuccess)
                {
                    await _dbLogger.LogRequestAsync($"{action} {AccessWord(access)}: {urls.Count} paths.", Data.LogLevel.Info, 200);
                }
                return Json(new CloudAccessResponse(urls, grant.ExpiresOn.ToUniversalTime()));
            }
            catch (CloudStorageException ex)
            {
                return await StorageFailureAsync(ex, action);
            }
        }

        /// <summary>Signs the player in and checks the submitted name against the account; returns the submitted name.</summary>
        private async Task<(IActionResult? Refusal, string? UserName)> SignInAsync(string userName, string password,
            string antiForgeryToken, string route)
        {
            _dbLogger.RequestUserName = userName;
            var auth = await _authenticator.AuthenticateAsync(HttpContext, _dbLogger, userName, password, antiForgeryToken, route);
            if (!auth.Succeeded)
            {
                return (auth.Response, null);
            }

            // Existing blobs sit under the name as typed in the client; it may differ from the account's only in case.
            if (!string.Equals(userName, auth.User?.UserName, StringComparison.OrdinalIgnoreCase))
            {
                return (await FailAsync(400, "UserName does not match the account."), null);
            }
            return (null, userName);
        }

        private async Task<IActionResult?> CheckTokenAsync(string? antiForgeryToken)
        {
            bool matches = _authenticator.AntiForgeryTokenMatches(antiForgeryToken);
            _dbLogger.AntiForgeryTokenMatched = matches;
            if (matches)
            {
                return null;
            }

            await _dbLogger.LogRequestAsync("AntiForgeryToken is invalid.", Data.LogLevel.Warning, 401);
            return GameApiAuthenticator.AntiForgeryMismatchResponse(HttpContext);
        }

        private async Task<IActionResult?> RequireAsync(params (string Name, string? Value)[] fields)
        {
            foreach (var (name, value) in fields)
            {
                if (string.IsNullOrEmpty(value))
                {
                    return await FailAsync(400, name + " is missing.");
                }
            }
            return null;
        }

        private async Task<IActionResult?> CheckCredentialFormatAsync(string userName, string password)
        {
            if (!CloudPathRules.IsValidUserName(userName))
            {
                return await FailAsync(400, "UserName is invalid.");
            }
            if (!CloudPathRules.IsValidPassword(password))
            {
                return await FailAsync(400, "Password is invalid.");
            }
            return null;
        }

        private async Task<IActionResult?> CheckPathCountAsync(List<string>? paths)
        {
            if (paths == null || paths.Count == 0 || paths.Count > CloudPathRules.MaxPathsPerRequest)
            {
                return await FailAsync(400, $"Paths must have 1 to {CloudPathRules.MaxPathsPerRequest} entries.");
            }
            return null;
        }

        private static bool TryParseAccess(string? text, out CloudAccess access)
        {
            switch (text)
            {
                case "read": access = CloudAccess.Read; return true;
                case "write": access = CloudAccess.Write; return true;
                case "create": access = CloudAccess.Create; return true;
                case "delete": access = CloudAccess.Delete; return true;
                default: access = default; return false;
            }
        }

        private static string AccessWord(CloudAccess access) => access.ToString().ToLowerInvariant();

        /// <summary>The paths in the order sent, each once; a null entry stays and fails validation.</summary>
        private static List<string> DistinctPaths(List<string> paths)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>(paths.Count);
            foreach (string? path in paths)
            {
                if (path == null)
                {
                    result.Add("");
                }
                else if (seen.Add(path))
                {
                    result.Add(path);
                }
            }
            return result;
        }

        private async Task<IActionResult> StorageFailureAsync(CloudStorageException ex, string action)
        {
            SentrySdk.CaptureException(ex);
            _logger.LogError("{Action}: {Message}", action, ex.Message);
            return await FailAsync(502, StorageFailedMessage, $"{action}: {ex.Message}");
        }

        private async Task<IActionResult> FailAsync(int statusCode, string message, string? logMessage = null)
        {
            await _dbLogger.LogRequestAsync(logMessage ?? message,
                statusCode >= 500 ? Data.LogLevel.Error : Data.LogLevel.Warning, statusCode);
            return new ContentResult
            {
                StatusCode = statusCode,
                Content = message,
                ContentType = GameApiResponse.ContentType
            };
        }

        private static JsonResult Json(object value) => new(value, JsonOptions);

        private void SetDbLoggerInfo()
        {
            _dbLogger.RequestMethod = Request.Method;
            _dbLogger.LastRequestId = Guid.NewGuid();
            _dbLogger.RequestPath = Request.GetEncodedUrl();
            _dbLogger.UserIPAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        }
    }
}
