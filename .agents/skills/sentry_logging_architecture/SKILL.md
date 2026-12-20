---
name: sentry_logging_architecture
description: Documentation of the Sentry crash logging architecture for the Overseer project, including the tunnel endpoint, authentication filtering, AI provider error suppression, and source map exclusion logic. Also covers the website's (MobileGnollHackLogger) backend-only Sentry setup, its WebsiteSentryEventProcessor, and the category allowlist that decides which ILogger entries the website sends to Sentry Logs.
---

# Sentry Logging Architecture for Overseer

This document explains the architecture implemented for Sentry crash logging in the Overseer ASP.NET Core & Angular application.

---

## 1. Core Architectural Principle: Application Handling vs Sentry Error Logging

A foundational principle of Overseer's logging architecture is the strict separation between **Application Error Handling** and **Sentry Crash Logging**:

- **Application Error Handling**: When operational errors occur (e.g., transient network drops, AI provider overload, invalid user API keys, wrong model names, quota limits), the application **MUST handle them gracefully**:
  - Retry transient HTTP errors using exponential backoff in `ChatService.cs`.
  - Stream clear, structured user-facing messages to the frontend via SignalR (`ChatEvent { Type = "error", Data = "..." }`).
  - Return clean HTTP `BadRequest` responses with descriptive messages in REST controllers (e.g. `SettingsController.cs`).
  - Record usage and provider budget depletion in the database for administrative reporting.
- **Sentry Crash Logging**: Sentry is reserved **exclusively for unexpected bugs, runtime crashes, and unhandled software defects** (such as `NullReferenceException`, unhandled database connection failures, logic bugs, or unhandled Angular frontend crashes).
- **Suppression from Sentry**: Operational failures, upstream third-party AI provider outages (5xx/429), and user misconfigurations are **normal application events**, NOT application bugs. Therefore, they are **dropped and not sent to Sentry**.

---

## 2. Error Filtering & Suppression Matrix

The table below outlines how various errors are handled in the application and why/how they are filtered from Sentry:

| Error Category | Specific Status / Exception | Handled in Application Logic | Sentry Outcome & Mechanism |
|---|---|---|---|
| **AI Provider Overload & Server Outages** | `429`, `500`, `501`, `502`, `503`, `504`, `529`, and all 5xx status codes targeting AI providers | `ChatService.cs` retries transient errors with exponential backoff (1s, 5s, 10s, 20s, 30s, 60s). If max retries are exceeded, streams a friendly `ChatEvent` error message to the client. | **Dropped (Filtered)**: `AuthSentryEventProcessor` intercepts Sentry synthetic HTTP events and `HttpRequestException`s matching `AiProviderHosts` and returns `null`. |
| **Invalid User API Key** | `401 Unauthorized` (OpenAI, Anthropic), `400 Bad Request` / `403 Forbidden` (Google) | `ChatService.cs` yields a `ChatEvent` error; `SettingsController.cs` returns `BadRequest(new { message = ... })`. | **Not Logged**: Sentry `SentryHttpMessageHandler` only captures 5xx by default; no unhandled exception is thrown. |
| **Non-existent / Invalid Model ID** | `404 Not Found` (OpenAI, Anthropic, Google), `400 Bad Request` | `ChatService.cs` streams the provider error body back to the user; `SettingsController.cs` returns `BadRequest`. | **Not Logged**: 4xx responses are ignored by Sentry HTTP handler; application handles inline without throwing. |
| **Model Parameter Mismatch / Context Exceeded** | `400 Bad Request` | `ChatService.cs` streams the error body to the client UI. | **Not Logged**: 4xx ignored by Sentry; application handles gracefully. |
| **Budget / Quota Exhaustion** | `402 Payment Required`, `429 insufficient_quota` | Recorded in database via `SystemAiConfigService.RecordErrorAsync`; informs user via SignalR. | **Not Logged**: Handled inline without throwing unhandled exceptions. |
| **Missing API Key / Unsupported Provider** | Pre-flight validation | `ChatService.cs` pre-validates keys/providers before sending network requests; yields user-facing error. | **Not Logged**: Never executes network call; no exception thrown. |
| **Unauthenticated Bot / Probe** | `401 Unauthorized`, `403 Forbidden` on web routes | ASP.NET Core Identity authentication middleware rejects request. | **Dropped (Filtered)**: `AuthSentryEventProcessor` drops any event where `httpContext.User.Identity.IsAuthenticated != true`. |
| **Frontend HTTP Failure & Network Drops** | Any HTTP 4xx/5xx in Angular client, `TypeError: Failed to fetch`, `AbortError`, `NetworkError` | Angular components display toasts/banners to the user; provide `error:` callbacks on RxJS subscriptions. | **Dropped (Filtered)**: Angular `beforeSend` hook in `main.ts` recursively unwraps Zone.js/RxJS errors and drops all `HttpErrorResponse` and browser-native fetch dropouts to prevent duplicate noise and spurious reports from device sleep/roaming. |
| **Unexpected App Bug / Crash** | `NullReferenceException`, unhandled 500 in controllers, unhandled Angular crash | Global exception handler / Angular error handler. | **Logged to Sentry ✅**: Full stack trace and breadcrumbs captured for developer triage. |

---

## 3. Frontend Error Handling & Sentry Filtering Architecture

### 3.1 Sentry `beforeSend` Network Error Filter (`main.ts`)
When using `@angular/common/http` with `withFetch()`, transient connection drops (e.g. mobile device sleep, network switching) throw native browser errors (`TypeError: Failed to fetch`, WebKit `TypeError: Load failed`, `DOMException: AbortError`). In Angular, Zone.js and RxJS may wrap these errors inside `rejection`, `ngOriginalError`, or `error` properties.

To ensure transient client disconnects never create spurious issues in Sentry:
1. **`isHttpOrNetworkError(err)` Helper**:
   - Inspects direct and nested `HttpErrorResponse` instances (`instanceof HttpErrorResponse` and `err?.name === 'HttpErrorResponse'`).
   - Checks error messages against known native fetch error signatures (`failed to fetch`, `networkerror`, `load failed`, `fetch failed`, `aborterror`, `timeout`).
   - Recursively unwraps Zone.js / Angular wrapper properties (`err.rejection`, `err.ngOriginalError`, `err.originalError`, `err.error`).
2. **`event.exception.values` Inspection**:
   - Inspects normalized exception values in Sentry's `event` payload as a fallback in case raw exception references were lost during transmission.

### 3.2 RxJS Subscription Error Handling Requirement
In Angular/RxJS, any observable subscription (`observable.subscribe(...)`) that does not provide an `error:` callback will cause unhandled errors to bubble straight to Angular's global `ErrorHandler` (`Sentry.createErrorHandler()`).
- **Rule**: All HTTP observable subscriptions in components MUST supply an `error:` callback (e.g. `.subscribe({ next: (res) => { ... }, error: (err) => { ... } })`).
- If an error is non-fatal or handled elsewhere, an explicit empty error callback `error: () => {}` or debug log callback `error: (err) => this.debugService.log(...)` must be provided.

---

## 4. Architecture of `AuthSentryEventProcessor`

`AuthSentryEventProcessor` (`Overseer/Services/AuthSentryEventProcessor.cs`) is registered as an `ISentryEventProcessor` in ASP.NET Core DI:

1. **Authentication Check**:
   - If `HttpContext` exists and the user is not authenticated (`IsAuthenticated != true`), the event is immediately discarded to eliminate external scanner and bot noise.
   - The exact shape matters, because other work depends on it: the guard is `httpContext != null && …IsAuthenticated != true`, so an event raised with **no** `HttpContext` — a crash in a background task, or in a streaming turn that outlived its request — is **kept**, not dropped.
2. **External Service & Tool Host Registry**:
   - Each supported provider class (`GoogleProvider`, `AnthropicProvider`, `OpenAiResponsesProvider`) declares a public static collection `ProviderHosts`.
   - External lookup tools (`ExternalToolHosts`) declare external hosts used by tools (`GitHubHosts` for `api.github.com` & `github.com`).
   - `AuthSentryEventProcessor` aggregates these into `ExternalServiceHosts`.
3. **External Upstream 5xx, 429, and Transient Network Filtering**:
   - Synthetic HTTP events from Sentry's `SentryHttpFailedRequestHandler` and raw `HttpRequestException` instances targeting external service hosts are inspected.
   - Any status code in the **500–599** range (including 500, 501, 502, 503, 504, 529), status code **429**, and network connection drop exceptions are dropped (`return null`).
4. **Scrubbing (`Scrub`)**:
   - Runs last, after the drop rules, on every event that is actually sent.
   - **Headers** `Authorization`, `Cookie`, `Set-Cookie`, `Proxy-Authorization`, `X-XSRF-TOKEN`, `X-Api-Key`, `X-Sentry-Auth` become `[scrubbed]`; the separate `Request.Cookies` property is blanked too.
   - **Query values** named `token`, `key`, `apiKey`, `api_key`, `password`, `code`, `secret`, `access_token` are blanked in `Request.QueryString` and in the query part of `Request.Url`. Names match **exactly**, case-insensitively — never as substrings, so `code` does not also blank `postcode`. Only values change; the shape of the query is preserved because the shape is usually what makes a report actionable.
   - **User record**: `User.Email`, `User.Username`, `User.IpAddress` and `User.Other` are cleared. These are the fields that make a crash report personal data, and none is needed to triage one.
   - Tags carrying any of those parameter names are scrubbed as well.
   - **Breadcrumbs** are scrubbed separately, in `ScrubBreadcrumb` registered with `SetBeforeBreadcrumb` in `Program.cs`: the same query names are blanked in a breadcrumb's message and data wherever they follow `?` or `&`. `Scrub` cannot do it, because an event's breadcrumbs cannot be replaced in a processor, and ASP.NET Core's "Request starting" log breadcrumb carries the full URL.
5. **Preservation of Internal Errors**:
   - If an internal endpoint or internal service fails with an unexpected exception or 500 error, `AuthSentryEventProcessor` preserves the event so developers are alerted in Sentry.

### Pinned SDK options

`UseSentry` in `Program.cs` sets `SendDefaultPii = false` (no IP, name or address on any event) and `MaxRequestBodySize = RequestSize.None` (no request payloads — and for `/api/chat/send` the payload *is* the user's message and their attachments). Those are server options: the Angular client uses the SDK 11 `dataCollection` defaults, so client events carry the user's IP address — `docs/overseer/sentry-logging-architecture.md` §2.1, *Angular client*, has what the client sends.

Both are already the defaults of the `Sentry.AspNetCore` version pinned in `Overseer/Overseer.csproj`. **Read the version from that file, never from this skill**: a version number written into a document drifts silently. They are pinned so an SDK upgrade cannot widen the surface without `Program.cs` changing; the substantive protection is the scrubbing above.

---

## 5. Zero DSN Exposure & Secure Tunneling

The Sentry DSN is considered a sensitive secret in Overseer to prevent unauthenticated actors from forging crash reports or staging Prompt Injection attacks against the AI triage assistant.

1. **Frontend Configuration**:
   - The Angular frontend initializes Sentry with a placeholder DSN and sets `tunnel: '/api/sentry/log'`.
   - A custom transport using `Sentry.makeFetchTransport` sets `credentials: 'include'` so browser cookies accompany tunnel requests.
2. **Backend Proxy (`SentryTunnelController`)**:
   - Protected by `[Authorize]` and rate-limited (`TunnelRateLimit`).
   - Safely parses the envelope header, rewrites the `dsn` and `public_key` to match server secrets, and forwards the payload to Sentry's ingest servers.
   - Ignores any incoming host in the envelope to completely eliminate Server-Side Request Forgery (SSRF).

---

## 6. Source Maps & MSBuild Exclusion

- `angular.json` sets `sourceMap: { hidden: true }`.
- The Sentry CLI (`sentry`, run through `npx`) injects Debug IDs and uploads hidden source maps to Sentry during release workflows.
- `Overseer.csproj` keeps `.map` files out of the publish output with two mechanisms, and both are needed:
  - A project-level `Content Remove` keeps the maps out of the Web SDK's static web assets, and therefore out of the publish output and its `.br`/`.gz` copies. Without it, every map present in `wwwroot` when the project is evaluated is published, whatever `PublishAngular` excludes:
    ```xml
    <Content Remove="wwwroot\**\*.map" />
    ```
  - The `PublishAngular` target's `DistFiles` exclusion keeps out the maps that `ng build` creates during the publish, after evaluation:
    ```xml
    <DistFiles Include="wwwroot\**" Exclude="wwwroot\**\*.map" />
    ```
- The upload reads `Overseer/wwwroot`, so it is valid only while `wwwroot` matches the publish output file for file; see `overseer_sentry_sourcemaps_upload` Step 3.

---

## 7. The Website (MobileGnollHackLogger)

The website reports **backend errors only** — no browser SDK, no tunnel, no source maps — to its **own Sentry project, `account`**, never to Overseer's. `docs/website-sentry-logging.md` is the full description.

- **`WebsiteSentryEventProcessor`** (`MobileGnollHackLogger/Monitoring/`) has four drop rules: an exception chain containing `BadHttpRequestException` (malformed or truncated uploads, answered 400); only when `RequestAborted` is cancelled, a chain containing `OperationCanceledException`, `IOException` or a `SqlException` "Operation cancelled by user"; EF Core's exception-less error logs inside a request (see *Duplicates* below); and an `AntiforgeryValidationException` logged by `Microsoft.AspNetCore.Antiforgery.DefaultAntiforgery`, an unreadable antiforgery cookie that the framework replaces (ACCOUNT-7). A lost Data Protection key ring is reported by `Program.cs` at startup, not by that event. The chain walk includes every member of an `AggregateException` — `LogController.Post` copies its uploads with `Task.WaitAll`.
- It scrubs the same headers, user fields and query keys as `AuthSentryEventProcessor`, plus the query keys `email` and `userId`, which the Identity `ConfirmEmail`, `ConfirmEmailChange` and `ResetPassword` links carry. **Breadcrumbs are scrubbed too**, in `ScrubBreadcrumb` registered with `SetBeforeBreadcrumb`, as in Overseer (§ 4).
- **Never adopt Overseer's unauthenticated-request drop here.** The leaderboards and dumplogs are public and the game client authenticates with credentials in the form body, not a cookie, so nearly every website request is unauthenticated: the rule would discard almost every event.
- **Game API catch blocks** (`LogController`, `BonesController`, `ReplayController`, `SaveFileTrackingController`) that answer 500 for a server-side failure call `SentrySdk.CaptureException(ex);` as their first statement. Blocks for client input (Base64 parsing, `Decrypt`), the 410 `InvalidOperationException` outcome, expected concurrency conflicts and the Identity pages' email-sending catches must **not** capture.
- **Duplicates**: for a database failure EF Core logs at Error with no exception attached, under `Microsoft.EntityFrameworkCore.Database.Command` (a failed command) or `Microsoft.EntityFrameworkCore.Database.Connection` (a failed connection). Inside a request `WebsiteSentryEventProcessor` drops both log events, and the exception's own event, from `UseExceptionHandler` or a controller's capture, is the report. Outside a request the log event is kept, as the only report. ACCOUNT-9, A, B and C were one boot-time database outage reported four times, before the connection category was covered.
- **Startup waits for the database.** `Program.cs` waits up to 45 s, with a non-pooled `SqlConnection` probe (`MobileGnollHackLogger/Startup/DatabaseStartupWait.cs`), before ending the game sign-in block rows, and logs one Error if the database never answers. Never probe with `CanConnectAsync` or a pooled connection: EF Core logs a connection-error event for each failed attempt, and a failed pooled open puts SqlClient's pool into its blocking period, which rethrows the cached error for up to 60 s.
- `UseSentry` pins `SendDefaultPii = false` and `MaxRequestBodySize = RequestSize.None`: the game API form body carries the player's password. Both hosts reference the same `Sentry.AspNetCore` version (read it from the `.csproj` files) and move together.
- `GET /dev/sentry-test` (and `?throw=true`) exists only in Development, for checking the DSN and the scrubbing.
- **Sentry Logs come only from an allowlist.** `EnableLogs` is on, and `SetBeforeSendLog(WebsiteSentryEventProcessor.FilterLog)` sends an `ILogger` entry only when its category is in `WebsiteSentryEventProcessor.SentryLogCategories` (today `CloudStorageService`, `CloudController` and `DiscordRelayService`, by full type name). Never widen it to a level or a namespace: the Identity pages and `GnollHackServer.Data` log user IDs at Warning. Every template parameter of an allowlisted class is sent, so never put a user name or ID in one.
- **A log entry is dropped, never scrubbed.** A `SentryLog`'s message and parameters cannot be rewritten in the callback, so an entry whose text `ScrubText` would change is not sent at all.
- **An operational event is an `ILogger` entry in an allowlisted category, never a `SentrySdk.CaptureMessage`.** A capture opens an issue, and issues are for unexpected bugs (§ 1). ACCOUNT-8 was a capture per created container; a capture that is kept, such as the container-cap refusal, has a fixed message and puts its values in tags and extras.
