---
name: testing_guidelines
description: Guidelines for implementing and running tests, especially those interacting with external AI APIs.
---

# Testing Guidelines for Overseer

When writing or executing tests in the Overseer project, you MUST adhere to the following guidelines regarding external API consumption and integration testing conventions.

## 1. AI API Quota Protection

Tests that call external APIs (like OpenAI, Anthropic, or Google) consume quota and can cost money.

*   **Ask for Permission**: You MUST ALWAYS ask the user for explicit permission before running any test that hits an external AI API.
*   **Trait Tagging**: Every test method or class that connects to an external API must be decorated with `[Trait("Category", "UsesExternalApi")]`.
*   **Default CLI Test Command**: When running test commands in verification plans or automated testing routines, always append `--filter-not-trait "Category=UsesExternalApi"` to prevent unintended API calls and quota consumption. **This is the command for this repository's implementation plans and verification runs:**
    ```bash
    dotnet test Overseer.Tests --filter-not-trait "Category=UsesExternalApi"
    ```
    The whole-solution variant, for when the other test projects matter too:
    ```bash
    dotnet test MobileGnollHackLogger.slnx --filter-not-trait "Category=UsesExternalApi"
    ```
    The opt-in counterpart, for a deliberate live-API run, is the same argument without the `not`, plus `--explicit on`:
    ```bash
    dotnet test Overseer.Tests --filter-trait "Category=UsesExternalApi" --explicit on
    ```
*   **Explicit**: every live-API test is also `[Fact(Explicit = true)]`, so a run without the trait filter reports it as *Not run (due to explicit test filtering)* instead of calling the API. A new live test gets both the trait and `Explicit = true`. The filter stays in the default command as a second guard against a live test that omits `Explicit = true`.
    Both commands are also stated in **`AGENTS.md`**, which is loaded into every context window, so they are available without invoking this skill. The Verification Plan rules that consume them are in `server_implementation_planning`.

### 1a. What makes that command work, what makes it unsafe, and why it is spelled this way

**The repository-root `global.json` is a prerequisite, not decoration.**

```json
{
  "sdk": {
    "version": "11.0.100",
    "rollForward": "latestPatch",
    "allowPrerelease": false
  },
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

The `sdk` entry pins the .NET SDK; the `server_nuget_packages` skill explains it. The `test` entry
selects the test runner:

`Overseer.Tests` references `xunit.v3` and `Microsoft.NET.Test.Sdk`, which make it a
**Microsoft.Testing.Platform (MTP) application**. From the .NET 10 SDK onward `dotnet test`
refuses to run an MTP application through the old VSTest target and fails with

```
error : Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on
.NET 10 SDK and later. If you use dotnet test, you should opt-in to the new dotnet test experience.
```

The `test` entry above is that opt-in. Delete it and every `dotnet test` command in this
repository stops working; the error names no file, so the cause is not obvious from it.

> ⚠️ **`dotnet.config` is *not* the mechanism here, despite what current Microsoft documentation
> says.** A repository-root `dotnet.config` carrying `[dotnet.test.runner] name =
> "Microsoft.Testing.Platform"` was tried first on SDK **10.0.401** with
> `microsoft.testing.platform.msbuild` **2.3.3** and had **no effect** — `dotnet test` still routed
> to VSTest and still failed. The MSBuild target that raises the error gates on a property named
> `_SupportsGlobalJsonTestRunner`, which is the giveaway. Use `global.json` on this toolchain, and
> re-verify before switching: a change that silently reverts to the broken state looks like a
> tidy-up in review.

**The filter fails open.** This is the important one, because the filter is the only thing standing
between a routine test run and real money on a machine that has the live-test secrets configured.
A typo in either half matches nothing, therefore excludes nothing, and runs the live-API tests
silently. Measured on 2026-09-09 by discovery count:

| Filter | Tests selected |
|---|---|
| *(none)* | 1482 — the whole suite, live-API tests included |
| `--filter-not-trait "Category=UsesExternalApi"` | **1478** — correct |
| `--filter-trait "Category=UsesExternalApi"` | 4 — exactly the live-API tests |
| `--filter-not-trait "Categoy=UsesExternalApi"` *(name typo)* | 1482 — **fails open, no warning** |
| `--filter-not-trait "Category=UsesExternalApis"` *(value typo)* | 1482 — **fails open, no warning** |
| `--filter-not-trait "Category!=UsesExternalApi"` *(VSTest `!=` habit)* | 1482 — **fails open, no warning** |

The last row is the one to watch during the transition: `--filter-not-trait` takes a plain
`name=value` pair, and an operator smuggled into the value is accepted in silence.

Since 2026-10-14 the four live tests are `[Fact(Explicit = true)]`, which closes the fail-open path
for them: measured that day, discovery found 8098 tests and 4 live, and an unfiltered run executed
8094 and reported the 4 as *Not run (due to explicit test filtering)*. The table above still holds
for discovery, which lists explicit tests, and for any future live test that omits `Explicit = true`.

**So verify a filter by discovery, never by running the suite.** `--list-tests` enumerates without
executing anything, so it costs nothing. It takes a format argument (`text` or `json`); without one
it reads the next option as its format and fails:

```bash
dotnet test Overseer.Tests --list-tests text --filter-trait "Category=UsesExternalApi"
```

That must list exactly the live-API tests and nothing else. The arithmetic to check is
`unfiltered − live == filtered`, all three from discovery, and then that the filtered **execution**
total matches the filtered discovery total. As of 2026-09-09: 1482 − 4 = 1478, and a filtered run
executes 1478.

> **The four live tests fail rather than skip when their secrets are absent**
> (`LiveTestSecrets.DescribeMissing` feeds `Assert.True`), which is deliberate — see § 1's secrets
> note. The consequence for this section: on a machine **without** the secrets a run that executes
> them costs nothing and merely reports four failures, while on a machine **with** them it spends
> real money. Do not infer from a clean run on one machine that the filter is unnecessary on
> another.

**Why `--filter-not-trait` and not `--filter`.** Both select the same 1478 tests, in every command
form and under `--list-tests`, so this is not a correctness question. It is a longevity one:
Microsoft.Testing.Platform's own help describes `--filter` as *"Filter using the VSTest filter
syntax"* and links to VSTest documentation, which makes it a **compatibility shim**.
`--filter-not-trait` / `--filter-trait` are the native xunit v3 options. Since the reason this
section exists at all is that a VSTest compatibility path was removed in the .NET 10 SDK,
standardising the repository's most-repeated command on a second one would be the same bet twice.

The native pair is also harder to get dangerously wrong. The old pair was
`--filter "Category!=UsesExternalApi"` to exclude and `--filter "Category=UsesExternalApi"` to opt
in — **one character apart, with the shorter one running only the tests that cost money.** The
native pair differs by the word `not`.

> **The honest counter-argument, for whoever revisits this:** `--filter-not-trait` is an xunit v3
> *extension* option, native to the framework rather than to the platform. If this project ever
> moved off xunit v3, that option name would change, whereas VSTest filter syntax is the more
> cross-framework spelling. That is a real cost, and it was accepted because nothing suggests this
> repository is leaving xunit. `--filter "Category!=UsesExternalApi"` still works today, so an
> older plan or commit carrying it is not broken — just not the documented form.

### Package hygiene: VSTest-era references, two kept and one removed

`Overseer.Tests` is an MTP application because **`xunit.v3` makes it one** — `xunit.v3` 4.0.0 pulls
`xunit.v3.core.mtp-v2`, whose dependencies include `Microsoft.Testing.Platform` and
`Microsoft.Testing.Platform.MSBuild`. Nothing else in the project supplies that. Three references
were therefore VSTest-era leftovers rather than load-bearing parts of the test setup. Two remain,
kept for Visual Studio Test Explorer (below); one was removed:

| Package | What it is | Status |
|---|---|---|
| `Microsoft.NET.Test.Sdk` 18.10.0 | pulls `Microsoft.TestPlatform.TestHost` and `ObjectModel` — the VSTest host | not used by the CLI path; kept |
| `xunit.runner.visualstudio` 4.0.0 | the VSTest adapter | not used by the CLI path; kept |
| `coverlet.collector` 10.0.1 | a VSTest data collector | referenced in no doc, script or workflow — default-template residue; **removed on 2026-11-28**. `MobileGnollHackLogger.Tests` never had it |

**Verified on 2026-09-09:** with all three removed, `dotnet test Overseer.Tests
--filter-not-trait "Category=UsesExternalApi"` ran **1478 passed, 0 failed**. They were then
restored, and the removal was **deliberately not applied**, for one reason:
`xunit.runner.visualstudio` is plausibly what lets Visual Studio Test Explorer discover these
tests, and that cannot be verified from a terminal. **Before removing them, open Test Explorer in
Visual Studio and confirm discovery still works** — VS supports MTP natively in recent versions,
but it may need enabling. If coverage is ever wanted, note that `coverlet.collector` is driven by
VSTest's `--collect:"XPlat Code Coverage"`; the MTP equivalent is a different package
(`Microsoft.Testing.Extensions.CodeCoverage`) and a `--coverage` switch.
*   **CLI Instructions in Code**: The test file must contain a human-readable header comment instructing developers and agents on how to skip these tests during normal execution.
    ```csharp
    // To run tests while SKIPPING this file (to save AI API quota), use:
    // dotnet test MobileGnollHackLogger.slnx --filter-not-trait "Category=UsesExternalApi"
    ```
*   **Test Secrets & Configuration**: Live API credentials must be stored in User Secrets (never committed). See **[`docs/overseer/test-configuration.md`](../../../docs/overseer/test-configuration.md)** for the complete schema, setup commands, and troubleshooting guide.

> [!NOTE]
> **Solution File Format**: The repository uses the modern Visual Studio solution format **`MobileGnollHackLogger.slnx`** (not `.sln`). Use `dotnet build MobileGnollHackLogger.slnx` or `dotnet test MobileGnollHackLogger.slnx --filter-not-trait "Category=UsesExternalApi"` when building or testing the entire solution from the CLI.

## 1b. What to Expect from Live Gemini Calls

Before writing or debugging a test that calls the Google Gemini API, read
**[`docs/overseer/gemini-service-tier-measurements.md`](../../../docs/overseer/gemini-service-tier-measurements.md)**.
It records measured availability, latency, and `service_tier` behaviour per Gemini model, so
you can tell a genuine Overseer defect apart from a Google capacity condition.

The two facts that most often cause wasted debugging:

*   **The newest Gemini model may be effectively unavailable.** In the 2026-08-31 measurements,
    `gemini-3.7-flash` returned HTTP 503 or hung on **24 of 24** attempts, on both the `priority`
    and `standard` service tiers, while `gemini-3.6-flash` succeeded 24/24 in the same session.
    This is a provider capacity condition, not a bug in this codebase.
*   **Requesting `service_tier: priority` does not prevent 503s.** Google honours the request and
    fails anyway. Never write a test that asserts the absence of 503s.

Consequences for test design:

*   Apply the 429/503 tolerance in §2 below to **every** live Gemini test — it is mandatory here,
    not a nicety.
*   **Live tests must run against `gemini-3.5-flash-lite`.** The newer flash models are
    too slow for the suite: `gemini-3.6-flash` was measured at a ~2.4 s median with a
    59 s tail, and `gemini-3.7-flash` at zero successes in 24 attempts, versus ~0.7 s
    median for `gemini-3.5-flash-lite`. Never point a live test at the newest Gemini
    model, and **never choose a test model on availability alone — latency matters just
    as much.**
*   This is enforced by the allow-list in `Overseer.Tests/LiveApiModelPolicy.cs`, which
    defaults to `gemini-3.5-flash-lite` and is overridden with
    `AI:LiveTests:AllowedModels`. A disallowed model **skips** the test rather than
    failing it. When a new Gemini generation ships, treat the allow-list as something to
    re-measure, not to extend on faith.
*   Read the served tier from the response **body** (`usageMetadata.serviceTier`), never from the
    `x-gemini-service-tier` header, which Google omits on `:streamGenerateContent`.

> [!IMPORTANT]
> **The availability figures above expire.** The most recently released Gemini model is the most
> used and therefore usually the congested one. After a new Gemini generation ships, expect the
> congestion to move to the new model — re-measure rather than trusting the recorded numbers.

## 1c. What to Expect from Live Anthropic Calls

Before writing or debugging a test that calls the Anthropic API, read
**[`docs/overseer/anthropic-model-latency-measurements.md`](../../../docs/overseer/anthropic-model-latency-measurements.md)**.
It records measured latency, time-to-first-token, and availability for all seven supported Claude
models.

The picture is very different from Gemini, and the differences change how you write the test:

*   **Availability was not a problem.** 168 of 168 live calls returned HTTP 200 - no 429, no
    `529 overloaded_error`, no timeouts. Do not design Anthropic tests around scarcity the way the
    Gemini results require.
*   **Tolerate `529` anyway.** Anthropic's overload status is **`529 overloaded_error`**, not 503.
    Add it to the 429/503 tolerance rule in section 2 below - a single clean window is not a
    guarantee, and a test that fails on 529 will eventually be red through no fault of this codebase.
*   **Prefer `claude-sonnet-5` for live tests.** It was the most consistent model measured (~2.4 s
    median, worst call only 1.29x the median, nothing over 3.1 s) and the cheapest per call.
    `claude-opus-4-7` was marginally faster but costs 2.5x as much on output. **Avoid `claude-fable-5`**
    (~4.6 s median) **and `claude-sonnet-4-6`** (p90 of 7.7 s, which makes suite runtime unpredictable).
*   **Model ids carry no date suffix.** `claude-sonnet-5`, never `claude-sonnet-5-20260630` - a
    date-suffixed id returns `404 not_found_error`.
*   **Set `thinking` and `display` explicitly** in any test that compares models or asserts on timing.
    Omitting `thinking` runs adaptive thinking on Fable 5 / Opus 5 / Sonnet 5 but **no thinking at all**
    on Opus 4.8 / 4.7 / 4.6 / Sonnet 4.6, so a test that omits it is not testing what it looks like.

> [!NOTE]
> **`Overseer.Tests/LiveApiModelPolicy.cs` is Gemini-only** - its `DefaultModel` is
> `gemini-3.5-flash-lite` and it would reject any Claude id. Making it provider-aware is prerequisite
> work before a live Anthropic test can honour the recommendation above.

## 2. Graceful Error Handling (429 & 503)

External APIs are subject to rate limiting (`429 Too Many Requests`) and service unavailability (`503 Service Unavailable`). 

*   **Do not fail the test suite** if an external API returns a 429 or 503 error. These are expected network/quota conditions, not bugs in the Overseer codebase.
*   **Catch and Warn**: Wrap external API calls in a `try/catch` block. If a 429 or 503 exception is detected, log a warning to the `ITestOutputHelper` and let the test pass (e.g., `Assert.True(true); return;`).

## 3. Integration Testing Infrastructure

When testing ASP.NET Core controllers and endpoints:

*   Use `Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>`.
*   **Disable Antiforgery**: Disable `AutoValidateAntiforgeryTokenAttribute` in the test factory to allow testing POST/PUT/DELETE methods without juggling CSRF tokens.
*   **Remove Hosted Services**: Remove background services like `SourceCodeService` that perform heavy local file I/O unless explicitly testing them.
*   **Mock Authentication**: Swap the real cookie authentication with a `TestAuthHandler` that can automatically log in a user based on an HTTP header (e.g., `X-Test-User`).
*   **Swap Database**: Replace the SQL Server DbContext with `UseInMemoryDatabase`.
*   **Logging**: the factory clears the host's logging providers and routes logs to the current test's output (`Overseer.Tests/Helpers/TestContextLoggerProvider.cs`), with `PreserveExecutionContext` on the TestServer so a request's log reaches the test that sent it. Passing runs stay quiet; a failing test carries its server log, and `--output detailed` shows it for passing ones. Expect `ExecuteUpdate ... not supported` warnings there: the InMemory provider cannot run `ExecuteUpdateAsync`, and its callers catch and log by design. Their logic is tested on SQLite.
*   **Blank corpus paths**: the factory sets `WikiPath`, `NetHackWikiPath`, `KbPath`, `SourceCodePath` and `NetHackSourceCodePath` to empty, because Overseer's `ApplicationStarted` hook would otherwise index the developer's real corpora once per factory.

### 3a. Website integration tests (`MobileGnollHackLogger.Tests`)

Every test of the website project `MobileGnollHackLogger` — the game Web APIs, its Razor pages, its own logic — lives in `MobileGnollHackLogger.Tests`. `Overseer.Tests` cannot start the website: it references `Overseer`, whose `Program` would clash. A test of `GnollHackServer.Data` belongs here when **every production consumer of its subject is the website**; a subject Overseer also uses stays in `Overseer.Tests`.

```bash
dotnet test MobileGnollHackLogger.Tests --filter-not-trait "Category=UsesExternalApi"
```

*   **`WebsiteWebApplicationFactory`** (`MobileGnollHackLogger.Tests/Helpers/`) starts the real website in-process, one host and one database per test class (`IClassFixture`), with a temporary directory for dumplogs, bones and the wiki that is deleted on dispose.
*   **Environment `Testing`, not `Development`.** `WebApplication.CreateBuilder` loads the website's user secrets only in Development, and those are the developer's real settings. Under `Testing` the configuration is `appsettings.json` plus the factory's settings table, the same on every machine. `UseExceptionHandler("/Error")` runs; `/dev/sentry-test` is not mapped.
*   **Settings through `builder.UseSetting`.** `Program.cs` reads the connection strings, the game API throttle options and `BonesVersionCompatibilityInfo` before `builder.Build()`, too early for `ConfigureAppConfiguration`. `WebApplicationFactory` hands every `UseSetting` key to the entry point as a command-line argument, which `CreateBuilder(args)` reads first and which outranks every JSON file. A key `Program.cs` starts reading later is added to the factory's `Settings` table, which derived factories override key by key.
*   **SQLite by default, InMemory for `ulong` comparisons.** SQLite runs `ExecuteUpdateAsync`, enforces keys and unique indexes and translates the LINQ, so an untranslatable query fails here. Its EF Core provider does not translate `<`, `<=`, `>`, `>=` on `ulong` columns, which the bones pool queries and the Bones Sharing page use; those classes use `InMemoryWebsiteWebApplicationFactory`, which runs no `ExecuteUpdateAsync` (`LastSignInUtc` stays null there).
*   **Unique users and addresses.** Every test creates its own users (`WebsiteTestData.UniqueUserName`), so throttle state, bones pools and cached Terms status are never shared. A request whose security events or rate limit a test asserts carries its own `X-Test-Remote-Ip` (a documentation address such as `192.0.2.x`): `SecurityEventWriter`'s per-IP cap is process-wide, and without the header every request shares the `"unknown"` partition.
*   **Signed-in page tests use `BrowserSession`** (`MobileGnollHackLogger.Tests/Helpers/`): a real Identity cookie, real antiforgery tokens read from the rendered forms, and one remote address per session. Header authentication (`AccountTermsFilterTests.TestAuthFactory`) is only for tests that do not concern authentication. The page tests write no Terms file into `WikiPath`, so nothing has to be accepted.
*   **`Security/EndpointInventoryTests` pins the page allowlist and the rate-limited game API POSTs.** A new page or POST action is added to its list deliberately, never to make the test pass. Page attributes are read through `PageLoader`, because the startup endpoints hold only the route.
*   **The production `AllowedHosts` is in force.** The factory does not override it, so the tests run under the value in `appsettings.json`. A client addresses `localhost` or one of the listed account hosts; any other `Host` answers 400.
*   **Suspected defects.** A test written to its specification that fails against production code is not "fixed" by changing the code in the same step: it is marked `Skip = "Suspected defect: <one line>"` and reported for a decision.

## 4. Angular Frontend Testing (Overseer ClientApp)

When developing or modifying frontend code in `Overseer/ClientApp/`, unit tests must be executed to ensure client-side functionality and regression prevention.

### When to Run Angular Tests
- Whenever creating, modifying, or refactoring Angular components, services, pipes, or utility functions in `Overseer/ClientApp/`.
- After writing new unit tests (`*.spec.ts`) or updating existing test suites.
- As part of the verification step before completing any frontend task in the Overseer project.

### How to Run Angular Tests

Run commands from the `Overseer/ClientApp/` directory:

*   **Run Entire Test Suite Once (Headless - Preferred)**:
    ```bash
    npm run test:headless
    ```
    This is the command for this repository's implementation plans and verification runs, and it is also stated in **`AGENTS.md`**, which is loaded into every context window.
    *(Alternatively: `npx ng test --no-watch` or `npm test -- --no-watch`)*

    The specs run with Vitest in browser mode (headless Chromium through Playwright) via Angular's `@angular/build:unit-test` builder; `vitest-base.config.mts` configures the browser (headless, 800×600 viewport, Playwright's full Chromium build in its new headless mode through `launchOptions: { channel: 'chromium' }`), so no flag is needed for that. `angular.json` deliberately names no browser: the builder's `browsers` option would replace that provider and silently drop its launch options, and `CHROME_BIN` has no effect without it. Keep the `channel`: under the default headless shell, parallel runs intermittently delayed `canvas.toBlob` callbacks by about 7 s and failed image-encoding specs on the 15 s timeout. Once per machine, `npx playwright install chromium` downloads the browser.

*   **Run Specific Test File, Directory or Glob (Headless)**:
    ```bash
    npx ng test --include=src/app/chat/chat.component.spec.ts --no-watch
    ```

*   **Find Slow Specs**:
    ```bash
    npm run test:profile
    ```
    Lists every test with its duration and marks those above the 200 ms `slowTestThreshold` in `vitest-base.config.mts`.

*   **Production Build Type/Template Check**:
    ```bash
    npm run build
    ```

> [!WARNING]
> **Single-Run Execution Required**: Always run tests with `--no-watch` (or `npm run test:headless`). In an interactive terminal, omitting it starts Vitest's watch mode, and the command never returns.

**The fast inner loop is for humans.** A developer iterating on one area runs `npx ng test --include=src/app/admin/benchmark` in a terminal: watch mode re-runs the affected tests on every save (optionally narrowed with `--filter="<regex on test names>"`), and Ctrl+C stops it. An agent never starts watch mode.

**Timings vary 2–3× on the development laptop** with its power and scheduling state, for the same code and the same test order. Compare timings only back to back, with nothing else running.

**Do not disable chart animation to speed specs up.** It was measured slower: with animation on, Chart.js draws in a later animation frame that usually never runs before the spec ends; with it off, every chart is drawn synchronously inside the spec.

### Vitest Specifics
*   **Spies are restored after every test** by the global `afterEach(() => vi.restoreAllMocks())` in `src/test-setup.ts`, as Jasmine did for `spyOn`. A spy created in `beforeAll` does not survive the first test.
*   **`clearMocks` is on by default** (Vitest 5), so a `vi.fn()`'s calls never carry from one test into the next. Do not count calls across tests on a mock created at module or `describe` level, and do not turn `clearMocks` off to make such a test pass.
*   **`toContain` compares with `===`.** For an object or array element, use `toContainEqual` (Jasmine's `toContain` compared deeply).
*   **Constructor spies** (`AudioContext` and the like) need `mockImplementation(function () { return fake; })` — a `function`, not an arrow; Vitest refuses `mockReturnValue` for a `new` call.
*   **`fakeAsync` and `tick` work** through zone.js's Vitest patch (`zone.js/plugins/vitest-patch`, loaded by `src/test-setup.ts`). A new spec may prefer `vi.useFakeTimers()`.
*   **`errorOnUnknownElements` and `errorOnUnknownProperties` are on**, so a spec must import or stub every child component it renders.
*   **Components are OnPush by default** (Angular 22): a property change followed by `fixture.detectChanges()` does not re-render a view that was not marked for check. Drive state through the DOM event that changes it, or call `markForCheck()` on the component's `ChangeDetectorRef`.
*   **`overrideComponent` recompiles the component in the JIT compiler before every test**, because TestBed restores the original definition after each one. Scope an override to the `describe` (or spec file) that needs it, and never override a large component such as `AdminBenchmarkComponent` to stub its children. A shared override in `model-comparison.component.spec.ts` cost about 40 of its 54 seconds.
*   **Keep a spec file's summed time under about 15 s.** Files run in parallel, but one file's tests run one after another on one page, so the largest file sets the floor of the whole run. Split a large component's specs by area into `<name>.<area>.spec.ts` files that share a `<name>.testing.ts` setup module (`benchmark.component.testing.ts`, `model-comparison.component.testing.ts`), keep the outer `describe` name so every full test name stays the same, and prove a split by comparing the sorted full names from `npx ng test --no-watch --reporters=json --output-file=<file>` before and after: they must be identical. Split only a file that ends the run: once the largest file ends well before the run does (on 2026-10-03, `benchmark.component.run-report.spec.ts` ended 6–11 s before every run's end), splitting it further does not shorten the run, so check the per-file `startTime` and `endTime` in that JSON report first.
*   **Wait on a component's timers with fake timers**, never with a real `setTimeout` or with `fixture.whenStable()`, which waits out every timer started inside the zone in real time. Where the component also polls with `setInterval`, fake only the timeouts: `vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })`, and restore the real clock in `afterEach` or a `finally`.

### Angular Test Configuration Best Practices
*   **Router Dependencies**: Standalone components using `RouterModule`, `<a routerLink>`, or `ActivatedRoute` must include `provideRouter([])` in `TestBed.configureTestingModule({ providers: [provideRouter([])] })`.
*   **HTTP Dependencies**: Services or components utilizing `HttpClient` must include `provideHttpClient()` and `provideHttpClientTesting()` from `@angular/common/http/testing`.
*   **Static and Pure Logic**: For static methods (like `ChatComponent.stripThoughts`) or pure helper functions, test them directly without `TestBed` boilerplate to keep tests fast and isolated.
*   **The `test` target has its own `angular.json` project, `ClientAppSpecs`**, because the CLI keys the persistent build cache and its `.tsbuildinfo` on the project name: with one project, `ng test` and `ng build` / `ng serve` overwrote each other's `.tsbuildinfo` and re-checked the whole program on every switch (5–27 s). Keep its `sourceRoot`, `prefix` and `schematics` equal to `ClientApp`'s, since `ng generate` from inside `src/` resolves to it, and do not substitute `"incremental": false` in `tsconfig.spec.json`, which makes every test build pay the full re-check. **Merging the test target back into `ClientApp` is the regression to watch for.**

## 5. Background Indexed Services Synchronization

When testing services or tools that index files in the background (`WikiService`, `NetHackWikiService`, `KnowledgeBaseService`):

*   **Asynchronous Initialization**: Tests must be `async Task` methods.
*   **Await `InitializationTask`**: Always call `await service.InitializationTask;` before querying the service or executing tools to ensure background Lucene/file indexing has finished.
*   **Testing Cold Guards**: To test that a tool returns `Success = false` with a directive error message (`ToolGuardMessages`), execute the tool immediately **without** awaiting `service.InitializationTask`.
*   **Shared Empty Knowledge Base**: A test that needs a `KnowledgeBaseService` only to construct a runner, tool or service uses `TestKnowledgeBase.Empty` (`Overseer.Tests/Helpers`) rather than constructing one, because each instance starts a 10-minute reload timer. A test of the knowledge base itself constructs its own with a real `KbPath` and disposes it, as `StatsToolArgumentTrimTests` does.
*   Refer to the `background_indexing_architecture` skill for full architectural details.

## 6. Accessing Internal Members in Unit Tests (`InternalsVisibleTo`)

When unit testing internal components, helper methods, or prompt builders in the `Overseer` project (such as `ChatService.BuildSystemPrompt`):

*   **Modern MSBuild Item Syntax**: Declare test assembly visibility directly in `Overseer.csproj` using `<InternalsVisibleTo>` inside an `<ItemGroup>`, rather than legacy `AssemblyInfo.cs` attributes:
    ```xml
    <ItemGroup>
      <InternalsVisibleTo Include="Overseer.Tests" />
    </ItemGroup>
    ```
*   **Encapsulation Principle**: Keep methods and helpers `internal` (rather than making them unnecessarily `public`) when they only need to be exposed to `Overseer.Tests` for unit testing while remaining hidden from external consumers.
*   **Isolated Unit Testing**: Prefer marking core prompt formatting, sanitizers, or parser methods as `internal` or `public static` so they can be tested directly and deterministically in isolation without requiring full end-to-end HTTP, SignalR, or AI provider streams.

## 7. The Test Host Runs with W^X Off

*   **The symptom**: `dotnet test Overseer.Tests` stops with `Fatal error. Failed to create RW mapping for RX memory`, exit code `0x80131506`, and a summary of `failed: 0`; the Application event log holds an event 1023 for `Overseer.Tests.exe`. A run that shows this did not finish, whatever its pass count says.
*   **The cause**: with W^X on (the .NET default since 7), the runtime maps a short-lived read-write view of the executable code memory for every JIT write. On a machine where Bitdefender's user-mode hook sits on `ntdll!NtMapViewOfSection`, that mapping fails now and then, and the runtime has no recovery path. Since 2026-10-28 `Overseer.Tests.csproj` therefore sets `System.Runtime.EnableWriteXorExecute` to `false` with a `RuntimeHostConfigurationOption`, which reaches the generated `Overseer.Tests.runtimeconfig.json`. Production (`Overseer`, `MobileGnollHackLogger`) keeps W^X on.
*   **Do not remove the line.** `TestHostConfigurationTests` fails when it is gone or does not reach the host: `TestHost_RunsWithWriteXorExecuteOff` checks the property, which the host hands to `AppContext` as the string `"false"`, and `TestHost_JitCodeLivesInPrivateMemory` checks with `VirtualQuery` (Windows only; it skips elsewhere) that JIT code lives in `MEM_PRIVATE` memory, not in the `MEM_MAPPED` section W^X uses.
*   **The environment variable wins.** The runtime reads `DOTNET_EnableWriteXorExecute` before the `runtimeconfig.json` property, so `DOTNET_EnableWriteXorExecute=1` in the shell turns W^X back on despite the project setting, and `TestHost_JitCodeLivesInPrivateMemory` then fails by design. `=0` is redundant but harmless.
*   **If the message appears despite the setting**, check that the generated `Overseer.Tests/bin/Debug/net11.0/Overseer.Tests.runtimeconfig.json` has `"System.Runtime.EnableWriteXorExecute": false` under `configProperties`; that the shell has no `DOTNET_EnableWriteXorExecute` (`Get-ChildItem Env:DOTNET_*`); and that the host that crashed is `Overseer.Tests.exe` (Microsoft.Testing.Platform runs the project's own executable; VSTest's `testhost` is started with the project's `runtimeconfig.json`, so the setting reaches it too). If all three hold, the mapping is not the trigger: capture a dump with `DOTNET_DbgEnableMiniDump=1` and `DOTNET_DbgMiniDumpType=2` and investigate afresh.
*   The full investigation is in the plans repository under `hyvanmielenpelit/MobileGnollHackLogger/2026-10-28/dotnet_test_rx_mapping_crash/`.



