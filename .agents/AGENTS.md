# MobileGnollHackLogger Project Rules

These rules apply to all AI-assisted development on the MobileGnollHackLogger codebase.

## Project Overview

MobileGnollHackLogger is an ASP.NET Core web application that logs, processes, and displays game logs, leaderboards, and user accounts for GnollHack.

## Terminology: GnollBench

**"GnollBench"** is the name for the AI benchmarking functionality of the Overseer project:
the **GnollBench** tab of the Overseer admin page (tab id `benchmark`, formerly labeled
"AI Benchmark") and all its sub-tabs (Run Benchmark, Run History, Multi-Run Analysis,
Batteries, Manage Suites, Scoring Profiles, Model Comparison, Chat Consistency), the
services under `Overseer/Services/Benchmarking/` and `Overseer/Services/ChatConsistency/`, and
their reports. When the user says "GnollBench", a "GnollBench run", "GnollBench report" or
"GnollBench analysis", read it as the AI benchmark, a benchmark run, a benchmark report or a
benchmark analysis, and apply every rule this file and the `server_benchmark_*` skills attach
to those. Code identifiers, API routes, `localStorage` keys and the grader prompts keep the
word "benchmark"; only the visible name is GnollBench. GnollBench runs on the development
computer in sessions started from Visual Studio; it is not an always-on monitoring service and
must not be designed as one. Its purpose is the Overseer chat: every GnollBench feature
measures the production chat pipeline, and conclusions about the chat's quality over time rest
on rubric-graded GnollBench runs.

## Language and Spelling

**The Overseer project uses US English spelling and vocabulary**: UI text, tooltips,
`aria-label`s, server messages that reach the UI, exported and downloaded text, code
identifiers, comments, documentation and AI skills, in everything written or edited from now
on. *color, canceled, analyze, behavior, center, gray, judgment, acknowledgment, labeled*;
*select* or *check / uncheck* rather than *tick / untick*.

Existing British names change only where that is safe:

- **Wire values and persisted keys** (a DTO property, an enum sent as a string, a
  `localStorage` key or field) change only in a plan that migrates both ends. Until then the
  UI maps them for display, as `jobStatusLabel()` does for `Cancelled`.
- **Text a benchmark grades or hashes** (the assessor, coverage and rubric-gap prompts, and the
  default suites under `Overseer/Data/DefaultSuites/`) changes only in a deliberate round,
  because it moves comparability between runs.
- **Patterns that match model output** keep both spellings (for example
  `mischaracteris|mischaracteriz`).

## SCSS and CSS Conventions

### Rules for Style Sheets
- **Do NOT modify CSS files directly** if there is a corresponding SCSS file (e.g., `wwwroot/css/site2.scss` generates `wwwroot/css/site2.css` and `wwwroot/css/site2.min.css`).
- **Modify only the SCSS file** (`.scss`) for styling updates.
- **Compile SCSS files** using `npx sass` to regenerate the corresponding CSS and minified CSS files.

### Compilation Commands
To compile SCSS files:
- Standard CSS:
  ```bash
  npx sass wwwroot/css/site2.scss wwwroot/css/site2.css
  ```
- Minified CSS:
  ```bash
  npx sass wwwroot/css/site2.scss wwwroot/css/site2.min.css --style compressed
  ```

## Image Conventions

### Rules for Image Files
- **Browser UI: WebP.** Images shown in the web user interface are WebP at quality 85. Convert JPG and PNG images to WebP to optimize web asset performance.
- **Downloadable documents: PNG.** Images embedded in files a user downloads and opens in another application — Word (`.docx`) and similar office formats (`.xlsx`, `.pptx`, `.odt`) — are PNG, or JPEG for a photograph, because WebP pictures do not open in Word 2019, Word 2021 or LibreOffice. Such images are server-side resources that never reach the browser, so WebP's loading-performance purpose does not apply. A renderer that decodes WebP itself before embedding (QuestPDF for the benchmark PDFs) may keep using the WebP originals.
- **Conversion quality**: When converting images to WebP, always use a compression quality of **85** (e.g., `quality=85` in Pillow or `-q 85` in cwebp).

## Cookie Consent

These rules apply to the `MobileGnollHackLogger` website (account.gnollhack.com).

- **Google Tag Manager loads only after an explicit Accept.** `wwwroot/js/site.js` injects it from the consent notice's `data-gtm-id`. Never add a tag snippet or a `<noscript>` frame to `_Layout.cshtml`.
- **Accept and Decline stay equally prominent**, and the footer's Cookie Settings button keeps reopening the notice.
- **Never load a font or script from a third-party host before a consent choice.**
- **No page that loads the layout is rendered under a URL that carries an account ID, a code or an email address.** A page whose emailed link carries one stores what it needs in TempData and redirects to its own path, and is marked `[AllowWithoutAccountTerms]`, because the Terms filter would otherwise put its query into the AcceptTerms URL. `site.js` also skips Tag Manager on any URL whose query has `userId`, `code`, `email` or `token`.
- **If the notice's tag list or the site's cookies change, update the "GnollHack Account Cookie Policy" wiki page too.**

## Fonts

These rules cover the website; Overseer's fonts are in the `overseer_frontend` skill § Typography.

- **Fonts are self-hosted** in `MobileGnollHackLogger/wwwroot/fonts/` and declared at the top of `site2.scss`: Cinzel (one variable file, 400 to 900) and Lato 2.0 (Light 300, Regular 400, Medium 500 and Heavy 800, each upright and italic).
- **Bold Lato text is Heavy**: write `$font-weight-bold` (800), never `bold` or 700, in a rule for Lato text. There is deliberately no 600, 700 or 900 face, so Bootstrap's and the browser's own bold also render in Heavy.
- **Every Lato weight the site requests needs a face.** Before using a new weight, add its upright and italic files, subset as the others were (`GnollHackWiki`'s `wiki_theme` skill, § 1), and their `@font-face` rules.
- **The files hold the Latin subset only**; other characters render in the fallback font.

## Temporary and Guidance Files

- **NEVER** store temporary files, scratch scripts, or guidance files in the repository root, in a scratch directory under the repository root, or anywhere else within the repository.
- Use your harness's own scratch directory; the global rules name the exact path for each. The sole in-tree exception is `.plans/`, and only as the fallback when the shared `plans` repository cannot be reached.

## Entity Framework Core Migrations

When making changes to database models that require EF Core migrations, you MUST observe the following rules:
- **Correct Project**: Migrations MUST be targeted to the `GnollHackServer.Data` project. Use the `-p GnollHackServer.Data -s MobileGnollHackLogger` flags.
- **Add Migration**: `dotnet ef migrations add <MigrationName> -p GnollHackServer.Data -s MobileGnollHackLogger -o Migrations`
- **Update Database**: After generating a migration, you MUST run a separate command to apply it to the database: `dotnet ef database update -p GnollHackServer.Data -s MobileGnollHackLogger`
- **Production**: The developer applies migrations to production with an EF Core migration bundle (`.exe`), which they build and run separately. Never create a migration bundle or an SQL migration script, and never point `dotnet ef database update` at production. See `server_implementation_planning` § *EF Core Migrations*.

## Testing and Verification Commands

These are the **only** correct ways to run this repository's tests. Use them verbatim in every implementation plan's Verification Plan and in every verification run.

- **.NET tests** (from the repository root):
  ```bash
  dotnet test Overseer.Tests --filter-not-trait "Category=UsesExternalApi"
  ```
  The `--filter-not-trait` is **not optional**. The live-API tests are also marked `[Fact(Explicit = true)]`, so a run without the filter reports them as *Not run (due to explicit test filtering)* instead of calling OpenAI, Anthropic and Google; the filter stays the documented default as a second guard, because a new live test that omits `Explicit = true` would otherwise spend quota and money unnoticed. For the whole solution, substitute `MobileGnollHackLogger.slnx` for `Overseer.Tests`. Note the project directory is `Overseer.Tests`, plural.

  **Website tests** (from the repository root) — every test of the `MobileGnollHackLogger` website lives in `MobileGnollHackLogger.Tests`, which has no live-API tests; the filter stays as the same guard:
  ```bash
  dotnet test MobileGnollHackLogger.Tests --filter-not-trait "Category=UsesExternalApi"
  ```

  To run **only** the live-API tests, which needs the secrets and your explicit permission:
  ```bash
  dotnet test Overseer.Tests --filter-trait "Category=UsesExternalApi" --explicit on
  ```
  The trait filter selects them; `--explicit on` lets explicit tests execute. Without it the command runs nothing and reports the four as not run.

  **This command depends on the repository-root `global.json`.** `Overseer.Tests` is a Microsoft.Testing.Platform application, and from the .NET 10 SDK onward `dotnet test` refuses to run one through the old VSTest path — *"Testing with VSTest target is no longer supported…"*. The `"test": { "runner": "Microsoft.Testing.Platform" }` entry in `global.json` selects the new runner, and without it the command above fails outright. **Do not delete or "modernise" that file** — see the `testing-guidelines` skill for why `dotnet.config` is not the mechanism here.

  > ⚠️ **The filter fails open, so verify it rather than trusting it.** A typo in the trait name or its value — `Categoy=UsesExternalApi`, `Category=UsesExternalApis` — matches nothing, therefore excludes nothing, and runs the live-API tests without a word of complaint. So does writing `!=` inside `--filter-not-trait`, which is the old VSTest habit. If you change the argument, confirm it with a **discovery** count first, which runs no test and spends nothing:
  > ```bash
  > dotnet test Overseer.Tests --list-tests text --filter-trait "Category=UsesExternalApi"
  > ```
  > That must report exactly the live-API tests (4 as of 2026-10-14). Discovery lists explicit tests too, so the count is unaffected by `Explicit = true`. `--list-tests` takes a format argument (`text` or `json`); without one it reads the next option as its format and fails.

  > **If you meet `--filter "Category!=UsesExternalApi"` in an older plan or commit, it is the same thing.** That is VSTest filter syntax, which Microsoft.Testing.Platform accepts as a compatibility shim; this repository moved to the native `--filter-not-trait` on 2026-09-09 so the documented command does not rest on a compatibility layer in a toolchain that has already dropped one. Both still work today.

- **Angular tests** (from `Overseer/ClientApp/`):
  ```bash
  npm run test:headless
  ```
  Never plain `npm test` or `ng test`: in an interactive terminal they start Vitest's watch mode and the command never returns.

Rationale, the `[Trait("Category", "UsesExternalApi")]` convention, live-model policy, and the Angular test configuration rules are in the `testing-guidelines` skill.

## File Organization

| Area | Location |
|------|----------|
| Repository Documentation | `docs/` |
| Overseer Developer Documentation | `docs/overseer/` |
| Razor Pages | `MobileGnollHackLogger/Pages/` |
| Stylesheets (SCSS) | `MobileGnollHackLogger/wwwroot/css/site2.scss` |
| Generated Stylesheets (CSS) | `MobileGnollHackLogger/wwwroot/css/site2.css` & `site2.min.css` |
| Images | `MobileGnollHackLogger/wwwroot/img/` |
| Program Entry & Startup | `MobileGnollHackLogger/Program.cs` |
| Visual Studio Solution | `MobileGnollHackLogger.slnx` |

### Documentation & Solution File (MobileGnollHackLogger.slnx)
- Whenever you add, move, or rename files under `docs/` (e.g. `docs/` or `docs/overseer/`), you **MUST** also add them to the Visual Studio solution file (`MobileGnollHackLogger.slnx`) under the corresponding `<Folder Name="/docs/...">` solution items folder.
- **Rationale**: Visual Studio Solution Explorer only displays repository documentation if the files are registered in the `.slnx` solution file. Adding them ensures human developers can access, browse, and edit all documentation directly inside Visual Studio.

## NetHack Wiki Re-Indexing Policy

- **No Automatic Re-Indexing**: `NetHackWikiService` indexes files once during application startup, and again only when an administrator clicks **Re-index** on Admin → Services → NetHack Wiki. It does NOT run periodic background re-indexing timers or file watchers.
- **Rationale**: NetHackWiki consists of thousands of static files (in `C:\hmp\nethackwiki`) that are updated very seldomly via manual file uploads. Running periodic scans on thousands of files introduces unnecessary CPU and disk I/O load.
- **Restart or Re-index**: If NetHackWiki markdown files are updated or uploaded, the Overseer site/service must be restarted, or a Re-index run on Admin → Services → NetHack Wiki, for the new content to be indexed.

## Environment & Shell Conventions

- **Operating System:** Development and tool execution take place on Windows. For PowerShell commands, syntax rules, quoting, and file I/O best practices, follow the global `agent-powershell-guidelines` skill.
- **Snapshot Suite Wizard files:** Files written for the Snapshot Suite Wizard (`agent-new-suite-<slug>.yaml`, `agent-new-questions-<slug>.yaml`) and the rubric-repair handoff (`agent-rubric-repair-<slug>.yaml`) live outside the repository. One that an implementation plan creates goes in that plan's task directory in the plans repository, beside the plan, with a `_v<N>` suffix; one made without a plan goes beside its input file. They are written UTF-8 without a BOM with **LF** line endings, matching Overseer's own downloads; the repository's CRLF convention does not apply to them. The rules and their reasons are in the `server_snapshot_suite_authoring` and `server_rubric_handoff` skills.
- **Feedback resolution files:** The YAML resolution file an agent writes after working on an Overseer feedback export (`overseer-feedback-<source>-<timestamp>.yaml`, or `.md`) is `agent-feedback-resolutions-<slug>_v<N>.yaml`. It also lives outside the repository: in the work's task directory in the plans repository, beside its implementation plan or its wiki or knowledge-base handoff, when it has one; beside the export file when it has neither. It is written UTF-8 without a BOM with **LF** line endings, like the files above. The format, the rules and the developer's import steps are in the `server_feedback_resolution` skill.

## Implementation Plans

**Non-trivial tasks require a written implementation plan, approved by the user before any file is modified.** Read the repository overlay skill `server_implementation_planning` (`.agents/skills/server_implementation_planning/SKILL.md`) for project-specific build boundaries, and the global `agent-implementation-planning` skill for the universal lifecycle.

A plan is **required** when a task meets any of these:
- It touches **more than one file**, or more than one project (`MobileGnollHackLogger`, `Overseer`, `GnollHackServer.Data`, `Overseer.Tests`, `MobileGnollHackLogger.Tests`)
- It requires an **EF Core migration**
- It requires **SCSS-to-CSS recompilation** or an **Angular client rebuild**
- It is a refactor, a new feature, or anything the user describes as large or non-trivial

A plan is **not** required for single-file fixes, typo and comment corrections, answering questions, or read-only investigation. When in doubt, write one — a rejected plan is cheap, a wrong cross-project change is not.

### Plan and Document Delivery

- Deliver plans, reviews, analyses, reports, and other structured documents as **Markdown files** saved in the shared `plans` repository: `<plans-root>/hyvanmielenpelit/MobileGnollHackLogger/YYYY-MM-DD/task_name/<document_name>_v<N>.md` (where N=1 for the first version). Resolve `<plans-root>` as `AGENT_PLANS_ROOT`, else `C:\hmp\plans`, else a `plans` directory beside this repository; never create it yourself.
- **Fallback**: if no root resolves, write to the **main** repository's `.plans/YYYY-MM-DD/task_name/` — this repository's when MobileGnollHackLogger is the main repository, which it usually is here — and **say so in chat**, naming the reason and the scope. Never fall back silently. This is available only because `.plans/` is gitignored — confirm with `git check-ignore -q .plans` against that repository. Where it is not ignored, or the main repository is another one this session cannot write to, the plan stays in the chat and no file is written.
- **Document versioning**: the first version always gets a `_v1` suffix. Never overwrite an existing version — to revise, create a new file with the next version number (`_v2`, `_v3`, etc.). `task.md` and `walkthrough.md` are singular (no version suffix). Follow-up rounds use lettered variants (`task_A.md`, `walkthrough_A.md`, etc.).
- **Version harmonization**: when a task directory holds several versioned documents describing one coherent piece of work, revising any of them bumps **all** of them to the same `_v<N>` — including unchanged ones, which are copied verbatim to the new number. Mixed versions inside a set are a defect.
- **Commit policy**: the `plans` repository is the **only** repository an agent may commit or push to, and there it commits once per round without being asked. Committing or pushing **in this repository is forbidden** unless the user explicitly asks — including in the `.plans/` fallback.
- **Wait for explicit user approval before editing any file.** Do not begin implementation alongside the plan. Always print the plan's file path.
- **Harness rules take precedence**: the plans repository is the source of truth across all AI agents. If a harness keeps a private plan file or artifact, copy the finished plan there immediately before requesting user approval.
- **Research Isolation**: Do NOT browse or read the plans repository or `.plans/` during Phase 1 (Research), and never read another repository's scope, to prevent stale or superseded designs from corrupting analysis.

## AI Benchmark Findings

### What AI benchmarking is for

In this order of importance:

1. **Improving the main AI chat of the Overseer** — that the system and its tools work correctly, that the models perform at maximum efficiency, and that there are no bugs or other problems. **This is the most important.**
2. **Improving the AI benchmarking system itself**, so that it works rigorously and correctly and its results help both to improve the main chat and to benchmark AI models rigorously and scientifically.
3. **The benchmark results themselves** — how well different models perform as the Overseer assistant.

AI benchmarking therefore has two uses: **(1)** debugging and fixing the main AI chat and improving its quality in all aspects, and **(2)** benchmarking AI models so that we know which models to use in the chat. **Both aim at the best possible AI assistant experience for regular users of the Overseer.** Every analysis, plan and proposed run follows this order; the `server-benchmark-to-chat-transfer` skill § *What the Benchmark Is For* says what it decides in practice.

Any analysis of an AI benchmark run — its report, diagnostics, or assessments — and any implementation plan derived from one **MUST** read **all five** of these skills, in this order, **before the first finding is written**:

1. `server-benchmark-to-chat-transfer`
2. `server-benchmark-tool-diagnostics`
3. `server-tool-data-sources`
4. `server-tool-parameter-reference`
5. `server-wiki-handoff`

This is **unconditional**. There is no finding-shaped condition to evaluate first, and none of the five is reached through any of the others. The earlier form of this rule made the last three conditional on *"any finding [that] turns on what a tool returned"* — a test an agent can only apply **after** the research those skills were meant to inform — and nested two of them inside the third, so a requirement lived inside a skill nobody had loaded. The run-28 analysis on 2026-09-09 read only the first and shipped with its tool layer un-audited, spending roughly 138,000 subagent tokens rediscovering a contract `server-tool-parameter-reference` already documented verbatim, and still filing the finding against the wrong contract.

The analysis **MUST** produce the **Chat Transfer** section `server-benchmark-to-chat-transfer` § 10 specifies, including the tool-diagnostics table and "Limits of this pass" statement that section requires. The benchmark grades the production chat system prompt, so a benchmark analysis that yields no conclusion about the chat assistant is incomplete, not merely brief. Both skills are living documents: every analysis appends its run to the model behaviour notes.

The analysis **MUST** also end in a **Developer Runbook** — `developer_runbook_v<N>.md`, in the format the `server-benchmark-runbook` skill defines: every action the round leaves to a human as **one numbered step list in the order of doing**, each step easy enough to follow without opening any other document, with the runs to make next as steps at their place in it. The runs validate the round's fixes and follow the priority order above: first improving the main Overseer chat, then the benchmarking system, then determining which models perform best as the Overseer AI on intelligence, speed and cost; one run can be enough. That skill is **not** one of the five: it is read once the findings are triaged, before the plan is written, and the agent never launches a run itself.

**The implementation plan of such a round runs uninterrupted and leaves the developer's manual jobs for the very end.** Exports from and imports into Overseer go at the start or the end; a mid-plan pause in which the developer must build and run Overseer is a special case the plan has to justify, and before asking, the agent proves the partly changed solution compiles and says plainly that it has not finished and will continue afterwards. `server_implementation_planning` § *The plan runs uninterrupted; the developer's jobs come last* has the rules.

**Every document of one benchmark analysis goes in one task directory**, under this repository's scope: `<plans-root>/hyvanmielenpelit/MobileGnollHackLogger/YYYY-MM-DD/<task_name>/`. That includes a plan whose work is in **another repository** — a GnollHack snapshot change, say — which is named with that repository's prefix (`gnollhack_implementation_plan_v<N>.md`, and later `gnollhack_task.md`, `gnollhack_walkthrough.md`) instead of being filed under that repository's own scope. It is a member of the round's document set and is versioned with it. The analysis, not the repository a finding lands in, is the unit a reader looks for; `server_implementation_planning` § *AI Benchmark Plans and Chat Transfer* has the details.

Why the last three earn their place: what a run stores about its tool calls **depends on its harness version** — before harness 17 it stored tool *counts* and discarded arguments and results; from harness 17 it stores every attempted call's arguments, result, error and timings — so "the tool returned nothing" is several different verdicts and only one of them is about the model. A corpus that was missing, stale, outside the indexed scope or excluded by a size limit is a **Corpus / Environment Defect** and never produces a chat prompt change.

**The cost is accepted deliberately.** Reading all five is roughly 4,150 lines (about 390 KB) of context up front. That is a considered trade against a session that spent far more than that on subagents rediscovering a subset of the same material and still got a finding wrong. Do not "optimise" this rule back into a conditional one. The fifth, `server-wiki-handoff`, was added on 2026-09-10 after the run-34 wiki handoff shipped with an unverified target page and a presumed generator; its body binds only when a finding lands on ladder rung 2, or on rung 1 through its knowledge-base substitutions, where its § 4a can pause a round until the handoff session has finished and its report says which changes passed validation against the GnollHack source and were applied.

A `UserPromptSubmit` hook in `.claude/settings.json` backs this rule up by injecting the five skill names on benchmark-shaped prompts. It is a reminder, not the rule — if you edit either half, check the other. Two properties of it are deliberate and should not be "fixed": it matches by grepping the hook's **raw stdin** (neither `jq` nor `pwsh` is installed on this machine, so every JSON-parsing variant of the pattern is unusable here), which means a session whose `cwd` or id happens to contain "benchmark" also matches — an accepted false positive costing one injected line; and it ends in `|| true`, so a non-match, a missing `grep` or any error exits 0 and never blocks the prompt.

## Publishing

- **Do NOT publish anything** (e.g., via `dotnet publish` or similar commands) unless explicitly requested by the user.

## Overseer Changelog (`release-notes.json`)

- **Never add, edit or remove an entry in `Overseer/Data/release-notes.json` unless the developer
  explicitly asks for a changelog entry.** A plan, a fix, a feature or a version bump is not such a
  request, and an entry is never added "while we are at it".
- **The entry is written in a session of its own, after every change of the release has landed**,
  with the `overseer_changelog` skill — never as part of a batch of changes. Written earlier, it
  describes a release that is not finished and has to be removed again, as happened in
  `53373897` / `523d518e`.
- A plan never lists `release-notes.json` in its Affected Files, and a walkthrough never suggests a
  changelog entry as a follow-up.

## Skill Naming

Skills in this repository use the **`server_`** prefix. Canonical bodies live in
`.agents/skills/<underscore_name>/SKILL.md`; the `.claude/skills/<kebab-name>/` stubs are
**generated** by `SharedAgentSkills\tools\sync_stubs.ps1` and must never be hand-edited.
Notable project skills include `server_implementation_planning`, `server_benchmark_to_chat_transfer`, `server_wiki_handoff`,
`server_rubric_handoff` (the YAML repair file a Suite Defect finding hands off for one-action import),
`server_feedback_resolution` (working on an Overseer feedback export from Admin → Feedback,
`overseer-feedback-<source>-<timestamp>.yaml` (or `.md`): triaging and
fixing the reported issues, and the YAML resolution file the developer imports back),
`server_benchmark_runbook` (the Developer Runbook every benchmark analysis ends in: one numbered
step list, the following runs included as steps),
`server_data_privacy_framework`, `server_snapshot_suite_authoring` (turning an exported GnollHack
AI snapshot into a one-file benchmark suite YAML, offline), `server_chat_consistency`
(GnollBench Chat Consistency: whether the Overseer chat stays as good, fast and cheap over time
with a given model), `server_nuget_packages` (NuGet references in the .NET projects, tracing a
NuGet audit warning to the transitive package behind it, and deliberate pins that override
one, with the record of the removed `System.Security.Cryptography.Pkcs` pin), `server_benchmark_conditions_and_variants`
(GnollBench information conditions, scarce corpora, gold evidence and experimental changes: built-in
change folders under `Overseer/BenchmarkChanges/` and text-only changes written in Overseer), and
the tool-layer trio
`server_tool_data_sources`, `server_tool_parameter_reference` and
`server_benchmark_tool_diagnostics`.

> [!IMPORTANT]
> **Never use the `client_` prefix here.** It is reserved for **GnollHack**, which is the
> real game client of this server -- the two prefixes name the tiers of one system. A
> `client_` skill in this repository would read as "the GnollHack client" to anyone who
> knows the convention, and skill names are what a triggering agent matches on.
>
> For browser-side concerns use **`frontend_`**, as in `frontend_packages_management`.

## Shared Skills

Global skills and baseline rules are supplied by the `hyvanmielenpelit/SharedAgentSkills`
repository and installed with its `setup.ps1`. **This is a prerequisite, not an option** --
clone it and run the script once per machine. See its `docs/ai-skill-management.md`.

- `agent-implementation-planning` -- planning lifecycle, plan format, plans repository conventions, versioning and harmonization, the commit protocol, the `.plans/` fallback
- `agent-subagent-guidelines` -- the mandatory **Subagent Use** plan section, model tiers
  and how to resolve them, file-level exclusivity, protecting uncommitted changes
- `agent-powershell-guidelines` -- Windows and PowerShell 5.1 rules

Each project overlay skill also carries a short self-contained fallback, so a machine
without the shared skills degrades to a thin baseline rather than to nothing.
