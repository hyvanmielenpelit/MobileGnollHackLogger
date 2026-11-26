using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Sentry;

namespace MobileGnollHackLogger.Areas.API
{
    public enum DiscordPostKind
    {
        Game,
        Diagnostic
    }

    /// <summary>A file of a relayed post, read from the form field <c>files[Index]</c>.</summary>
    public sealed record DiscordRelayFile(int Index, string FileName, string ContentType, long Length, Func<Stream> OpenReadStream);

    /// <summary>
    /// What the relay answers: Discord's status and body, or its own refusal. <see cref="LogMessage"/> describes the post
    /// for the request log without its content or the webhook.
    /// </summary>
    public sealed record DiscordRelayResult(int StatusCode, string Body, string ContentType, int? RetryAfterSeconds, string LogMessage);

    /// <summary>
    /// Relays game progress and diagnostic posts to Discord, holding the webhook URLs in the server's configuration. The
    /// forwarded payload is rebuilt from an allowlist, so a caller cannot impersonate, mention or embed; attachments are
    /// limited in number, type and size; Discord's rate limits and refusals are honored per webhook; and a cap per kind
    /// bounds all callers together. A webhook URL is a credential: it never appears in a response, a log line or an
    /// exception message.
    /// </summary>
    public sealed class DiscordRelayService
    {
        public const string HttpClientName = "DiscordRelay";
        public const string NotConfiguredMessage = "Discord posting is not configured.";
        public const string TooManyMessage = "Too many posts. Please wait a minute and try again.";
        public const int MaxFiles = 4;
        public const int MaxContentLength = 2000;
        public const int MaxDescriptionLength = 1024;
        public const int MaxFileNameLength = 256;
        public const int MaxForwardedBodyBytes = 4096;

        /// <summary>The ceiling of the action's request size; the configured limits are enforced here, below it.</summary>
        public const long RequestSizeCeiling = 26L * 1024 * 1024;

        private static readonly string[] AllowedContentTypes = ["application/zip", "text/plain", "text/html"];
        private static readonly TimeSpan CredentialRefusalPause = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan FallbackRetryAfter = TimeSpan.FromSeconds(5);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<DiscordRelayService> _logger;
        private readonly string? _gameWebhook;
        private readonly string? _diagnosticWebhook;
        private readonly long _maxFileBytes;
        private readonly long _maxTotalBytes;
        private readonly Dictionary<DiscordPostKind, FixedWindowRateLimiter> _globalLimiters;

        /// <summary>Per webhook URL: until when Discord asked to wait, and until when the webhook is set aside.</summary>
        private readonly ConcurrentDictionary<string, WebhookState> _states = new(StringComparer.Ordinal);

        private sealed class WebhookState
        {
            public long WaitUntilTicks;
            public long DisabledUntilTicks;
        }

        public DiscordRelayService(IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<DiscordRelayService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _gameWebhook = NullIfBlank(configuration["Discord:GameStatusWebhook"]);
            _diagnosticWebhook = NullIfBlank(configuration["Discord:DiagnosticWebhook"]);
            _maxFileBytes = Math.Max(1, configuration.GetValue("Discord:MaxFileBytes", 8L * 1024 * 1024));
            _maxTotalBytes = Math.Max(1, configuration.GetValue("Discord:MaxTotalBytes", 8L * 1024 * 1024));

            int perMinute = Math.Max(1, configuration.GetValue("GameApiSecurity:ForumPostsGlobalPerMinute", 120));
            _globalLimiters = Enum.GetValues<DiscordPostKind>().ToDictionary(k => k, _ => new FixedWindowRateLimiter(
                new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = perMinute,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));

            if (_gameWebhook == null)
            {
                _logger.LogWarning("Discord:GameStatusWebhook is not set. Game progress posts to api/forumpost answer 503.");
            }
            if (_diagnosticWebhook == null)
            {
                _logger.LogWarning("Discord:DiagnosticWebhook is not set. Diagnostic posts to api/forumpost answer 503.");
            }
        }

        public static bool TryParseKind(string? text, out DiscordPostKind kind)
        {
            switch (text)
            {
                case "game": kind = DiscordPostKind.Game; return true;
                case "diagnostic": kind = DiscordPostKind.Diagnostic; return true;
                default: kind = default; return false;
            }
        }

        public async Task<DiscordRelayResult> RelayAsync(DiscordPostKind kind, string? payloadJson, IReadOnlyList<DiscordRelayFile> files,
            CancellationToken ct)
        {
            string kindWord = kind == DiscordPostKind.Game ? "game" : "diagnostic";
            string? webhook = kind == DiscordPostKind.Game ? _gameWebhook : _diagnosticWebhook;
            if (webhook == null)
            {
                return Refuse(503, NotConfiguredMessage, $"Forum post ({kindWord}) refused: the webhook is not configured.");
            }

            var state = _states.GetOrAdd(webhook, _ => new WebhookState());
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (Volatile.Read(ref state.DisabledUntilTicks) > now.UtcTicks)
            {
                return Refuse(503, NotConfiguredMessage, $"Forum post ({kindWord}) refused: Discord refused the webhook earlier.");
            }

            string? fileError = ValidateFiles(files, _maxFileBytes, _maxTotalBytes);
            if (fileError != null)
            {
                return Refuse(400, fileError, $"Forum post ({kindWord}) refused: {fileError}");
            }
            string? forwarded = BuildPayload(payloadJson, files, out string? payloadError);
            if (forwarded == null)
            {
                return Refuse(400, payloadError!, $"Forum post ({kindWord}) refused: {payloadError}");
            }

            long waitTicks = Volatile.Read(ref state.WaitUntilTicks);
            if (waitTicks > now.UtcTicks)
            {
                return Refuse(429, TooManyMessage, $"Forum post ({kindWord}) refused: Discord asked the relay to wait.",
                    new TimeSpan(waitTicks - now.UtcTicks));
            }

            using (RateLimitLease lease = _globalLimiters[kind].AttemptAcquire())
            {
                if (!lease.IsAcquired)
                {
                    TimeSpan retry = lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan r) ? r : TimeSpan.FromMinutes(1);
                    return Refuse(429, TooManyMessage, $"Forum post ({kindWord}) refused: the relay's cap for this kind was reached.", retry);
                }
            }

            string fileSummary = files.Count == 0
                ? "no files"
                : files.Count + " files (" + string.Join(", ", files.Select(f => f.Length.ToString(CultureInfo.InvariantCulture))) + " bytes)";

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(forwarded, Encoding.UTF8, "application/json"), "payload_json");
            var streams = new List<Stream>();
            try
            {
                foreach (var file in files.OrderBy(f => f.Index))
                {
                    Stream stream = file.OpenReadStream();
                    streams.Add(stream);
                    var part = new StreamContent(stream);
                    part.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
                    content.Add(part, "files[" + file.Index.ToString(CultureInfo.InvariantCulture) + "]", file.FileName);
                }

                HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
                using var response = await client.PostAsync(webhook, content, ct);
                int status = (int)response.StatusCode;
                string body = await ReadLimitedAsync(response.Content, ct);
                string contentType = response.Content.Headers.ContentType?.ToString() ?? "text/plain; charset=utf-8";

                TimeSpan? retryAfter = RecordResponse(state, response, kindWord);
                return new DiscordRelayResult(status, body, contentType,
                    retryAfter is TimeSpan wait ? Seconds(wait) : null,
                    $"Forum post ({kindWord}) with {fileSummary} relayed: Discord answered {status}.");
            }
            catch (HttpRequestException ex)
            {
                return Unreachable(ex, kindWord, fileSummary);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                return Unreachable(ex, kindWord, fileSummary);
            }
            finally
            {
                foreach (var stream in streams)
                {
                    await stream.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// The error of the first file that breaks the limits: a field other than <c>files[0]</c> to <c>files[3]</c>, a
        /// field sent twice, a content type other than the three the client sends, or too many bytes. Null when all pass.
        /// </summary>
        public static string? ValidateFiles(IReadOnlyList<DiscordRelayFile> files, long maxFileBytes, long maxTotalBytes)
        {
            if (files.Count > MaxFiles)
            {
                return $"At most {MaxFiles} files can be attached.";
            }
            var seen = new HashSet<int>();
            long total = 0;
            foreach (var file in files)
            {
                if (file.Index < 0 || file.Index >= MaxFiles || !seen.Add(file.Index))
                {
                    return $"Files must be sent as files[0] to files[{MaxFiles - 1}], each once.";
                }
                if (!AllowedContentTypes.Contains(file.ContentType, StringComparer.Ordinal))
                {
                    return "A file has a content type that cannot be posted.";
                }
                if (string.IsNullOrEmpty(file.FileName) || file.FileName.Length > MaxFileNameLength)
                {
                    return "A file has no valid file name.";
                }
                if (file.Length > maxFileBytes)
                {
                    return "A file is too large.";
                }
                total += file.Length;
            }
            if (total > maxTotalBytes)
            {
                return "The files are too large together.";
            }
            return null;
        }

        /// <summary>
        /// The payload Discord receives: the caller's <c>content</c> (a string of at most 2000 characters), its
        /// attachment entries with only <c>id</c>, <c>filename</c> and <c>description</c>, and every mention suppressed.
        /// Everything else the caller sent is dropped. Null, with <paramref name="error"/>, when the payload is refused.
        /// </summary>
        public static string? BuildPayload(string? payloadJson, IReadOnlyList<DiscordRelayFile> files, out string? error)
        {
            error = null;
            if (string.IsNullOrEmpty(payloadJson))
            {
                error = "payload_json is missing.";
                return null;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(payloadJson, new JsonDocumentOptions { MaxDepth = 16 });
            }
            catch (JsonException)
            {
                error = "payload_json is not valid JSON.";
                return null;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "payload_json is not a JSON object.";
                    return null;
                }
                if (!root.TryGetProperty("content", out JsonElement contentElement) || contentElement.ValueKind != JsonValueKind.String)
                {
                    error = "payload_json has no content.";
                    return null;
                }
                string content = contentElement.GetString()!;
                if (content.Length > MaxContentLength)
                {
                    error = $"The message is longer than {MaxContentLength} characters.";
                    return null;
                }

                var fileNames = files.ToDictionary(f => f.Index, f => f.FileName);
                var attachments = new List<(int Id, string FileName, string? Description)>();
                if (root.TryGetProperty("attachments", out JsonElement attachmentsElement) && attachmentsElement.ValueKind != JsonValueKind.Null)
                {
                    if (attachmentsElement.ValueKind != JsonValueKind.Array)
                    {
                        error = "payload_json attachments is not an array.";
                        return null;
                    }
                    var ids = new HashSet<int>();
                    foreach (JsonElement entry in attachmentsElement.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object
                            || !entry.TryGetProperty("id", out JsonElement idElement)
                            || idElement.ValueKind != JsonValueKind.Number
                            || !idElement.TryGetInt32(out int id)
                            || !fileNames.ContainsKey(id)
                            || !ids.Add(id))
                        {
                            error = "An attachment entry does not match a file sent.";
                            return null;
                        }

                        string fileName = fileNames[id];
                        if (entry.TryGetProperty("filename", out JsonElement nameElement) && nameElement.ValueKind != JsonValueKind.Null)
                        {
                            if (nameElement.ValueKind != JsonValueKind.String
                                || string.IsNullOrEmpty(nameElement.GetString())
                                || nameElement.GetString()!.Length > MaxFileNameLength)
                            {
                                error = "An attachment has no valid file name.";
                                return null;
                            }
                            fileName = nameElement.GetString()!;
                        }

                        string? description = null;
                        if (entry.TryGetProperty("description", out JsonElement descriptionElement)
                            && descriptionElement.ValueKind != JsonValueKind.Null)
                        {
                            if (descriptionElement.ValueKind != JsonValueKind.String
                                || descriptionElement.GetString()!.Length > MaxDescriptionLength)
                            {
                                error = $"An attachment description is not text of at most {MaxDescriptionLength} characters.";
                                return null;
                            }
                            description = descriptionElement.GetString();
                        }
                        attachments.Add((id, fileName, description));
                    }
                }

                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    writer.WriteString("content", content);
                    if (attachments.Count > 0)
                    {
                        writer.WriteStartArray("attachments");
                        foreach (var (id, fileName, description) in attachments)
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("id", id);
                            writer.WriteString("filename", fileName);
                            if (description != null)
                            {
                                writer.WriteString("description", description);
                            }
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                    }
                    writer.WriteStartObject("allowed_mentions");
                    writer.WriteStartArray("parse");
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        /// <summary>
        /// Remembers what Discord said about the webhook: a wait after a 429 or when the bucket is empty, and a pause
        /// after a refusal of the webhook itself. Returns the wait to pass on to the caller, if any.
        /// </summary>
        private TimeSpan? RecordResponse(WebhookState state, HttpResponseMessage response, string kindWord)
        {
            int status = (int)response.StatusCode;
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (status == 404 || status == 401 || status == 403)
            {
                DateTimeOffset until = status == 404 ? DateTimeOffset.MaxValue : now + CredentialRefusalPause;
                Volatile.Write(ref state.DisabledUntilTicks, until.UtcTicks);
                string pause = status == 404 ? "until the site restarts" : "for 10 minutes";
                _logger.LogError("Discord answered {Status} to the {Kind} webhook; posts of this kind answer 503 {Pause}.",
                    status, kindWord, pause);
                SentrySdk.CaptureMessage($"Discord answered {status} to the {kindWord} webhook; the relay answers 503 {pause}.",
                    SentryLevel.Error);
                return null;
            }

            TimeSpan? wait = null;
            if (status == 429)
            {
                wait = ParseSeconds(response.Headers.TryGetValues("Retry-After", out var retryAfter) ? retryAfter.FirstOrDefault() : null)
                    ?? FallbackRetryAfter;
            }
            else if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
                && remaining.FirstOrDefault() == "0"
                && response.Headers.TryGetValues("X-RateLimit-Reset-After", out var resetAfter))
            {
                wait = ParseSeconds(resetAfter.FirstOrDefault());
            }

            if (wait is TimeSpan w && w > TimeSpan.Zero)
            {
                long until = (now + w).UtcTicks;
                long current = Volatile.Read(ref state.WaitUntilTicks);
                if (until > current)
                {
                    Volatile.Write(ref state.WaitUntilTicks, until);
                }
                if (status == 429)
                {
                    _logger.LogWarning("Discord rate-limited the {Kind} webhook for {Seconds} s.", kindWord, Seconds(w));
                    return w;
                }
            }
            return null;
        }

        private DiscordRelayResult Unreachable(Exception ex, string kindWord, string fileSummary)
        {
            // HttpClient's messages name the host at most, never the webhook path.
            _logger.LogError("Forum post ({Kind}) with {Files}: Discord could not be reached ({ExceptionType}).",
                kindWord, fileSummary, ex.GetType().Name);
            SentrySdk.CaptureMessage($"Forum post ({kindWord}): Discord could not be reached ({ex.GetType().Name}).", SentryLevel.Error);
            return Refuse(502, "Discord could not be reached. Please try again later.",
                $"Forum post ({kindWord}) with {fileSummary} failed: Discord could not be reached ({ex.GetType().Name}).");
        }

        private static DiscordRelayResult Refuse(int status, string message, string logMessage, TimeSpan? retryAfter = null) =>
            new(status, message, "text/plain; charset=utf-8", retryAfter is TimeSpan wait ? Seconds(wait) : null, logMessage);

        private static int Seconds(TimeSpan wait) => (int)Math.Max(1, Math.Ceiling(wait.TotalSeconds));

        private static TimeSpan? ParseSeconds(string? text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0
                ? TimeSpan.FromSeconds(Math.Min(seconds, 3600))
                : null;

        private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
        {
            await using Stream stream = await content.ReadAsStreamAsync(ct);
            byte[] buffer = new byte[MaxForwardedBodyBytes];
            int total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct)) > 0)
            {
                total += read;
            }
            return Encoding.UTF8.GetString(buffer, 0, total);
        }

        private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
