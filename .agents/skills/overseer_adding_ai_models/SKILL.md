---
name: overseer_adding_ai_models
description: How to add a single new AI model (Anthropic Claude, Google Gemini, or OpenAI GPT) to the Overseer project by adding an entry to the provider model catalog. Covers the ModelCatalogEntry field reference, per-provider thinking level and reasoning summary conventions, the prefix-matching contract in ModelMetadataService and its two traps, where to source each specification, and the mandatory rebuild. Triggered when requested to "add a new AI model", "add Claude/Gemini/GPT model to Overseer", "register a new model", "update the model catalog", or similar.
---

# Adding a New AI Model to Overseer

Adding a model to Overseer is a **data change, not a code change**. You add one JSON object to
one catalog file and rebuild. If you find yourself editing `ModelMetadataService.cs`, stop —
you have misread the problem. The one exception is a new dated-snapshot shape (Trap 1), which is
a matching rule, not a model.

## Scope

| Use this skill | Use something else |
|----------------|--------------------|
| Adding one or a few models by hand, any provider | Bulk-importing many Gemini models from a Google API dump — use **`adding_gemini_models`** |
| Correcting a model's display name, limits, or release date | Deciding *whether* a model may be supported at all — see **`supported_ai_models`** |

## The Catalogs

One file per provider, all under `Overseer/Services/ModelCatalogs/`:

| Provider | File |
|----------|------|
| Anthropic | `AnthropicModelCatalog.json` |
| Google | `GoogleModelCatalog.json` |
| OpenAI | `OpenAiModelCatalog.json` |

Each file is a **flat JSON array** of catalog entries, and each entry is deserialized into
`ModelCatalogEntry` (`Overseer/Services/ModelCatalogEntry.cs`) by `ModelMetadataService`.

> [!IMPORTANT]
> **These files are embedded resources**, pulled in by the wildcard
> `<EmbeddedResource Include="Services\ModelCatalogs\*.json" />` in `Overseer/Overseer.csproj`
> and read through `Assembly.GetManifestResourceStream`. Editing the JSON changes nothing at
> runtime until the **Overseer project is rebuilt** and the service restarted. A new file needs
> no `.csproj` change; the wildcard already covers it.

## Field Reference

| Field | Type | Required | Default | Notes |
|-------|------|----------|---------|-------|
| `prefixes` | string array | **yes** | — | The provider's exact model IDs. Almost always a single-element array. |
| `displayName` | string | **yes** | `""` | Shown in the model picker. Also used as `Description`. |
| `formerDisplayNames` | string array | no | `[]` | Names the entry had before. Only these let the name sync tell a former catalog name from an owner's own label. Stays for good. See *Renaming a Model*. |
| `releaseDate` | string `YYYY-MM-DD` | **yes** | `""` | Drives the `createdAt` sort key sent to the Angular client (`SettingsController`), so the picker sorts newest-first by this value. |
| `thinkingLevels` | string array | yes, if the model reasons | `[]` | Passed through verbatim as the provider's effort/thinking parameter. Provider-specific — see below. Listed **lowest to highest**; a level not yet in `Overseer/Services/ModelCatalogs/ThinkingLevelOrder.json` goes into that file at the rank the provider intends, or `ThinkingLevelOrderTests` fails. |
| `reasoningModes` | string array | no | `[]` | OpenAI only, and only for models with a "pro" mode. |
| `reasoningSummaries` | string array | no | `[]` | Anthropic and OpenAI. Provider-specific — see below. |
| `serviceTiers` | string array | no | `[]` (the provider's list) | The model's **complete** request service tier list, in display order. Write it only when it differs from the provider's default `SupportedServiceTiers`. Every value comes from the provider's requestable list (`OpenAiResponsesProvider.RequestableServiceTiers` for OpenAI), and a tier outside the default list needs a key in `pricing.serviceTierMultipliers`; a catalog test enforces both. |
| `contextWindowSize` | int | **yes** | `0` | Total context window in tokens. |
| `maxOutputTokens` | int | **yes** | `0` | Max output tokens. `MaxInputTokens` is **derived** as `contextWindowSize - maxOutputTokens`; never store it. |
| `supportsSubAgentCoordination` | bool | no | **`true`** | Set `false` only for small/cheap models that must not orchestrate sub-agents. |
| `supportsSubAgentExecution` | bool | no | **`true`** | Set `false` only for small/cheap models that must not run as a sub-agent. |
| `pricing` | object | no | *none* | Published list pricing per million tokens. Omit entirely when the provider publishes no price. See schema below. |

Because both sub-agent flags default to `true`, **omit them for capable models** and add them
only to opt a weak model out. That is what the existing catalogs do — only the Gemini Flash-Lite
and GPT Nano entries carry them.

### The `pricing` Object

Published list rates are declared per 1,000,000 tokens. **All catalog prices are in USD** — Overseer supports no other currency, so the catalog has no currency field. When a model has no published price, omit the `pricing` block entirely; Overseer treats absent pricing as "price not available", never as zero.

```json
"pricing": {
  "inputPerMillion": 5.00,
  "outputPerMillion": 22.50,
  "cachedInputPerMillion": 2.50,
  "cacheWritePerMillion": null,
  "asOf": "2026-09-05"
}
```

- `inputPerMillion` (decimal, required): Price per 1M uncached input tokens.
- `outputPerMillion` (decimal, required): Price per 1M output tokens.
- `cachedInputPerMillion` (decimal, optional): Price per 1M cached prompt tokens. If omitted, prompt cache reads are costed at `inputPerMillion`.
- `cacheWritePerMillion` (decimal, optional): Price per 1M tokens written to the prompt cache (e.g. Anthropic, OpenAI GPT-5.6 and later). For OpenAI it is the **30-minute** write rate (1.25× input); Overseer requests no 12-hour retention and does not price it. If omitted or null, written tokens are costed at `inputPerMillion`. Gemini 4: 1.25× input from 2027-01-12 (`scheduledChange`); written tokens are not yet reported, see *Pending: Gemini 4 cache-write token count* below.
- `asOf` (string, required if pricing is present): ISO date (`YYYY-MM-DD`) when published list pricing was verified. Ensures operators know how fresh the pricing metadata is.

A `scheduledChange` names only what changes on its date — base rates, cache rates alone, tier
multipliers, the long-context card, or any mix — and leaves the rest as the base card has it. See
`docs/overseer/adding-ai-models.md` § *Conditional Rate Cards*.

## Per-Provider Conventions

Copy these verbatim from a sibling entry rather than inventing values. They reflect what each
provider's API actually accepts.

| Provider | `thinkingLevels` | `reasoningSummaries` | `reasoningModes` |
|----------|------------------|----------------------|------------------|
| Anthropic | `["low", "medium", "high", "xhigh", "max"]` — but **drop `xhigh`** for Claude Opus 4.6 and Sonnet 4.6, which support `max` without it | `["summarized", "omitted"]` | *(omit)* |
| Google | Per model — see below; commonly `["low", "medium", "high"]` | *(omit)* | *(omit)* |
| OpenAI | Per model — see below; `["none", "low", "medium", "high", "xhigh", "max"]` on the GPT-5.6 models and most GPT-6 models | `["auto", "concise", "detailed"]` | `[]`, or `["standard", "pro"]` for pro-capable models |

OpenAI `serviceTiers` and tier multipliers are per model: check the pricing page's Flex, Fast and
Ultrafast tables for every new model rather than copying a sibling's, and omit `serviceTiers` when
the model has exactly the default tiers.

Every `thinkingLevels` array lists the model's levels **lowest to highest**, as an in-order
subsequence of the standardized order in `Overseer/Services/ModelCatalogs/ThinkingLevelOrder.json`
(lowest first; read the file rather than a copy of it), which the model pickers sort same-name models
by. A provider level outside that list is added to the file at the rank the provider
intends, in the same change; `ThinkingLevelOrderTests` fails on an unknown level, an array out of
order, or a level in the file that no catalog or retired entry uses.

For Anthropic, `AnthropicProvider` sends the chosen level as `output_config.effort` next to
`thinking: { type: "adaptive" }`. All supported Claude models use adaptive thinking; there is no
legacy fixed-budget path to consider.

> [!IMPORTANT]
> **Effort support is per model — check it, do not copy it blindly.** `xhigh` in particular is not
> universal: it is supported on Fable 5.1, Fable 5, Opus 5, Opus 4.8, Opus 4.7 and Sonnet 5, but
> **not** on Opus 4.6 or Sonnet 4.6, which support `max` without it. The authoritative per-level,
> per-model list is the "Effort levels" table at
> `https://platform.claude.com/docs/en/build-with-claude/effort` — read it for every new Claude
> model rather than copying the previous entry's array.
>
> **Google is per model too.** `minimal` is accepted by Gemini 3.5 Flash, 3.5 Flash-Lite and
> 3.6 Flash, but **rejected by 3.7 Flash and 3.8 Flash**, whose documentation states it is not
> supported and returns an error. Read the levels from
> `https://ai.google.dev/gemini-api/docs/models/<model-id>` or the per-model table at
> `https://ai.google.dev/gemini-api/docs/thinking` for every new Gemini model. The
> `/v1beta/models` dump does not carry them — its `thinking` flag is a boolean.
>
> **OpenAI is per model as well.** The GPT-5.4 and GPT-5.5 models have no `max`; GPT-5.4 Pro and
> GPT-5.5 Pro support `medium`, `high` and `xhigh` only; GPT-6 Astra, GPT-6.1 Sol and the GPT-6.2
> models reject `none`. The list is the *"Reasoning.effort supports"* sentence on the model's page.

### Display name conventions

A display name follows **the provider's own usage**: take the word order from the provider's model
page, and never carry one provider's order over to another.

| Provider | Form | Examples |
|----------|------|----------|
| Anthropic | `Claude <tier> <version>` — **version last** | `Claude Opus 5`, `Claude Fable 5.1` |
| Google | `Gemini <version> <tier>` | `Gemini 3.5 Flash`, `Gemini 3.5 Flash-Lite` |
| OpenAI | `GPT-<version> <tier>` | `GPT-5.5 Pro`, `GPT-5.6 Luna` |

## The Prefix-Matching Contract, and Its Two Traps

`ModelMetadataService` runs one matching routine for both of its questions:

- **`IsWhitelisted`** decides whether the model picker offers the model at all.
- **`GetMetadata`** decides which catalog entry describes it: name, release date, effort levels,
  limits and pricing. It is also called for model IDs a user or admin typed by hand through
  **Custom…**, which no save endpoint checks against the whitelist.

The routine takes the **longest** catalog prefix that the ID starts with (case-insensitive)
**and** that ends at a boundary, meaning the ID ends there or continues with `-`. So `gpt-5.4`
never matches `gpt-5.45`. A shorter prefix is never used instead of the longest one. The rest of
the ID is then classified:

| Kind | Rest of the ID | Example (prefix → ID) | Whitelisted | Metadata |
|------|----------------|-----------------------|-------------|----------|
| Exact | empty | `claude-opus-5-5` → `claude-opus-5-5` | yes | the entry |
| Snapshot | `-` plus exactly 8 digits, `dddd-dd-dd`, or exactly 3 digits | `gpt-5.4` → `gpt-5.4-2026-03-05`; `gemini-3.7-flash` → `gemini-3.7-flash-001` | yes | the entry |
| Unknown version | first `-`-separated segment is only digits and dots, and not a snapshot | `claude-opus-5` → `claude-opus-5-6` | **no**, and a warning is logged | **none** |
| Variant | anything else | `gemini-3.5-flash` → `gemini-3.5-flash-preview` | no | the entry |

The `Variant` row is why a hand-typed `gpt-5.4-mydeployment` still gets GPT-5.4's limits and
price. The `Unknown version` row is why a new point release never inherits its predecessor's.
`ModelMetadataServiceTests` pins every row.

### Trap 1 — an uncatalogued point release is invisible, not mislabelled

A new `claude-sonnet-5-1` is an unknown version of `claude-sonnet-5`. It does **not** appear in
the model picker until it has a catalog entry of its own, and a hand-typed one gets no name, no
price and no effort levels. The first time the picker's listing meets it, Overseer logs a warning
that contains `looks like a new version of catalog entry` and names both IDs.

> **A new model missing from the picker is the expected symptom, not a provider problem.** Add
> the entry. Afterwards, still check that the picker shows the intended *display name and
> release date*.

If the warning names an ID that is really a dated snapshot in a shape the table does not know,
extend the `Snapshot` check in `ModelMetadataService` and add a test row. Do not add a catalog
entry for a snapshot.

### Trap 2 — order does not matter, but strict prefixes do

Array position is irrelevant, because the longest match wins. `gpt-5.4` and `gpt-5.4-pro`
coexist correctly wherever they sit in the file, and so do `gemini-3.5-flash` and
`gemini-3.5-flash-lite`.

What does matter: an entry whose prefix is a **strict prefix of a different model's ID**, up to a
`-` boundary, describes that model through the `Variant` row whenever the more specific entry is
missing. The picker still does not offer it, because a variant is not whitelisted, but a
hand-typed `gpt-5.4-pro` would get GPT-5.4's metadata. Add the specific entry and the capture
stops.

## Workflow

1. **Confirm the model is eligible.** `supported_ai_models` restricts Overseer to models released
   on or after 2026-01-01. Do not add older models.
2. **Get the exact model ID and specs** from the provider (see below). The ID must be the one the
   provider's API accepts — for Anthropic that is the bare ID with **no date suffix**
   (`claude-sonnet-5`, never `claude-sonnet-5-20260630`, which returns `404`).
3. **Check for an existing entry**, and search the Overseer log for the model ID's
   `looks like a new version of catalog entry` warning (Trap 1). An entry whose prefix the new ID
   extends with a numeric segment does not describe it.
4. **Append the entry** to the end of the provider's catalog array, matching the file's existing
   grouping and indentation (two spaces).
5. **Preserve the file's encoding**: UTF-8 **without BOM**. Match the line endings the file
   already uses — the catalogs are **LF**, not CRLF. Verify by byte count, never with `grep`.
6. **Rebuild** — `dotnet build Overseer\Overseer.csproj`. Without this the change is invisible.
7. **Verify** — see below.

### Where to source the specifications

| Provider | Source | Maps to |
|----------|--------|---------|
| Anthropic | The model's overview page, `https://platform.claude.com/docs/en/models/<model>/overview` — the "Specifications" tables | Model ID, context window, max output, released date |
| Google | `GET https://generativelanguage.googleapis.com/v1beta/models?key=<API_KEY>` for the ID and the token limits, **plus the model's own page**, `https://ai.google.dev/gemini-api/docs/models/<model-id>`, for the thinking levels and the launch date | `name` minus `models/` → `prefixes`; `displayName`; `inputTokenLimit` → `contextWindowSize`; `outputTokenLimit` → `maxOutputTokens`; the levels listed on the model page → `thinkingLevels`; a stated launch date → `releaseDate` |
| OpenAI | The model's page in the OpenAI docs, plus `GET https://api.openai.com/v1/models` for the exact ID; the pricing page's Flex, Fast and Ultrafast tables | Model ID, context window, max output; the model page's *"Reasoning.effort supports"* sentence → `thinkingLevels`; the tier tables → `serviceTiers` and each tier's multiplier |

Google's API does not report a release date. Prefer a launch date stated on the model's own page
or model card; fall back to the current UTC date only when none is published. Anthropic and OpenAI
publish one — use the published date, not today's.

## Verification

```powershell
Get-Content Overseer\Services\ModelCatalogs\<Provider>ModelCatalog.json -Raw | ConvertFrom-Json | Out-Null
```

A malformed catalog does **not** fail loudly: `LoadCatalogs` deserializes it to `null` and
silently skips the whole provider, so every model from that provider disappears from the picker.
Always parse the file after editing.

```powershell
dotnet build Overseer\Overseer.csproj
dotnet test Overseer.Tests --filter-not-trait "Category=UsesExternalApi"
```

The filter is mandatory: without it the run calls live provider APIs and spends real quota (see
`testing_guidelines`). `ModelMetadataServiceTests`, `SubAgentCatalogTests` and
`DelegateToSubAgentToolTests` exercise `ModelMetadataService` against the real catalogs;
`ModelMetadataServiceTests` checks that every prefix resolves to its own entry and that no prefix
is repeated, so a new entry is covered with no test change.

Then, in the running app: open the **Models** page, pick the provider, and open the model picker.
Confirm the new model shows the intended display name, sorts by its release date, and reports the
expected context window, max output, and thinking levels. Confirm the *previous* version still
appears separately under its own name — proof that the new entry did not capture it.

> The picker lists models fetched live from the provider's own `/models` API and filtered through
> the catalog. A model absent from the provider's API will not appear no matter what the catalog
> says, and no frontend file needs changing to add a model.

## Token Pricing

Pricing is part of the catalog entry, in its `pricing` object (see § The `pricing` Object above).
There is no pricing configuration section. The conditional rate cards (`longContext`,
`serviceTierMultipliers`, `scheduledChange`) are documented in
`docs/overseer/adding-ai-models.md` § *Optional: Configure Token Pricing*.

### Pending: Gemini 4 cache-write token count

- **What is missing.** From 2027-01-12 Google bills cache writes on every Gemini 4 model at 1.25×
  the input rate, and each Gemini 4 entry carries that rate in its `scheduledChange`. But Gemini's
  `usageMetadata` reports no cache-write token count, so `GoogleProvider` sets
  `CacheCreationTokens = 0` and those writes cost 0.
- **Why.** By decision of 2026-12-11 the count is not estimated (for example from the uncached
  prompt tokens). The catalog's rule is to omit what is not published rather than guess.
- **What starts the work.** Any one of these:
  - a write-count field appears in the `generateContent` `UsageMetadata` reference;
  - a write-count field appears in the `python-genai` or `js-genai` usage-metadata types;
  - the `[Main Chat - Google] unrecognized usage fields:` debug line shows one on a Gemini 4 call.
- **What to do then** (follow-up round A of `gemini4_cache_write_pricing`, a planned change):
  - [ ] Confirm the field's name, and whether Google documents written tokens as a subset of
        `promptTokenCount`.
  - [ ] Read the field into `CacheCreationTokens` in both `GoogleProvider` usage parsers, the
        streaming parser and `ParseTitleUsage`.
  - [ ] If written tokens are a subset of `promptTokenCount`, set
        `UncachedInputTokens = Math.Max(0, prompt - cached - written)`; otherwise keep
        `prompt - cached`.
  - [ ] Add the field to the `[Main Chat - Google] usage:` debug line and to
        `KnownUsageMetadataFields`.
  - [ ] Test both parsers, including a response without the field (writes = 0) and the rule that
        the token buckets never sum to more than `TotalPromptTokens`.
  - [ ] Re-read the Gemini API pricing page and update each Gemini 4 entry's `asOf`.
  - [ ] Remove the comment at both `CacheCreationTokens = 0` sites, the *Known gap* callout in
        `docs/overseer/chat-response-telemetry.md` § 2, the "not yet costed" note in
        `docs/overseer/adding-ai-models.md`, and this section.
  - [ ] Bump `BenchmarkAssessmentPrompt.HarnessVersion` and add a `CandidateAccounting` entry to
        `HarnessImpactLedger`, as harness 67 did for OpenAI: Gemini 4 cost series step up with no
        change to the chat, and old runs hold 0 written tokens, so no repricing bridges the step.

## Renaming a Model

A display name is also stored, in saved configurations and in what past runs, chats, logs and reports
recorded, so changing `displayName` alone leaves the old name everywhere. To rename a model:

1. Move the old name to the entry's `formerDisplayNames` and change `displayName`. The old name stays there
   for good, so a restored backup or an old import can be synced again.
2. Rebuild and restart Overseer.
3. Back up the database. On **Admin → Database**, read the *Former Model Names* count, then run **Sync Model
   Names With Catalog** and **Sync Recorded Model Names** in that order, each as a dry run first.

Run both together, before the next GnollBench run. `SystemAiConfigurationSnapshotStore.Canonicalize` hashes
`DisplayName`, so a renamed configuration captures a new snapshot row with a new id, which chat consistency
reads as a changed assessor. Only the recorded-names sync keeps that run on the older row. What each action
changes and leaves alone is in `docs/overseer/chat-data-retention.md`, *Model Name Sync*.

## Retiring a Model

When a provider withdraws a model, it moves from its catalog to the **retired-models list**,
`Overseer/Services/ModelCatalogs/RetiredModels.json` (a flat array of `RetiredModelEntry`,
`Overseer/Services/RetiredModelEntry.cs`, embedded by the same `*.json` glob). What users, admins and
GnollBench then do with it is in `docs/overseer/adding-ai-models.md` § *Retiring a Model*.

Checklist:

1. **Add the retired entry first**, at the end of `RetiredModels.json`, while the catalog entry still
   exists to copy from:
   - `provider` — `Anthropic`, `Google` or `OpenAI`.
   - `prefixes`, `displayName` — the catalog entry's own.
   - `retiredOn` — the withdrawal date, `yyyy-MM-dd`.
   - `note` — optional, one sentence users see after the removal date.
   - `replacement` — optional; **must be a catalogued (whitelisted) model ID** of the same provider.
   - `lastKnown` — the entry's **base card**: `thinkingLevels`, `contextWindowSize`,
     `maxOutputTokens`, and `pricing`'s `inputPerMillion`, `outputPerMillion` and
     `cachedInputPerMillion` (not `longContext` or `scheduledChange`). It only prefills *Keep as custom
     model*; it is never runtime metadata or pricing.
2. **Delete the catalog entry.** Keep the file's encoding and LF line endings, and parse both files
   after editing (§ Verification): a malformed `RetiredModels.json` is only logged as a warning and
   read as an empty list, so nothing is retired.
3. **Move tests that used the retired ID as a catalogued model** (whitelisting, metadata or pricing
   assertions about it) to the replacement. Other occurrences of the old ID in tests are opaque data
   and stay.
4. **Rebuild and run the tests.** `ModelMetadataServiceTests` guards the list: it loads; no retired
   prefix equals or is shadowed by an active prefix of the same provider; every `replacement` is
   whitelisted; every `retiredOn` parses as `yyyy-MM-dd`; a retired prefix matches with and without a
   snapshot suffix. No test change is needed for a new retired entry.

An active catalog entry always wins: `GetRetiredEntry` returns null for any ID the catalog describes
(`IsDescribedByCatalog`), so a retired prefix never hides an offered model. Matching is exact or
exact-plus-snapshot only — a retired prefix has no `Variant` row.

> [!WARNING]
> **Deleting a catalog entry without adding a retired entry makes the model *Not in catalog*, not
> *Removed*.** `ModelAvailabilityService.Evaluate` falls through to its last status: users see a blue
> advisory with no retirement date and no replacement, `ConfigHealthService` raises **no** admin
> alert, and the GnollBench launcher does **not** refuse it. Both halves, every time.

## What NOT to Do

- **Do not edit `ModelMetadataService.cs`** to special-case a model. There are no per-model
  branches and none may be added; `supported_ai_models` forbids legacy parsers and regexes.
- **Do not add a hardcoded model list to the Angular client.** There is none, by design.
- **Do not change `RecommendedModels` in `Overseer/appsettings.json`** unless asked. It is a
  curated default per provider, not a "newest model" pointer.
- **Do not touch `MaxOutputTokensPerProvider`.** It is an independent request cap, unrelated to a
  model's ceiling.
- **Do not add beta-only capabilities** to `reasoningSummaries` or `thinkingLevels` unless the
  provider integration actually implements them.
- **Do not add models released before 2026-01-01.**

## Related Skills

- **`adding_gemini_models`** — bulk import of many Gemini models from a Google API dump.
- **`supported_ai_models`** — which models are eligible, plus measured provider latency and
  service-tier behaviour.
- **`server_implementation_planning`** — a catalog change plus documentation touches several
  files and needs a plan.
