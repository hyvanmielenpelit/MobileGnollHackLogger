# Sentry Error Reporting for the Website (MobileGnollHackLogger)

The website — the Razor Pages and the game API controllers under `Areas/API/` — reports backend errors to Sentry through `Sentry.AspNetCore`. There is no client-side reporting: no browser SDK, no tunnel endpoint, no source maps.

Overseer has its own, larger setup; see [overseer/sentry-logging-architecture.md](overseer/sentry-logging-architecture.md).

---

## 1. What Is Reported

- **Unhandled exceptions.** `UseExceptionHandler("/Error")` in production and the developer exception page in Development both log the exception at Error, and the SDK reports it.
- **`ILogger` entries at Error level.** Four exist today:
  - `Areas/Identity/Pages/Account/Register.cshtml.cs`: recording the Terms acceptance failed.
  - `Areas/Identity/Pages/Account/Manage/DeletePersonalData.cshtml.cs`: the account deletion review email could not be sent. This email goes to the operator's `AccountHold:ReviewNotificationEmail` address and is the operator's only signal that a deletion is waiting for review, so it is the one email failure that is reported.
  - `Program.cs`, at startup in Staging and Production: `PrivacySettings:DataProtectionKeysPath` is not set, so the Data Protection key ring falls back to the framework default location. See [website-data-protection.md](website-data-protection.md).
  - `Program.cs`, at startup: *The database did not accept connections within 45 seconds of startup.* The database was still unreachable when the startup wait (below) ended, so the website's game sign-in block rows from before the restart were not ended. The site starts anyway, and its requests fail until the database is back.
- **The game API's caught server failures.** Each catch block that answers 500 for a server-side failure calls `SentrySdk.CaptureException(ex);` before its database request log entry:

  | Controller | Catch blocks captured |
  |------------|-----------------------|
  | `LogController.Post` | user verification; game log insertion; the outermost catch |
  | `BonesController.Post` | user verification; adding a bones entry (`SendBonesFile`); reading the bones file and the bones request branch around it; the confirmation receipt branch that deletes the file (`ConfirmReceipt`); the outermost catch |
  | `ReplayController.Post` | user verification; the outermost catch |
  | `SaveFileTrackingController` | `Create` database insertion; `Use`; `LogInAsync` user verification and its outermost catch |

- **A cloud container refused at the cap.** `CloudStorageService.EnsureContainerAsync` captures *Cloud container refused: the area is at its container cap.* at Warning, with the tag `cloud.area` and the extras `container` and `cap`, and no user name. It is an issue because the area cannot grow until an operator deletes old containers or raises `CloudStorage:MaxContainersPerArea`. The message is fixed, so every refusal groups into one issue. A container that is created is not an issue: it is an `ILogger` entry for Sentry Logs (§ 4).

**One failure, one event.** For a database failure EF Core logs at Error before the exception reaches the exception handler or a controller's catch block: a failed command ("Failed executing DbCommand …", category `Microsoft.EntityFrameworkCore.Database.Command`), or a connection that could not be opened ("An error occurred using the connection to database …", category `Microsoft.EntityFrameworkCore.Database.Connection`). The SDK captures that log entry as a message event **without the exception**, so its duplicate detection, which matches by exception, cannot connect it to the exception's own event. Sentry issues ACCOUNT-2 alongside ACCOUNT-4 and ACCOUNT-5 showed this for commands: each failed request produced both, with the same `RequestId`. ACCOUNT-9, A, B and C showed it for connections: one database outage after a host reboot became four issues, three of them connection-error log events, before the connection category was covered.

- **Inside a request**, `WebsiteSentryEventProcessor` drops the message event (§ 2, rule 3). The report is the exception's own event, from `UseExceptionHandler` or a controller's `SentrySdk.CaptureException`, and the failed command stays in its breadcrumbs. Look there for the SQL text, with parameter values masked as long as `EnableSensitiveDataLogging` stays off.
- **Outside a request**, the message event is kept, and it is the only report. The website has no background work, so the only such database access is the startup block that ends the game sign-in block rows, and it waits for the database first (below).

**Database not ready at startup.** After a host reboot IIS can start the site before SQL Server accepts connections. Before its first query, `Program.cs` waits up to 45 seconds for the database (`MobileGnollHackLogger/Startup/DatabaseStartupWait.cs`), trying every 3 seconds with a connect timeout of at most 5 seconds. Requests queue in IIS meanwhile instead of failing. The probe is a raw, non-pooled `SqlConnection`, never EF Core's `CanConnectAsync` or a pooled connection: it goes through no EF Core code, so it logs no connection-error entries, and a failed non-pooled open does not put SqlClient's connection pool into its blocking period, in which every pooled open rethrows the cached error for up to 60 seconds. If the database is still unreachable when the wait ends, startup logs the one Error entry listed above and carries on.

The controller captures are the only report for everything else as well: file I/O under the dumplog and bones directories, xlog parsing, Identity lookups.

## 2. What Is Not Reported

- **Browser errors.** There is no client SDK.
- **Catch blocks left out on purpose:**
  - `SaveFileTrackingController.Create`, "Error parsing Sha256 from Base64 string." — client input, 400.
  - `SaveFileTrackingController.Decrypt`, "Decryption failed." — the decrypted value comes from the client, so a garbage or tampered value fails here. It answers 500 but is not a server bug, and reporting it would let any caller fill Sentry.
  - `catch (InvalidOperationException)` → 410 in `LogController.Post` and `BonesController.Post` — the handled "gone" outcome.
  - The bare `catch` around the bone counting query in `BonesController.Post`, which falls back to counts of -1 and lets the upload proceed. A broken query would surface in the next, captured, query.
  - `catch (DbUpdateConcurrencyException)` in `LogController.GetAsyncNew` — expected and ignored.
  - The email-sending catches in `ForgotPassword`, `Register` and `ResendEmailConfirmation`. These are Azure email service failures, an operational upstream class of error, and the exception text can contain the recipient's address.
- **Client protocol errors, aborted requests and unreadable antiforgery cookies**, dropped by `WebsiteSentryEventProcessor` (`MobileGnollHackLogger/Monitoring/`):
  1. An exception chain containing `BadHttpRequestException` — Kestrel's malformed or truncated request, typically a mobile client dropping mid-upload. Answered with 400.
  2. When the request was aborted (`HttpContext.RequestAborted` is cancelled) **and** the chain contains an `OperationCanceledException`, an `IOException`, or a `SqlException` whose message contains "Operation cancelled by user". Both conditions are required, so a genuine I/O or SQL failure on a live request is still reported.
  3. A message event from the logger `Microsoft.EntityFrameworkCore.Database.Command` or `Microsoft.EntityFrameworkCore.Database.Connection` with **no exception attached**, while a request is in flight (`HttpContext` is set) — EF Core's "Failed executing DbCommand" or connection-error log, whose exception is reported by its own event (§ 1). All three conditions are required. `Exception == null` matters because, if a later SDK attaches the exception to the log event, duplicate detection would drop the exception's other report, and this event would then be the only one. The logger name keeps an application's own `LogError` entries out of the rule. The request condition keeps the event at startup and in background work, where it is the only report.
  4. An event from the logger `Microsoft.AspNetCore.Antiforgery.DefaultAntiforgery` whose chain contains an `AntiforgeryValidationException` — antiforgery's Error-level *"An exception was thrown while deserializing the token."*, logged when a page generates tokens and the request's antiforgery cookie cannot be read. The framework discards that cookie and issues a new one, so the page renders normally. Both conditions are required: an `AntiforgeryValidationException` reported by any other logger is kept. A client holding a cookie from a key ring that no longer exists raises this on every visit, which is how Sentry issue ACCOUNT-7 regressed on 2026-12-20; a lost key ring is reported by the startup Error instead ([website-data-protection.md](website-data-protection.md) § 5).

  The chain walk follows `InnerException` and every member of an `AggregateException`: `LogController.Post` copies its upload streams with `Task.WaitAll`, so an upload failure arrives wrapped in one.

## 3. What Is Scrubbed and Pinned

`WebsiteSentryEventProcessor` scrubs every event it lets through:

- Request headers `Authorization`, `Cookie`, `Set-Cookie`, `Proxy-Authorization`, `X-XSRF-TOKEN`, `X-Api-Key`, `X-Sentry-Auth`, and the separate `Request.Cookies` property, become `[scrubbed]`.
- Query values named `token`, `key`, `apiKey`, `api_key`, `password`, `code`, `secret`, `access_token`, `email`, `userId` and `sig` (the signature of a SAS URL) become `[scrubbed]` in `Request.QueryString` and in the query part of `Request.Url`. Names match exactly and case-insensitively, and the query keeps its shape. `email` and `userId` are website-specific: the Identity pages `ConfirmEmail`, `ConfirmEmailChange` and `ResetPassword` carry them in their links.
- The token of a Discord webhook URL, `/api/webhooks/<id>/<token>` (also with a version, `/api/v10/webhooks/…`), becomes `[scrubbed]` wherever it appears in free text. The id stays, so an event still says which webhook it was.
- The SDK itself replaces the values of some query parameters with `[Filtered]` in an event's request, before the processor writes `[scrubbed]` over its own list. It does not do so in log breadcrumbs such as "Request starting", which is why `ScrubBreadcrumb` (the Breadcrumbs bullet below) stays.
- `User.Email`, `User.Username` and `User.IpAddress` are cleared, and so is `User.Other`.
- Tags with any of the scrubbed query names are scrubbed.
- Breadcrumbs: the same query values are blanked wherever they appear in a breadcrumb's message or data, such as the URL in ASP.NET Core's "Request starting" log entry. This runs in `ScrubBreadcrumb`, registered with `SetBeforeBreadcrumb` in `Program.cs`, because an event's breadcrumbs cannot be replaced in the event processor. A name counts only after `?` or `&`, so `postcode=` is kept.
- Sentry Logs entries are not scrubbed: one that would need it is not sent at all (§ 4).

`UseSentry` in `Program.cs` pins two options that are already the SDK defaults, so an upgrade cannot change them silently:

- `SendDefaultPii = false` — no IP address, user name or email on any event.
- `MaxRequestBodySize = RequestSize.None` — no request bodies. The game API's form body carries the player's password.

## 4. Sentry Logs

Sentry Logs holds operational records: things that happened and are worth finding later, but are not bugs. A Sentry issue is for an unexpected failure; an event such as "a container was created" is an `ILogger` entry here, never a `SentrySdk.CaptureMessage`.

- **Turned on in code.** `UseSentry` in `Program.cs` sets `EnableLogs = true` and registers `WebsiteSentryEventProcessor.FilterLog` with `SetBeforeSendLog`. The filter is in code, not in a `Logging:Sentry:LogLevel` rule, because `appsettings.json` does not reach the servers, and because such a rule would filter breadcrumbs as well: the SDK's breadcrumb provider shares the provider alias `Sentry`.
- **An allowlist of categories.** Only entries whose logger category is in `WebsiteSentryEventProcessor.SentryLogCategories` are sent: today the three game API classes `CloudStorageService`, `CloudController` and `DiscordRelayService`, by their full type names, matched exactly. Every other entry is dropped. The list is not "everything at Warning": the Identity pages and `GnollHackServer.Data` log user IDs at Warning, and EF Core logs every command at Information.
- **Dropped, not scrubbed.** A `SentryLog`'s message, template and parameters cannot be replaced in the callback, so an entry whose message or any string parameter `ScrubText` would change (a scrubbed query value or a Discord webhook token, § 3) is not sent at all. The three classes are not meant to log such URLs; if one did, the line still reaches the server's own log providers.
- **What a sent entry carries.** The level, the formatted message, a trace and span ID, and the attributes `sentry.message.template`, `sentry.message.parameter.<name>`, `sentry.environment`, `sentry.release`, `sentry.sdk.name`, `sentry.sdk.version`, `sentry.origin` and `category.name` (plus `event.id` and `event.name` when the entry has them). With `SendDefaultPii = false` it carries no user attribute, no value from an `ILogger` scope, no request URL, and nothing from an exception passed to the logger. **Every template parameter is sent**: a `{UserName}` added to a message in one of the three classes would reach Sentry. None of them logs a user name or ID today.
- **Breadcrumbs and events are unchanged.** `ILogger` entries still become breadcrumbs, and Error entries still become events, as § 1 and § 3 describe.
- **The host's log level comes first.** `ILogger` filters by `Logging:LogLevel` before any provider sees an entry, so an entry reaches Sentry Logs only if that level lets it through. See § 5 for the server setting the Information entries need.
- **Where to find them:** Sentry → Explore → Logs, project `account`. Filter on `category.name` to see one class.
- **Dropped entries are counted.** The SDK reports how many entries the callback dropped as client discards (reason `before_send`, category `log_item`), and Sentry's Stats page shows them. Only the count is sent, never an entry.

## 5. Configuration

- The website reports to its **own Sentry project, `account`**, separate from Overseer's, so its issues never mix with Overseer's.
- The DSN is read from the `SentryDSN` configuration key:
  - Development: User Secrets. From `MobileGnollHackLogger/`:
    ```bash
    dotnet user-secrets set "SentryDSN" "<dsn>"
    ```
  - Production: the host's configuration.
  - **Never in `appsettings*.json`.**
- An empty or missing `SentryDSN` disables the SDK; the website starts normally.
- The environment comes from the host (`development` / `production`) and the release from the entry assembly (`MobileGnollHackLogger@<version>`).
- The website and Overseer reference the same `Sentry.AspNetCore` version. Upgrade both together, or the shared `GnollHackServer.Data` graph can resolve two `Sentry` core versions.
- A `Logging:Sentry` section in a server's configuration may hold only log levels (`MinimumEventLevel`, `MinimumBreadcrumbLevel`, `LogLevel`). Any other key there, such as a `Dsn`, makes the site fail at startup. Put SDK options in a top-level `Sentry` section, or leave them out: the DSN comes from `SentryDSN`.
- Sentry Logs receives only what `Logging:LogLevel` lets through (§ 4). A server whose default level is above `Information` needs `"MobileGnollHackLogger.Areas.API": "Information"` under `Logging:LogLevel`, or the container-creation entry is logged nowhere. A server with no `Logging` section needs nothing: the default level is `Information`.

## 6. Testing

In Development only, `Program.cs` maps a test endpoint:

- `GET /dev/sentry-test` captures a handled exception and answers `Sentry event <id> captured.` An id of 32 zeros means the SDK is disabled, that is, `SentryDSN` was not picked up.
- `GET /dev/sentry-test?throw=true` throws an unhandled exception, shown on the developer exception page and reported to Sentry. Under the Visual Studio debugger the throw first stops as *Exception User-Unhandled*, before any middleware has seen it: press **Continue** (F5) to let the request finish. Stopping the debugger there ends the process before anything is logged, so no event is sent.

Add query values such as `?code=abc123&email=someone%40example.com&page=2` to check the scrubbing: the event in Sentry should show `code=[scrubbed]&email=[scrubbed]&page=2`, in the request and in the "Request starting" breadcrumb alike. In the request a value may show `[Filtered]` instead, when the SDK replaced it first (§ 3); either is correct.

The endpoint does not exist in production.

## 7. How It Differs from Overseer, and Why

- **No unauthenticated-request drop.** Overseer drops every event from an unauthenticated request. On the website the leaderboards and dumplogs are public, and the game client authenticates with credentials in the form body, not with a sign-in cookie, so nearly every request is unauthenticated: that rule would discard almost every event.
- **No AI-provider or tool host suppression, and no confidential-session drop.** The website has neither.
- **No tunnel and no client SDK.** Only the server reports.

The processors share their scrubbing algorithm but not their code: the website cannot reference Overseer.
