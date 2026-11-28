# Sentry Crash Logging Architecture for Overseer

> The website (MobileGnollHackLogger) has its own, backend-only Sentry setup: see [website-sentry-logging.md](../website-sentry-logging.md).

This document details the architectural design and implementation of Sentry crash logging in the Overseer ASP.NET Core & Angular application.

---

## AI Skill Automation

Two specialized AI agent skills manage Sentry diagnostics and logging architecture:
- `sentry_logging_architecture`: Reference documentation for the logging architecture, proxy tunneling, and suppression rules.
- `overseer_sentry_issue_fixing`: Systematic workflow and indirect prompt injection defenses for diagnosing and resolving Sentry errors.

---

## 1. Core Architectural Principle: Application Handling vs Sentry Error Logging

A core rule of Overseer's logging architecture is the strict separation between **Application Error Handling** and **Sentry Crash Logging**:

- **Application Error Handling**: Operational events and expected network failures (transient connection drops, third-party AI provider outages, user invalid API keys, wrong model names, quota limits) are **handled gracefully in code**:
  - `ChatService.cs` retries transient HTTP errors using exponential backoff (1s, 5s, 10s, 20s, 30s, 60s).
  - Friendly `ChatEvent` error events are streamed to the client UI via SignalR.
  - REST controllers return clean HTTP `BadRequest` responses with descriptive JSON payloads.
  - Usage and provider budget depletion are recorded in the database for admin alerts and telemetry.
- **Sentry Crash Logging**: Sentry is reserved **exclusively for unexpected bugs, runtime crashes, and unhandled software defects** (such as `NullReferenceException`, unhandled database exceptions, backend logic bugs, or unhandled Angular frontend crashes).
- **Suppression from Sentry**: Operational failures, upstream AI provider 5xx/429 outages, and client-side network disconnects are **normal application conditions**, NOT software bugs. Therefore, they are filtered and dropped before reaching Sentry.

---

## 2. Server-Side Architecture: `AuthSentryEventProcessor`

`AuthSentryEventProcessor` (`Overseer/Services/AuthSentryEventProcessor.cs`) is registered as an `ISentryEventProcessor` in ASP.NET Core Dependency Injection:

1. **Authentication Gate**:
   - If an `HttpContext` is present and the request is unauthenticated (`IsAuthenticated != true`), the Sentry event is dropped immediately. This eliminates scanner, crawler, and bot noise from polluting crash reports.
   - Note the exact shape of the guard, because other code depends on it: the condition is `httpContext != null && …IsAuthenticated != true`, so an event raised with **no** `HttpContext` at all — a crash inside a background task or a streaming turn that outlived its request — is **kept**, not dropped.
2. **External Service & Tool Host Registry**:
   - Each supported provider class (`GoogleProvider`, `AnthropicProvider`, `OpenAiResponsesProvider`) declares a public collection `ProviderHosts`.
   - External lookup tools (`ExternalToolHosts`) declare external hosts used by tools (`GitHubHosts` for `api.github.com` & `github.com`).
   - `AuthSentryEventProcessor` aggregates these into `ExternalServiceHosts`.
3. **External Upstream 5xx, 429, and Transient Network Filtering**:
   - Synthetic HTTP events from Sentry's `SentryHttpFailedRequestHandler` and raw `HttpRequestException` instances targeting external service hosts are inspected.
   - Any status code in the **500–599** range, status code **429**, and network connection drop exceptions are dropped (`return null`).
4. **Scrubbing of every event that is actually sent**:
   - Runs last, after the drop rules, on the events that survive them. `Scrub` removes:
     - **Request headers** named `Authorization`, `Cookie`, `Set-Cookie`, `Proxy-Authorization`, `X-XSRF-TOKEN`, `X-Api-Key` and `X-Sentry-Auth`, each replaced with `[scrubbed]`; the separate `Request.Cookies` property is blanked as well.
     - **Query parameter values** named `token`, `key`, `apiKey`, `api_key`, `password`, `code`, `secret` and `access_token`, in both `Request.QueryString` and the query part of `Request.Url`. Names are matched **exactly** and case-insensitively, never as substrings, so `code` does not also blank `postcode`. The shape of the query is preserved — only values are replaced — because the shape is often what makes a report actionable.
     - **The user record**: `User.Email`, `User.Username`, `User.IpAddress` and `User.Other`. These are the fields that make a crash report personal data, and none of them is needed to triage one: the authenticated session is already known to Overseer.
   - Tags carrying any of the sensitive parameter names are scrubbed too, since a tag is a common route for a URL fragment to reach Sentry sideways.
   - **Breadcrumbs** get the same query-value scrubbing in their message and data, through `AuthSentryEventProcessor.ScrubBreadcrumb`, registered with `SetBeforeBreadcrumb` in `Program.cs`. ASP.NET Core's "Request starting" log entry becomes a breadcrumb carrying the full URL, and an event processor cannot replace an event's breadcrumbs, so this runs as each breadcrumb is recorded. A name counts only after `?` or `&`, so `postcode=` is kept.
5. **Preservation of Internal Errors**:
   - Internal endpoint errors and unexpected controller exceptions are preserved and reported to Sentry with full stack traces and breadcrumbs.

### 2.1 Pinned SDK Options

`UseSentry` in `Program.cs` sets two options explicitly:

| Option | Value | Why it is pinned |
|---|---|---|
| `SendDefaultPii` | `false` | Prevents the SDK attaching the user's IP address, name and address to every event. |
| `MaxRequestBodySize` | `RequestSize.None` | Prevents request payloads being attached. For `/api/chat/send` the payload **is** the user's message and their attachments. |

Both are already the defaults of the `Sentry.AspNetCore` version pinned in `Overseer/Overseer.csproj` — read the version from that file, never from a document, because a number written down here drifts silently. They are set anyway so that an SDK upgrade, or an option set from configuration elsewhere, cannot widen the reported surface without this file changing. The pinning is bookkeeping; the substantive protection is the scrubbing in §2 item 4.

Two properties of the SDK 7 line matter here:

- **`Logging:Sentry` may hold only log levels.** A `Logging` → `Sentry` section in a server's configuration may contain `MinimumEventLevel`, `MinimumBreadcrumbLevel` and `LogLevel` rules and nothing else. Any other key, such as a `Dsn`, makes Overseer fail at startup. SDK options belong in a top-level `Sentry` section; the DSN comes from `SentryDSN`.
- **The SDK replaces some query values itself.** In an event's request it writes `[Filtered]` over the values of some query parameters before `AuthSentryEventProcessor` writes `[scrubbed]` over its own list, so an event can show either. It does not filter log-message breadcrumbs such as "Request starting", so the `SetBeforeBreadcrumb` scrubbing stays necessary.

#### Angular client

`Sentry.init` in `Overseer/ClientApp/src/main.ts` sets `sendClientReports: false` and removes the `BrowserSession` integration, so the client sends no session or client-report envelopes. It leaves `dataCollection` and `attachStacktrace` at the defaults of the `@sentry/angular` major in `Overseer/ClientApp/package.json` (SDK 11), by decision on 2026-10-02. Under those defaults:

- **Client events carry the user's IP address.** `dataCollection.userInfo` is on, so the client asks Sentry's ingestion to infer the address (`infer_ip: "auto"`), and `SentryTunnelController` forwards the browser's address as `X-Forwarded-For`. `AuthSentryEventProcessor` and `SendDefaultPii = false` apply to server events only; they never see a client event passing through the tunnel.
- **The page's `Referer` and `User-Agent` are attached** as request headers by the default `httpContextIntegration`, with the page URL. A browser exposes no other request headers to the SDK.
- **Cookies and HTTP bodies are not collected**: only `httpClientIntegration` collects them, and it is not enabled.
- **Messages and non-`Error` exceptions carry a synthetic stack trace** (`attachStacktrace`), which can change how Sentry groups them.

**Re-check on change.** If `httpClientIntegration` is ever added, the SDK 11 defaults would collect cookies and HTTP bodies of failed requests as well: decide on `dataCollection` at that point, and on every Sentry SDK major, record here what its defaults collect.

## 3. Zero DSN Exposure & Secure Tunneling

The Sentry DSN is considered sensitive in Overseer to prevent unauthenticated actors from forging crash reports or staging Indirect Prompt Injection attacks against the AI triage assistant.

1. **Frontend Configuration (`main.ts`)**:
   - The Angular frontend initializes Sentry with a placeholder DSN (`https://placeholder@placeholder.ingest.sentry.io/0`) and sets `tunnel: '/api/sentry/log'`.
   - A custom transport using `Sentry.makeFetchTransport` sets `credentials: 'include'` so browser cookies accompany tunnel requests.
2. **Backend Proxy (`SentryTunnelController`)**:
   - Protected by `[Authorize]` and rate-limited (`TunnelRateLimit`).
   - Safely parses the envelope header, rewrites the `dsn` and `public_key` to match server secrets, and forwards the payload to Sentry's ingest servers.
   - Ignores any incoming host in the envelope to completely eliminate Server-Side Request Forgery (SSRF).

---

## 4. Frontend Error Filtering & RxJS Subscriptions

### 4.1 Sentry `beforeSend` Network Error Filter (`main.ts`)
When using `@angular/common/http` with `withFetch()`, transient connection drops (e.g. mobile device sleep/wake, Wi-Fi to cellular roaming) throw native browser errors (`TypeError: Failed to fetch`, WebKit `TypeError: Load failed`, `DOMException: AbortError`). In Angular, Zone.js and RxJS wrap these errors inside `rejection`, `ngOriginalError`, or `error` properties.

To ensure transient client disconnects never create spurious issues in Sentry, `beforeSend` uses `isHttpOrNetworkError(err)`:
- Inspects direct and nested `HttpErrorResponse` instances (`instanceof HttpErrorResponse` and `err?.name === 'HttpErrorResponse'`).
- Checks error messages against known native fetch error signatures (`failed to fetch`, `networkerror`, `load failed`, `fetch failed`, `aborterror`, `timeout`).
- Recursively unwraps Zone.js and Angular wrapper properties (`err.rejection`, `err.ngOriginalError`, `err.originalError`, `err.error`).
- Inspects `event.exception.values` in Sentry's normalized payload as a fallback.

### 4.2 RxJS Subscription Error Handling Requirement
In Angular/RxJS, any observable subscription (`observable.subscribe(...)`) that does not provide an `error:` callback will cause unhandled errors to bubble straight to Angular's global `ErrorHandler` (`Sentry.createErrorHandler()`).
- **Rule**: All HTTP observable subscriptions in components MUST supply an `error:` callback (e.g. `.subscribe({ next: (res) => { ... }, error: (err) => { ... } })`).
- If an error is non-fatal or handled elsewhere, an explicit empty error callback `error: () => {}` or debug log callback `error: (err) => this.debugService.log(...)` must be provided.

---

## 5. Summary Error Filtering Matrix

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
