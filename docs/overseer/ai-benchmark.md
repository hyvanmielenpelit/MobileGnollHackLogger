# Overseer AI Intelligence Benchmark Feature

> *Naming: the Second Reader (single-assessor runs) and Reference Reader (panel runs) were called
> the "second opinion" before 2026-09-27. Database columns, API fields and code identifiers still
> use `SecondOpinion*`, as do reports exported before that date and the history sections below.*

The AI Intelligence Benchmark subsystem in Overseer provides automated, reproducible evaluation of AI models against domain-specific roguelike game knowledge, spoilers, monster/item stats, and C codebase logic for GnollHack.

**Purpose and priorities.** AI benchmarking serves, in this order of importance: **(1) improving the main AI chat of the Overseer** — the benchmark runs the production chat prompt and the production tools, so it is how the chat is debugged and fixed: that the system and its tools work correctly, that the models perform at maximum efficiency, and that there are no bugs or other problems; **(2) improving the benchmarking system itself**, so that it works rigorously and correctly and its results serve both the chat and a scientific comparison of models; and **(3) the results themselves** — how well different models perform as the Overseer assistant. It therefore has two uses — debugging and improving the chat, and deciding which models the chat should use — and both aim at the best possible AI assistant experience for regular users of the Overseer. § 9.1 *What the Benchmark Tells the Chat* describes the first use in detail.

---

## 1. Architectural Overview

The benchmark framework consists of:
- **Suites & Questions**: Configurable collections of questions stratified across difficulty tiers (`Simple`, `Intermediate`, `Advanced`), with AI-assessed difficulty scores ($1\text{--}100$).
- **Multi-Dimensional BARS Assessment**: Behaviorally Anchored Rating Scales (0–6) evaluated across four distinct dimensions:
  - **Accuracy** (Weight: 55%)
  - **Completeness** (Weight: 25%)
  - **Conciseness** (Weight: 10%)
  - **Readability** (Weight: 10%)
- **Critical Error Ceiling**: If an answer contains critical hallucinations, dangerous commands, or complete fabrications, its overall Quality Score is hard-capped at the critical error ceiling (default: 25).
- **Logarithmic Speed Decay**: Response speed is graded relative to a target latency (default: 5,000 ms) using $Speed = \text{clamp}(100 - k \cdot \log_2(\text{DurationMs} / \text{TargetMs}), 1, 100)$.
- **Pipelined Evaluation & Concurrency Control**: Assessments are pipelined concurrently with candidate answer generation when candidate and assessor models use separate API keys, while safely serializing when sharing a rate-limit semaphore permit.
- **Provider Error Isolation**: Distinguishes between genuine model errors (wrong answers, hallucinations) and failures of the API call, and among the latter between the provider's and our own. From harness 56 every candidate and grader attempt is recorded in an append-only attempt ledger with an outcome class: overload (503, 529), server errors, provider timeouts and broken streams are **provider errors**; most HTTP 429 responses are our own rate limit as the providers document it, and an unexplained 429 is **unattributed**, never the provider's; our billing, key, request, governor, network and per-question time budget failures are **ours** and never count against the provider. A terminal answer ending on a provider or unattributed class is `ProviderError`, one ending on our side `Failed`; both are excluded from scores and denominators. The provider error rate, its count and the re-runs a model needed are reported per run, per battery run, in Model Comparison and in Chat Consistency. See [`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md).
- **Configurable Scoring Profiles**: Entities defining weights, level-to-score mappings, critical error ceilings, speed target latencies, decay factors, and maximum parallel questions.
- **Exportable Markdown Reports**: Generates comprehensive 7-section Markdown reports containing run manifests, results summaries with Intelligence and Speed indices, question replies, tool traces, scoring methodology, and final qualitative synthesis.
- **Multi-Suite Batteries**: A battery is a named, fixed set of two or more suites with declared weights. A battery run tests one model on every suite of the battery, one suite after another, *R* times each, and combines the per-suite results into an **Overall Intelligence Index** with an uncertainty interval, a suite profile, weighting-sensitivity figures, speed and cost composites, a leaderboard per comparability class and a paired comparison of two results. See [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md).
- **Model Batches**: several models under test run one after another under one settings set — a single run, a replicate series or a battery run per model — with guardrails the server evaluates before Start (blockers, warnings to acknowledge, advice), a whole-batch run-limit calculation, run-time guards that stop the batch when the instrument moves, and one progress dialog that opens each member's own. See [`ai-benchmark-model-batches.md`](ai-benchmark-model-batches.md).
- **Report Packs and the Download Center**: For a Model Comparison, or one of its entries, a separately chosen writer model writes an Executive Summary and a Root Cause Analysis from computed figures — the Root Cause Analysis explaining, with hypotheses graded by code, why the models did well or badly on intelligence, speed and cost; stored documents render deterministically at a chosen disclosure level and peer naming, and download singly or as a ZIP with a manifest. Their PDF and Word copies can carry the comparison's own charts, drawn in the browser from the wizard's chart settings and stored beside the document, and every Root Cause Analysis carries four charts drawn on the server. The Model Comparison wizard's step 3, *Write*, writes them, and its step 4, *Documents*, lists, views, charts, downloads and deletes the documents of the comparison that is open; the Model Comparison launcher, under its **Open Comparison Wizard** button, sums up every comparison document as **Comparison reports** and opens them in the Download Center. See [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md).

### Run Target: One Suite or a Battery

The launcher's *Test Setup* fieldset opens with **Run Target**, a radio group:

- **Single suite** (the default) — the *Benchmark Suite* select, and *Number of Runs*: one run, or a
  series of replicate runs of that suite ([`ai-benchmark-multi-run.md`](ai-benchmark-multi-run.md)).
- **Battery** — the suite select is replaced by a **Battery** select listing the batteries that can run
  (not archived, no deleted suite, no validation error), whose info tip shows the suites in run order
  and their weights; *Number of Runs* becomes **Runs per Suite**, bounded by
  `floor(maxMembersPerBattery / K)`; *Wait when the run cap blocks the next run* is offered, and is
  required when the battery plans more launches than the daily cap; the series projection becomes a
  **Battery Projection** summed over the suites; and **Reuse earlier runs** can fill slots from
  eligible earlier runs instead of launching them.

*Start* then starts a battery run (`POST /api/admin/benchmark/batteries/runs`) instead of a run or a
series, and a battery banner follows it. Every launcher setting is remembered across reloads as soon as
it is changed, Run Target and the battery included; the reuse choice is not. A *Report Writer* chosen in battery mode writes the battery's two documents, the Executive Summary and the Root Cause Analysis, once it
has finished and been analyzed, and the member runs write none. Batteries are defined on the
**Batteries** tab, and battery runs are listed in **Run History**. Everything about batteries is in
[`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md).

**Models: one model or a model batch.** Above *Test Setup*, the card opens with **Models**, a radio
group: *One model* (the default) or **Model batch**, which replaces *Model Under Test* with a multi-model
picker and runs several models one after another under one settings set — on a suite (one run or a
replicate series per model) or on a battery (one battery run per model) — with server-evaluated
guardrails shown before Start. See § 3 *Model batches* and
[`ai-benchmark-model-batches.md`](ai-benchmark-model-batches.md).

### Run Progress Dialog

Starting a run opens a modal progress dialog, reachable again at any time from the **Show Progress** button on the active-run banner.

The dialog header carries the run number, the suite and the scoring profile. The models are **not** in the header: they appear directly below it in a roster (*Model under test*, *Assessor*, in a panel run *Co-assessor* and *Reference reader*, and *Report writer* when the run names one), badged exactly as the model selectors in the GnollBench tab badge them — thinking level, reasoning mode, provider, requested service tier, and parallel tool calls — so the configuration under test is legible without opening the report. The active-run banner names the grader as *Assessor:*, or *Assessors:* in a panel run.

**Layout.** The dialog is full-screen (`gh-dialog-fullscreen`). Its body holds two sections: the **overview** — alerts, roster, stage rail, progress bars, statistics, cost panel, failed-questions alert and diagnostics, in that order, with no heading of its own — and **Questions**, the per-question list under the shared gold section heading (`gh-section-title`) with its count in a small pill. The dialog title is the focus target when the dialog opens, and while the run detail is loading the subtitle reads *Starting benchmark run…*. The content wrapper is an inline-size container (`run-progress`): below `60rem` of dialog content width the two sections stack in one column and the body scrolls as a whole; at `60rem` and wider the body is a two-column grid (`minmax(0, 3fr) minmax(22rem, 2fr)`) in which each section scrolls on its own, with `overscroll-behavior: contain` and a stable scrollbar gutter. The Questions section is focusable (`tabindex="0"`, with a visible focus ring) so a keyboard user can scroll it. The overview stays a block container, because the cost panel relies on margin collapse. A scored question row shows its published score beside its status chip — the panel score in a panel run (once both members have scored), otherwise the quality score — in tabular figures, as a badge colored by the Run History tiers (green from 80, amber from 50, red below), which repeats what the number says.

It presents the run as **three** stages, which is how `BenchmarkService.ExecuteRunAsync` (and `RunFailedQuestionsAsync` for a re-run) actually sequences the work; a run that names a report writer has a fourth, *Writing reports*, after it (*Stage 4* below):

1. **Answering and grading** — every question is answered, in parallel up to `MaxParallelQuestionsUsed`, and each answer is then assessed, its unverified claims checked, and a second reading taken on it by the second reader (the reference reader in a panel run), all before the loop moves on. Most claim checks and most second readings of a run happen here, not later.
2. **Follow-up grading passes** — once every answer is graded, a serial tail runs: the remaining claim checks (mainly contested verdicts and critical-error splits), then the outlier sweep or the sample top-up in the modes that have one, then the remaining claim checks again for any split the sweep created.
3. **Synthesis and scoring** — the holistic report and final indices are produced.

Stage 1 is one stage and not three because the executor pipelines assessment, verification and the second reader behind each answer inside the same loop, in both the sequential and the parallel branch, so no instant of it belongs to only one of them. (The one exception is a credential collision between the candidate and assessor configurations, which serialises the assessments behind all the answering; that still falls inside stage 1.) Stage 2 is one rail item and not two because the server marks `Verifying` **twice** — before and after the second-reader pass — so an item per pass would step the rail backwards near the end of a run. In `Flagged` mode with no contested verdicts the tail makes no model call at all and stage 2 may be visible for a single poll or none; that is truthful, and stage 1's counters already carried the work.

The stage comes from the server's `BenchmarkRunDetailDto.Stage` whenever there is one, because nothing in the answer rows moves during the tail and no client-side derivation can see it. The derivation is the fallback for a run this process is not executing, or a detail from a server predating the field, and it can only reach stage 1 or stage 3. **Diagnostics** name the pass the rail collapses away: `Stage: 2 of 3 (verifying)` or `2 of 3 (second reader)` (`reference reader` in a panel run), and `(server)` or `(derived)` for its source. Two determinate progress bars — Answers and Assessments — stay visible throughout, so a full Answers bar during grading does not read as a hang.

**Stage 4 — Writing reports.** When the run names a report writer (`reportWriterModelConfigurationId`), the roster has a *Report writer* row (name, thinking level, provider badge, from `ReportWriterDisplayName`, `ReportWriterThinkingLevel` and `ReportWriterProvider`), the stage rail has a fourth item, *Writing reports*, and every stage label reads *Stage n of 4* (*of 3* without a writer, the diagnostics' `Stage:` line included). The run itself is not in this stage: it ends **Completed** when scoring ends, and stage 4 follows it, driven by the run's `reportDocumentsStatus` (the automatic run-completion documents of [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 11).

- **Current** while a Completed run's status is *Pending* or *Writing*, and — because the server queues the job just after scoring — while it is still *NotRequested* for up to `RUN_REPORT_STAGE_GRACE_MS` = 30 s after the dialog first saw the run terminal. Stages 1–3 then show as done. The dialog keeps polling the run, and polls the run's report job (`GET …/runs/{runId}/report-documents/job`) beside it; the status line reads, for example, *"Stage 4 of 4 — Writing reports: waiting for the report writer (1 job ahead)"*, *"… preparing the fact sheet"* or *"… writing the Executive Summary (1 of 2)"* (*revising* during a revision turn).
- **Done** at *Completed* or *CompletedWithWarnings*: the status line appends *"Reports written: 2 documents, 1m 48s."* (*"Reports written with warnings: …"*) to the run's own result. *Failed*, *Skipped* and *Canceled* end the stage without marking it done, and the status line appends *"Report writing failed: <message>."*, *"Report writing skipped: <message>."* or *"Report writing canceled: <message>."*. A run that did not end Completed, or whose writing never appeared within the grace, gets no stage-4 sentence.
- **The stat strip** has a *Reports* cell: *Waiting*, then the live elapsed time since the writer took the report-pack slot (*"1m 05s · writing"*, on the server's clock from the job view), then the stored count and duration (*"2 documents, 1m 48s"*), *None written* or *Not written*.
- **The cost panel** has a *Report writer* row — the job's running cost while writing, then `ReportDocumentsCostUsd` — and *Run total with reports*, in a block of its own under the note that the AI-written reports are outside the benchmark's own cost. The run's stored `EstimatedCost` and every figure above that block are unchanged.
- **Completion signal.** One user action starts one chain of server work, and the chime, the tab-title mark and the desktop notification fire once, at its end: when stage 4 ends (or its 30-s grace passes with nothing queued), not when scoring ends. A battery member's terminal poll reads its battery run fresh; when that battery run is live, still has post-run work (`postRunWork` not `None`), changed status while the run ran, or is already watched, the battery run takes the signal and the member does not chime on its own. The run's signal key carries its generation (`run:<id>:<rerunCompletedAtUtc ?? completedAtUtc>`), so one settled state signals once and a later re-run of the same run signals again (§ *Harness Version 52 Updates*). Which sound plays follows one end rule for every run kind: the completion chime for a run that ends `Completed` or `CompletedWithLimits`, the *AI Benchmarking Failed* sound for one that ends `Failed` or `CompletedWithErrors`, nothing for a cancel (§ *Model Batches, the Failure Sound and Chat Consistency v16*).
- **Diagnostics** gain a `--- REPORTS ---` block: writer (provider / model id, thinking), status, message, documents written, duration, tokens and cost, marked as outside the run's own cost.

The writing is not part of the run by design. Writing the reports inside the run was rejected: a writer failure would blemish a run whose scoring succeeded, a queue behind a running Report Pack would delay the run's end, and every run's duration would change with the writer.

**A finished run's rail.** While a run is live, the rail's items are pending, current or done as above. Once the run is terminal, each stage says what happened to it (`runRailItems`), with a short note under its name, and its state is also given in visually hidden text, so color never carries it alone:

- **Stage 1** is *done* (*18 of 18 answered*), or *ended* (amber) where a Cancelled or Failed run stopped (*Stopped at 12 of 18*).
- **Stage 2** is *skipped* (muted, dashed ring, *Not configured*) when the run has no claim verifier and no second or reference reader; otherwise *done*, with *17 claims checked · 18 reference readings* (*second readings* in a single-assessor run).
- **Stage 3** is *done* for a completed run (*Synthesis written* when the run has synthesis tokens, else *Scored*).
- A Cancelled or Failed run marks the stage it stopped in *ended*; the stages before it are *done* and the stages after it *pending*, with *Not reached*.
- **Stage 4** keeps the mapping above; a run whose reports ended Failed, Skipped or Canceled shows it *ended*, and one whose reports were never written shows *Not written*.

**The dialog's own run.** The dialog shows the run it was opened for, which need not be the live run. Opening a member's progress from the battery progress dialog, or a finished run while another is running, makes it the **viewed run** (`BenchmarkActiveRunMonitor.viewRun`); the banner keeps showing the live run. While the viewed run is also the live run the dialog reads the live poller's detail. When the live run moves on (a battery starting its next member), a reduced viewed-run poller takes over: it fetches the viewed run while it is running or its reports are under way, and its report job during stage 4, then stops. It never chimes, takes the background-activity lock, applies the re-run grace or reloads history, and it discards a response for another run or an older poll, as the live poller now does too. While the viewed run's detail is loading the status line reads *Loading run #N…*. Every close path — the close button, **Back to Battery**, Escape, **View Full Report** and leaving the page — clears the viewed run; **Back to Battery** reopens the battery the member was opened from, by its id, even when another battery is live. The banner's **Show Progress** and a failed-question re-run return the dialog to the live run.

The per-question list merges the suite's questions (fetched once when the dialog opens) with the run's answers, and distinguishes five states:

- **Pending** — the question has not been dispatched.
- **Answering** — the request has been sent to the provider and no reply has arrived yet.
- **Answered / Scored** — an answer row exists.
- **Verifying** — the claim verifier is re-reading a row that already carries a score.
- **Second reader** (**Reference reader** in a panel run) — the second reader or reference reader is grading such a row again.
- **During a failed-question re-run**, a scope member reads **Pending** until its request is dispatched, **Answering** while it is in flight, and then its re-executed row's own state; its previous failure chip is not shown while the re-run is running. Under a re-run scope the Elapsed stat reads **Re-run elapsed** and measures the re-run's own span from `RerunStartedAtUtc`, because the run's `CompletedAtUtc` stays fixed across a re-run. `RerunCompletedAtUtc` is cleared when a re-run starts and is ignored while the run's status is Running, so a second re-run's own elapsed stat is never computed against the previous re-run's stale end stamp.

The last two appear **inside stage 1** as well as during the follow-up passes, because that is where most of that work happens. Both come from in-flight sets that the wrapper methods `VerifyAnswerClaimsAsync` and `RunSecondOpinionAsync` set and clear in a `finally`, so every caller marks the row and a throw or a cancel cannot leave it pulsing.

**Claims verified** and **Second readings** (**Reference readings** in a panel run) are plain counts in the statistics strip, not progress bars, and each appears only when the run configured that role. Neither has an honest maximum: only an answer whose assessor listed unverified claims is a verification candidate, and only an answer whose trigger fired is a second-reader candidate, so a bar drawn against the answered count either sits full or never fills. A `· N in progress` suffix shows the in-flight count while the role is reading a row.

**Elapsed.** The *Elapsed* stat (*Re-run elapsed* under a re-run scope) is `formatElapsed` (`benchmark-run-format.ts`): whole seconds, floored — *45s*, *3m 05s*, *1h 02m 05s* — never milliseconds or a decimal. It is refreshed by `startElapsedTicker` (`utils/elapsed-ticker.ts`), which the multi-run and battery progress dialogs share along with the format: a self-aligning `setTimeout` chain that schedules each tick for the moment the elapsed time from the run's start (the re-run's under a re-run scope) next crosses a whole second, plus 20 ms — a plain 1,000 ms while no start is known — so the figure changes once a second at a steady phase and a late timer can neither skip nor repeat a second. Nothing is scheduled while the document is hidden; on becoming visible again it ticks once and re-aligns. `BenchmarkActiveRunMonitor` keeps the ticker's stop function in `runElapsedInterval`. This ticker only redraws the page; it is not the pollers' worker ticker.

The dialog has exactly **one** polling live region — the status line under the Assessments bar, which announces the stage. A second one would announce continuously for the length of the run.

`BenchmarkService` creates a `BenchmarkRunAnswer` only after the model replies, so in-flight state is not derivable from the answers alone: it comes from `BenchmarkRunManager`, which records the order indexes currently in flight (`MarkQuestionInFlight` before the provider request, cleared in a `finally`) and exposes them as `BenchmarkRunDetailDto.InFlightOrderIndexes`. The list is empty for any run that is not the current, still-running one, so a completed run or a restarted server reports nothing rather than stale state.

Diagnostics are assembled **client-side from the run detail**, not from a server-side log — `BenchmarkRunManager` keeps none, and the DTO already carries the run manifest, token counters, flags, and per-question error and HTTP status codes. Answer text, thought text, and assessor comments are deliberately excluded: they are long, model-generated, and already reachable through the run detail dialog and the Markdown report.

Reloading the admin page mid-run restores the banner via `GET /api/admin/benchmark/runs/active`. The dialog is **not** auto-opened on load, so it never steals focus from work in progress.

### Runs That Stop Early: Totals Without a Score

A run that never reached the end of its suite has a real cost and a real elapsed time, and no score. The harness keeps those two facts apart.

**`ApplyTotals` versus `Apply`.** `BenchmarkRunFinalizer.ApplyTotals` writes the measured totals — candidate, assessor and claim-verifier token sums, the long-context subsets, `TotalAnswerDurationMs`, `ToolOverheadMs`, `AnsweredQuestionCount`, `UnansweredQuestionCount`, and every integrity and advisory counter. It touches neither `Status` nor `CompletedAtUtc` nor any of the four score columns. `BenchmarkRunFinalizer.Apply` calls it and then adds the scores: `QualityIndex`, `QualityIndexStandardError`, `UnweightedQualityIndex`, `SpeedIndex`, the completion timestamp and the computed status. `Apply` remains the only writer of the score columns.

**Every abort path records totals and no score.** `ExecuteRunAsync`'s sequential loop cancellation check and its two terminal handlers call `ApplyTotals` before saving, leaving their own `Status`, `CompletedAtUtc` and `ErrorMessage` assignments intact. A live run also records the wall clock its own stopwatch measured, up to the stop. `POST .../runs/{id}/cancel` does the same for an **orphaned** row — one whose live run is gone, so its abort path will never run — deriving the elapsed figure from the two timestamps; it deliberately does not do this when a live run was cancelled, because that run measures its own wall clock.

**A cancelled retry is not an abort.** A retry never removes an answer row, so a run whose answers covered its suite before the retry still covers it after the cancel — writing `Canceled` there would be a claim the run stopped early, and would make every later re-run refuse it. All six retry handlers (`RunFailedQuestionsAsync`, `RerunSingleQuestionAsync`, `ReassessSingleQuestionAsync`'s non-trial branch, `RerunFinalSynthesisAsync`, `RetryFailedAssessmentsAsync` and `RetryFailedClaimVerificationAsync`) therefore call `RestoreTerminalStatusAsync` on cancellation, which re-finalises the run over its whole answer set and records the reason in `ErrorMessage`. Each also checks the token as the first statement of its `try`, so a retry launched with an already-cancelled token takes that path rather than failing on whatever it touched first; the load that precedes the `try` deliberately passes `CancellationToken.None`, because a throw there would escape past both the handlers and the `finally` that releases the run manager. `POST .../runs/{id}/cancel` does the same for a row whose answer rows cover its suite, writing `Canceled by operator.` as the reason. A trial re-assessment is unchanged: it restores the status the caller captured.

**An interrupted run becomes `Failed` and carries no index.** `CleanupOrphanedRunsAsync` runs at startup and finalises every row left `Running` by a restart. It records the totals, sets `Failed` with `Run interrupted by application restart.`, and publishes no index: an index over the answers that happen to exist describes a fraction of the instrument and is, once stored, indistinguishable from an index over all of it. `TotalDurationMs` is left at zero, because wall clock to the moment cleanup runs would include the outage between the crash and the restart. The Run History card's *Duration* and the report both fall back to the timestamps and label the figure as elapsed.

**Re-scoring and re-running are refused on such a run.** The test is `BenchmarkRunFinalizer.IsAbortedRun`: the status is `Canceled` or `Failed` **and** the run has fewer answer rows than `TotalQuestionCount`. `RescoreRunAsync` returns an error for such a run, and the six endpoints that end in `Apply` — reassess answer, rerun answer, rerun synthesis, retry failed assessments, retry claim verification, rerun failed questions — answer 400 with the same message. The coverage half of the test is what the refusal text has always claimed ("stopped before finishing its suite"), and it is what separates a run cancelled part-way through answering from one cancelled during its grading stages or during a retry, whose answer set is whole and whose next finalisation recomputes an honest status over all of it. A `TotalQuestionCount` of zero was never recorded and counts as not covered. Reading, reporting, calibrating, cancelling and deleting stay available; only recomputing indices is refused. A `CompletedWithErrors` run is **not** refused, because it reached the end of its suite. In the admin UI the four reachable controls are disabled and a notice above the Rescore button explains why, so a disabled button is never unexplained. The client reads the verdict as the `isAborted` flag on the run summary and detail DTOs rather than reimplementing the test — it falls back to the status alone only for a response from a server that predates the flag. The server guard is the authority.

**Run History shows the duration and the shortfall.** A Run History card's *Duration* shows candidate answer time for a run that finished, and wall clock up to the stop for one that did not, with a visible second line *until stopped*; it falls back to the two timestamps when neither figure was recorded, and the *Duration, shortest first* order sorts by what it displays. In the card's kicker, after the status badge and the degraded-answer count, **any** terminal run that answered fewer questions than its suite holds carries an `answered / total` badge — which is what separates an index of 74 over 16 of 18 questions from 74 over 18. The other qualifiers are visible lines as well, never a hover-only `*`: *advisory timing* under the Speed Index, *pricing incomplete* under the cost, and *{n} of {total} failed at the provider* under an index that was not computed.

**The run detail dialog carries both figures, as two cards.** *Answer Duration* is the time the candidate spent producing answers; *Elapsed Wall Time* is start to finish with grading included. They are the same pair the report prints as **Total Candidate Answer Time** and **Total Elapsed Wall Time**, and the gap between them is the grading pipeline — on run 24, 12m 45s of answering inside a 23m 39s run. Neither card falls back to the other: a figure labelled as answer time shows answer time or a dash, because substituting the wall clock under that label would report a different measurement as though it were the labelled one. The wall-clock card *does* fall back to the two timestamps, which is the same measurement by another route rather than a different one — a run interrupted by a restart records no wall clock of its own.

**The report states what it does not have.** `### Harness Cost` fires on candidate spend as well as grading-role spend, so a run that stopped before any grading still reports what it cost; an **Answer Rate** line sits under Answered Questions. A provenance line claims a run predates a harness version only when the run's own `HarnessVersion` parses and is genuinely lower — an unknown version is not evidence of age, and a missing figure on a current run has a current cause. The band distribution is labelled as being over **answers**, which is what it counts.

**The provider's finish reason is persisted.** `BenchmarkRunAnswer.ProviderFinishReason` holds the provider's own verbatim reason for ending the response — Anthropic `stop_reason`, OpenAI `incomplete_details.reason` or status, Google `finishReason` — unmapped. It is distinct from `TerminationReason`, which describes what the harness loop did. The pair is what separates an empty answer the model produced from one a transport defect destroyed, and therefore what the harness scores 0 from scoring method 10 on. Null means "not recorded" and never "stopped normally". The three providers emit it as a `finish_reason` `ChatEvent`, which `AgentLoopRunner` consumes without yielding onward; truncation detection now prefers this typed value and keeps the older debug-text match only as a fallback for a provider that does not emit it.

**A moved instrument and a changed option are different things.** The Run History instrument badge, the last part of a card's kicker, compares a run's three hashes against the next older completed run of the same suite. `CandidateSystemPromptSha256` covers the prompt *as built*, so a run option that changes the prompt text — `verboseMode` is the usual one — moves the hash without the instrument having moved. The badge therefore consults `CandidatePromptOptionsJson` first: differing options are reported as `OPTIONS CHANGED` naming the keys that differ, and only runs whose options match can say anything about whether the instrument held still. Runs 24 and 25 of 2026-09-08 are the worked example — the two candidate hashes differ by 92 characters and by exactly one option, 25 minutes apart, on unchanged code, and `INSTRUMENT CHANGED` fired twice while the instrument never moved.

---

## 2. BARS Rating Scales & Score Mapping

Levels are scored on a 7-point scale mapped non-linearly to 100 points:

| Level | Score | Anchor Definition |
|---|---|---|
| **0** | `1` | Completely incorrect, nonsensical, irrelevant, or fabricated. |
| **1** | `15` | Major inaccuracies with isolated correct fragments; misleading. |
| **2** | `35` | Partially correct but significant errors or critical omissions. |
| **3** | `55` | Mostly sound; several minor defects of the dimension's kind. |
| **4** | `72` | Sound, with minor defects that would not mislead a player or leave the question unanswered. |
| **5** | `87` | Strong, with at most one trivial defect of the dimension's kind. |
| **6** | `100` | No defect of the dimension's kind. |

The table gives the shape of the scale only. The per-dimension anchors the assessor actually grades
by — and the scope rules beside them — are in `BenchmarkAssessmentPrompt.BuildPerQuestionPreamble`,
which is authoritative wherever the two differ.

### Speed Scoring Profiles
Response speed is graded relative to a target latency and decay factor using:
$$\text{Speed} = \text{clamp}\left(100 - k \cdot \log_2\left(\frac{\text{ModelTime}}{Target(q)}\right), 1, 100\right)$$

where $\text{ModelTime}$ is the turn duration with harness tool I/O removed, and $Target(q)$ scales with assessed difficulty. Note it is **not** `DurationMs`: on a tool-heavy question the two differ by the whole tool time.

Overseer supports configuring scoring profiles to accommodate different agent architectures:
1. **Standard Intelligence Index** (Default / Interactive Agent Profile):
   - **Target Latency (`SpeedTargetMs`):** 2,000 ms (2 s)
   - **Decay Factor (`SpeedDecayK`):** 12.0
   - **Max Parallel Questions:** 1 (Sequential, strict timing)
   - **Intended Use:** Standard conversational models and interactive agents where rapid turn completion is desired. At assessed difficulty 0 a 2-second response yields 100 points, decaying to 88 at 4 s, 76 at 8 s, 64 at 16 s and 52 at 32 s; difficulty raises the target proportionally, so a difficulty-50 question is scored against 3 s rather than 2 s. The target is model time with tool I/O already removed, which is why two seconds is a reachable figure for an agentic turn.

> These two constants are pinned by the invariants documented on `BenchmarkScoringConstants`, and `BenchmarkScoringTests` fails the build if they are changed without re-deriving the per-band timeout margins. **This section previously documented 5,000 ms / k = 25.0, and then 15,000 ms / k = 20.0.** The first pair floored at ≈ 78 s and tied slow answers together; the second saturated at the ceiling instead — run 48 scored 100 on 18 of 18 — and was replaced in the runs 47–48 round once the speed constants left the quality comparability signature (harness 28). **15,000 ms / k = 20.0 is what reproduces the published scores of every run up to 48**; a run scored before the recalibration keeps its old-scale Speed Index until an administrator uses the per-run **Rescore** action on it.
2. **Reasoning Agent Profile** (Deep Thinker Profile):
   - **Target Latency (`SpeedTargetMs`):** 30,000 ms (30 s)
   - **Decay Factor (`SpeedDecayK`):** 15.0
   - **Max Parallel Questions:** 1 (Sequential)
   - **Intended Use:** Heavy thinking models (e.g., Claude 3.7 Sonnet with extended thinking, OpenAI o-series) performing multi-step tool iterations, multi-file inspection, and extended reasoning traces. A 30-second response yields 100 points, decaying smoothly to 85 at 60s and 70 at 120s. Administrators can create this profile in the Scoring Profiles UI or API.

### Harness Version 2 & Scoring Method Version 3 Updates
With Harness Version 2 and Scoring Method Version 3:
- **Per-Question Tool Budget** *(historical — superseded by the four banded caps in Harness Version 5 below; `Benchmark:MaxToolCallsPerQuestion` no longer exists)*: Candidate models have a dedicated tool execution budget of **25 calls per question** (configured via `Benchmark:MaxToolCallsPerQuestion`, default: 25). The budget scope is uniquely keyed per question (`bench_{runId}_q{orderIndex}`) with a 1-hour cache expiration. Once exhausted, subsequent tool calls in that question are rejected with an explanatory error (`BudgetExhausted = true`), preventing runaway loops while allowing the model to summarize its findings.
- **Unbiased Assessor Prompts**: Turn duration has been completely removed from per-question assessor prompts (`BuildPerQuestionPrompt`) to eliminate evaluator bias against thorough reasoning models.
- **Harness Context Block**: Assessors receive a structured `Harness Context` detailing available tools, completed tool call count, and whether the tool budget was exhausted.
- **Harness Artifact & Tool Unavailability Guidance**: Assessor instructions explicitly direct the evaluator not to dock scores when harness-imposed tool unavailability prevents information retrieval, and to treat raw tool call JSON, control tokens, and repetition as transport artifacts rather than model authoring flaws.
- **Degradation Detection & Run Integrity**: Identifies degraded answers (`EmptyAnswer = 5`, or flags for harness artifacts, truncation, or tool starvation). Answers marked as `EmptyAnswer` are excluded from score indices. Runs containing any degraded or tool-starved answers were marked with status `CompletedWithErrors` — see the Harness Version 4 section below, which narrowed this.
- **Raw Quality Index & Assessed Difficulty Bucketing**: Markdown reports display both the canonical difficulty-weighted Intelligence Index and the Raw Quality Index (showing critical error cap impact). The Difficulty Breakdown buckets results by `AssessedDifficulty` (Simple: 1–33, Intermediate: 34–66, Advanced: 67–100) alongside authored band distributions and non-monotonicity notices. All floating-point numbers format strictly under `CultureInfo.InvariantCulture`.

### Harness Version 4 & Scoring Method Version 5 Updates

Prompted by the 2026-09-03 GPT-5.6 Luna run, which was reported as `CompletedWithErrors` while its own diagnostics said `failed 0` and `ERRORS: none`.

- **Four integrity classes, not three.** `BenchmarkAnswerIntegrity` gains `Recovered`: the provider leaked transport artifacts, the scrubber removed them, and the answer beneath was graded normally. Every answer falls in exactly one of Clean / TransportDefect / Recovered / HarnessLimit, and the four sum to the question count. `TransportDefect` now means unrecoverable only — `Empty` or `Truncated`. A run whose worst event is a recovery or a configured cap is `CompletedWithLimits`, not `CompletedWithErrors`. Historical runs keep their stored status until re-scored.
- **Executed, blocked, budget.** `ToolCallCount` counts *attempted* calls, including the ones the budget refused, so reports printed impossible lines such as "27 of 25 calls used". Reports now separate the three figures.
- **Real provenance.** The report's Overseer version comes from the running assembly instead of a hard-coded `1.0.0`, and the harness version is a code constant (`BenchmarkAssessmentPrompt.HarnessVersion`) rather than a configuration key an operator can edit without changing the harness.
- **Critical error requires a quoted claim (v5).** An omission can never be a critical error — that is what COMPLETENESS grades. The assessor must return `criticalErrorQuote`, copied verbatim from the graded answer; `BenchmarkAssessmentParser` demotes an unverifiable claim to `criticalError = false` and records why in the comment. Scores are **not** comparable with v4.
- **Deduction evidence.** Assessors state, per dimension, which rubric point a deduction rests on — or that it rests on their own knowledge instead. Stored in `AssessmentEvidenceJson` and shown in the report and the run detail.
- **Second opinion.** A run may name a **second opinion assessor**, selected in the start dialog like every other model and recorded on the run (`BenchmarkRun.SecondOpinionAssessorModelConfigurationId` plus its settings snapshot, `SecondOpinionAssessorModelSnapshotId` — see **Model Configuration Snapshots**). It is optional and off by default; when none is selected, no answer is re-graded. There is deliberately **no fallback to the run's own assessor** — a model checking its own verdict produces agreement, not a second reading. The trigger is a critical error, or a quality score below the scoring profile's `SecondOpinionQualityThreshold` (default 50; `0` disables the score trigger and leaves second opinions to critical errors alone). Both verdicts are kept. The **first stays authoritative for scoring**; a material disagreement — more than 15 quality points, or a split on `criticalError` — sets `SecondOpinionDisagreed` and surfaces as a `DISPUTED` badge and a Disputed Assessments report section, for a human to settle with the existing re-assess action.

  Neither the model nor the threshold is a configuration key. A `SystemAiApiConfiguration` id is a database identity that means nothing in a settings file and cannot be picked by an administrator; the threshold sits on the scoring profile so it is snapshotted into the run and a report can say what produced its second verdicts.
- **Assessor cost.** Per-answer `AssessmentInputTokens`, `AssessmentOutputTokens` and `AssessmentDurationMs`, aggregated onto the run, and reported in a Harness Cost block. The candidate token totals stay the candidate's alone.
- **Report clarity.** Time-to-first-token percentiles; "Question Parallelism" and "Parallel Tool Calls" as distinct names for two distinct mechanisms; and a note that Speed Index comparisons are meaningful only between runs at the same thinking level.
- **One artifact vocabulary.** `TransportArtifactRules` holds the payload-detection rules that `ReasoningTextSanitizer` (live streaming) and `BenchmarkArtifactScrubber` (benchmark grading) both apply. The streaming sanitizer previously knew only `{"tool_uses": …}`, which is why five of eighteen answers reached the benchmark carrying payloads it had let through — and why chat users saw the same leaks, with nothing downstream to scrub them.

### Harness Version 5 Updates

Prompted by a second defect the 2026-09-03 GPT-5.6 Luna run exposed: the report asserted that reasoning narration was removed before grading, but five graded answers still carried it, and the assessor docked conciseness and readability for prose the report claimed did not exist. `ScoringMethodVersion` does not move for this harness version — no scoring formula changed.

- **Pre-tool visible text is always moved to the thought channel.** A model that emits a visible preamble before a tool call had that preamble graded as answer prose whenever a reasoning summary followed it: the thought-div writer recorded where a visible span started but discarded that offset once a reasoning summary arrived, so the preamble was never wrapped in a thought `<div>` and fell straight into the graded answer. The writer now records **every** visible span of an iteration and wraps each one, regardless of what follows it.
- **The benchmark scrubber's narration rules widened**, as a second line of defence for providers that do not separate the channels cleanly: whitespace-only lines are normalised before paragraph splitting (so a blank line padded with spaces no longer defeats the paragraph boundary the narration strip relies on); a leading orphan backtick run is stripped; the narration-stripping pass now iterates, bounded at 10 passes, instead of running once; the signature vocabulary that identifies narration is wider; and narration butted directly against the answer with no separating blank line is removed sentence-by-sentence, guarded so the strip can never empty an answer outright.
- **Four banded per-question caps, replacing four flat keys.** Every cap that used to be one number for the whole suite is now one number per difficulty band:

  | Band | `ToolCallBudget` | `ToolIterations` | `TotalModelCalls` | `QuestionTimeoutSeconds` |
  |---|---:|---:|---:|---:|
  | Simple | 25 | 12 | 16 | 420 |
  | Intermediate | 35 | 16 | 22 | 600 |
  | Advanced | 45 | 22 | 28 | 720 |

  What each cap actually limits:
  - **`ToolCallBudget`** — total tool calls for the question. This is the graceful-stop budget the report already explains (`FormatToolBudgetLine`): once reached, further calls are refused with an explanatory error rather than the question failing outright.
  - **`ToolIterations`** — sequential tool *rounds*, where one round is one model call plus the batch of tool calls it emitted. It bounds investigation *depth*, not *width*: a model that batches 3 calls per round spends 3× the tool call budget for every iteration it takes, so a wide-batching model exhausts `ToolCallBudget` in far fewer iterations than a model that calls one tool at a time.
  - **`TotalModelCalls`** — total provider requests for the question, tool-triggered and otherwise. This is a runaway-loop safety net and must never be the cap that actually binds first; if it does, one of the other three is misconfigured for that band.
  - **`QuestionTimeoutSeconds`** — wall-clock ceiling for the whole question, independent of the three call-count caps above.

  Sizing rule of thumb: `ToolIterations` ≈ half of `ToolCallBudget`, and `TotalModelCalls` = `ToolIterations` + 4 to 6 (room for the answer-composing calls that don't call a tool).

  Configuration keys are `Benchmark:ToolCallBudget:{Band}`, `Benchmark:ToolIterations:{Band}`, `Benchmark:TotalModelCalls:{Band}` and `Benchmark:QuestionTimeoutSeconds:{Band}` (`{Band}` is `Simple`, `Intermediate`, or `Advanced`). The old flat keys — `Benchmark:MaxToolCallsPerQuestion`, `Benchmark:MaxToolIterations`, `Benchmark:MaxTotalModelCalls`, `Benchmark:PerQuestionTimeoutSeconds` — are **removed**, so there is exactly one place to set each cap rather than a flat default and a banded override that could disagree.
- **The timeout is coupled to the speed floor.** The speed score reaches its floor of 1 point at $\text{ModelTime} / Target(q) = 2^{99/12} \approx 304.4$, where $Target(q) = \text{SpeedTargetMs} \cdot (1 + \text{Difficulty}(q)/100)$. Inside a band, the binding case is always its **lowest** difficulty: a lower difficulty means a smaller $Target(q)$, which means the floor is reached at a smaller `ModelTime` — the floor arrives earliest for the easiest question in the band. At the Simple band's floor difficulty (1) the floor sits at ≈615 s; Intermediate (36) at ≈828 s; Advanced (71) at ≈1,041 s. Each band's `QuestionTimeoutSeconds` sits below its own floor with 195–321 s of margin, which is why the timeout is banded rather than raised to one flat value: a flat 720 s — the value an Advanced question needs in order to spend 45 tool calls over 22 rounds — would let a Simple question run some 105 s *past* its own 615 s floor without timing out, so every Simple answer slower than 615 s would score 1 and be indistinguishable from every other slow Simple answer. That is exactly the flattening the speed constants were pinned to avoid.
- **Report changes.** Answer headings are demoted (`BenchmarkReportBuilder.DemoteAnswerHeadings`) so a model's own `##`/`###` heading can never land at or above the report's own outline level; the advisory sentence for reasoning narration now distinguishes narration that was actually removed from narration that was merely detected (using `ScrubbedArtifactText` non-empty as the per-answer signal, since `NarrationBlockCount` is not a persisted column); the scrub counter reports transport payloads and reasoning narration as two separate figures instead of one that hid the narration count entirely; and a **Critical Errors** headline is printed under Results Summary — with the affected question numbers — whenever at least one answer was critical-error capped, omitted entirely when none was.

### Harness Version 6 Updates

Prompted by a review of the 2026-09-03 GPT-5.6 Luna run's report, diagnostics, and admin-UI screens. `ScoringMethodVersion` stays at **5** — no scoring formula changed — but `BenchmarkAssessmentPrompt.HarnessVersion` moves to **6**, because what a model is graded on changed for narration-carrying answers. Runs before and after are not comparable on those answers.

- **The narration strip no longer stops at the first paragraph it does not recognise.** Harness version 5 claimed to remove reasoning narration before grading, and the report said so; two answers of the reference run nevertheless reached the assessor with narration intact and were docked for it, one losing 32 points on both conciseness and readability for "transport/preamble filler". The cause was structural: `BenchmarkArtifactScrubber` stripped narration only as a *prefix* and `break`ed at the first non-matching paragraph, so anything unrecognised at the front shielded every narration paragraph behind it. Q3 was shielded by a bare decoding artifact (`tsotlhe`); Q5 by `I found the relevant implementation…`, an opener the signature regex did not cover. Three changes:
  - The strip now steps over up to **2** consecutive unrecognised leading paragraphs (`MaxNarrationShieldParagraphs`) and puts them back in front of whatever survives. A paragraph is only stepped over when it is shorter than `MaxShieldParagraphChars` and carries no Markdown block structure — otherwise the rule could reach into an answer's own body, where "Let me look at this another way" is ordinary prose.
  - A leading paragraph that is a single bare word — letters only, no punctuation, no Markdown, no digits, at most `MaxOrphanTokenChars` — is removed as a decoding artifact (`StripLeadingOrphanToken`). Punctuation, emphasis markers, or a digit disqualify it, so an authored `**Yes.**` is untouched.
  - `NarrationSignatureRegex` covers `I found the`, `I located the`, and `I confirmed the` alongside the existing `I have the` / `I need the`.
- **The removal count is persisted.** `BenchmarkRunAnswer.NarrationBlockCount` (nullable `int`, migration `AddBenchmarkNarrationBlockCount`) records how many narration blocks the scrubber actually removed. The report previously inferred removal from `ScrubbedArtifactText` being non-empty — also true when only a leaked *payload* was removed — which is why it asserted a removal that had not happened. **Null means "not recorded", never zero**: runs before this version fall back to the old proxy and the report says the figure is inferred rather than measured.
- **The speed score is annotated with the numbers it was computed from.** The per-question line printed `DurationMs` beside a score computed from `ModelTimeMs` against `Target(q)`. It now prints model time and the effective target.
- **Budget pressure and grounding.** A question that stops one call short of its budget is not "exhausted" and was flagged nowhere, though it may have been cut off mid-investigation: the reference run's Q7 spent 34 of 35 and Q2 23 of 25. The Tool Usage Profile now names any question at or above 90% of its band budget, and separately names Advanced-band questions answered with one tool call or fewer — a signal about the *suite* rather than the model, since such a question is no longer testing source retrieval.
- **Cache creation tokens read `n/a` when the provider does not report them.** OpenAI reports cache reads only, and a literal `0` beside four million cache reads reads as a cache that never warmed.
- **Profile fit.** When the candidate ran at thinking level `high` or `max` against a profile whose `SpeedTargetMs` is below 30,000 ms, the Comparability block says the Speed Index is advisory for that run, and the run start dialog says so before the run. Advisory only: no gate, no scoring effect.
- **The non-monotonicity note names the cause when it is known.** When every critical-error-capped question falls in one assessed band, that band's average is depressed by the cap rather than by difficulty, and the report says which band and which questions instead of offering the generic explanation.
- **A forgone second opinion is quantified.** When no second opinion assessor was selected, the report states how many answers *would* have been re-graded, split by trigger. The reference run produced two critical errors with no second opinion selected — exactly the trigger the feature exists for — and nothing connected the two facts.
- **Critical errors are surfaced in the admin UI.** The run-detail Run Integrity Notice now names the critical-error count and the affected question numbers, and fires even when a critical error is a run's only problem. Previously the screen showed five score tiles and the sentence "2 answer(s) carry advisory flags", with the two critical errors visible only by scrolling into the per-question list. The advisory-flag line names its questions too, and the client-side diagnostics capture labels the holistic score `holistic:` rather than `final:`.

### Harness Version 7 Updates

Prompted by the same 2026-09-03 GPT-5.6 Luna run (run 7), after a second reading of its per-question
verdicts. **`BenchmarkAssessmentPrompt.HarnessVersion` moves to 7 and `ScoringMethodVersion` to 6** —
this bump *is* a scoring change: an answer containing a claim the assessor cannot adjudicate against the
rubric no longer loses Accuracy for it. **Runs 1–7 and everything after are not comparable on any answer
carrying an out-of-rubric claim.**

What run 7 showed, in its own numbers:

- **Q1** scored 60. Its rubric named an explicit critical-error condition ("Invents racial intrinsics …
  that are not in the list above"), the answer invented two, and `criticalError` still came back `false`
  — so no cap applied. What *did* apply was an Accuracy deduction whose stated evidence was that the
  claims could not be verified against the rubric. The rubric was a *partial* list; "not in the rubric"
  and "false" are different findings, and only one of them is the assessor's to make.
- **Q10** scored 60 with a verdict reading "hallucinates 'adamantium', mischaracterizes gemstone armor,
  and omits bronze" — beside `criticalError: false`. The run-level synthesis then made that same
  hallucination the headline finding of the whole run, contradicting the per-question verdict that
  actually scored.
- The report's Intelligence Index read **94** against an unweighted mean of **92**: the two weakest
  answers were also two of the easiest questions, so difficulty weighting lifted the headline *because*
  the model failed easy questions. Nothing in the report said so.

The changes:

- **Unverified claims are recorded, not deducted for.** CRITICAL INSTRUCTION 8 tells the assessor that a
  rubric is a floor rather than an exhaustive fact base: a claim it can neither confirm nor refute goes
  into a new `unverifiedClaims` array and must not reduce Accuracy. The ACCURACY level-3 anchor no longer
  reads "slight hallucinations", which invited exactly the conflation. `BenchmarkRunAnswer.UnverifiedClaimCount`
  and `UnverifiedClaimsJson` persist the result, and each claim is **quote-verified against the graded
  answer** before it is stored — a claim the assessor paraphrased rather than quoted is dropped, because
  a claim that cannot be located cannot be reviewed.
  **`UnverifiedClaimCount` is nullable: null means "the assessor was never asked", zero means "asked and
  found none".**
- **Contested verdicts are detected and flagged.** `BenchmarkVerdictConsistency` matches fabrication
  vocabulary (`hallucinat`, `fabricat`, `invent` — with a negative lookahead for `inventory`, which
  appears throughout a roguelike benchmark, `non-existent`, `no such`, `made up`) against the assessor's
  own comment and evidence. A hit alongside `criticalError: false` sets
  `BenchmarkAnswerFlags.ContestedVerdict` (32). **Nothing about a score changes**: forcing the cap
  mechanically would be worse than leaving it, because a false 25-point cap costs far more than a missed
  advisory. The flag joins the *advisory* set in `BenchmarkRunFinalizer` and deliberately **not**
  `TransportDefectFlags` — putting it there would flip healthy runs to `CompletedWithErrors`, the exact
  regression harness version 4 was written to undo.
- **Four second-opinion modes.** `BenchmarkSecondOpinionMode` on the scoring profile, overridable per run
  from the start dialog, and snapshotted onto the run as `SecondOpinionModeUsed`:

  | Mode | Coverage | Execution stages |
  |---|---|---|
  | `Off` (0) | Nothing. Equivalent to selecting no second-opinion assessor | 2 |
  | `Flagged` (1) | Per-answer triggers only | 2 |
  | `FlaggedAndOutliers` (2) | Triggers, plus a post-scoring sweep for answers far below the run's own median | **3** |
  | `All` (3) | Every answer graded twice | 2 |

  `FlaggedAndOutliers` is the **only** mode with a third stage: the sweep needs the run's median, so it
  cannot run per-answer. It is capped at four sweep re-grades per run.
- **Four per-answer triggers**, evaluated as a first-match cascade so the counts partition the answers:
  a critical error; a **contested verdict**; **unverifiable claims alongside a docked accuracy level**
  (the Q1 shape — either alone is unremarkable, but together they suggest the deduction rested on the
  thing scoring method 6 forbids deducting for); and a quality score below the profile's threshold.
  Run 7 produced none of the two that existed at the time, which is why configuring a second-opinion
  assessor would not by itself have produced a single second verdict.
- **Grader agreement is measured and always reported with its coverage.**
  `SecondOpinionGradedAnswerCount` and `SecondOpinionMeanAbsDelta` on the run; a **disagreement** is a
  gap above **15 quality points** — roughly one BARS level on the dominant dimension — or a split on
  `criticalError`. The coverage fraction travels with the figure everywhere it appears, because the two
  are not separable: under the trigger-based modes the disagreement rate is conditioned on the first
  assessor's own uncertainty and says nothing about the instrument, while the same number over every
  answer is an inter-rater agreement rate. Only `All` produces the latter. Manual trial verdicts are
  excluded from the aggregates.
- **The unweighted quality mean is computed, stored and shown.** `BenchmarkRun.UnweightedQualityIndex`
  (nullable; null for runs before this version). The report prints it under the Intelligence Index
  whenever the two differ by a point or more, with the delta the weighting produced, and the admin
  results screen shows a matching tile. Neither number replaces the other — they answer different
  questions, and the gap between them is invisible from either alone.
- **Re-assessment provenance.** An applied re-assess now records `PreviousQualityScore`,
  `ReassessedAtUtc`, the re-assessing model (`ReassessedByModelSnapshotId`) and increments `ReassessmentCount`; a second
  re-assess leaves `PreviousQualityScore` at the *original*, so the record always says what the published
  index was before anyone touched it. `ReassessedAnswerCount` surfaces on the run, and the report says on
  the answer that moved that a published index has moved since publication.
- **Trial re-assessment.** `POST .../reassess` accepts `trial: true`, which records a prospective
  assessor's verdict in the second-opinion slot and **changes no score, level, flag or index** — the run
  row is left byte-identical, including `Status` and `CompletedAtUtc`, which the non-trial path rewrites.
  Overwriting an existing *automatic* second opinion requires `replaceExistingSecondOpinion`, because
  that verdict is run evidence and an experiment must not erase evidence by accident. Trial verdicts are
  tagged `Manual` and excluded from the agreement aggregates.
- **Calibration runs.** `BenchmarkAssessorCalibration` records one non-destructive re-grading of a
  finished run by an alternative assessor: the agreement statistics, the token cost, the duration, and
  the per-answer verdicts as JSON. **It writes no `BenchmarkRunAnswer` field at all**, and it deliberately
  never reaches the Markdown report — a calibration is an experiment about *graders*, not a property of
  the run, and printing it beside the run's own figures would invite reading a calibration verdict as a
  result. It is how a prospective assessor is compared against the one in use without spending a single
  candidate call.
- **The report explains its own aggregation.** Beyond the items above: band dispersion (`range 60–97,
  lowest Q1`) so a band average cannot hide a single outlier; a second branch of the non-monotonicity
  note that tests whether removing the depressed band's weakest answer restores the ordering, and names
  the question when it does; an Assessor Findings block; an Assessor Agreement block carrying the
  conditioning caveat under every mode but `All`; budget-constrained questions marked where they also
  scored below the run's own mean, with the configuration key to raise and re-run; a Synthesis Divergence
  entry where the run-level synthesis names a hallucination the per-question verdict declined to flag;
  the second-opinion trigger named per answer; and an assessor-pairing disclosure in the Comparability
  block.
- **Turn duration leaves the synthesis prompt.** It was removed from the per-question prompt in harness
  version 2 precisely to stop the assessor penalising deliberation; leaving it in the prompt that
  produces the Holistic Assessor Score reintroduced the same bias at run level. The synthesis now
  receives each verdict's accuracy and completeness evidence and its unverified-claim count instead.
- **Two admin-UI advisories that did not exist.** The results screen marks the Speed Index advisory for a
  deliberating candidate on an interactive-latency profile — read from the *run's own* profile snapshot,
  server-side — where previously it marked only the concurrency case, and run 7 showed a bare
  `SPEED INDEX 67 / 100`. And the start dialog warns when the assessor and the second opinion share a
  provider, and when the selected assessor differs from the one that graded the suite's last completed
  run.
- **The diagnostics capture can now explain a score.** It prints all three model roles, the scoring
  constants the run was actually scored with, an `--- INTEGRITY ---` block mirroring the report's
  four-class accounting plus the advisory and agreement figures, and per-question `band`, `assessedDiff`,
  `levels`, `critical`, `tools`, `narration`, `unverified`, `secondOpinion` and `reassessed` fields.
  Every one of those was already on the DTO. `computed:` — the superseded `ComputedScore` column that
  current runs never write — is printed only where a historical run actually has it, instead of reading
  `n/a` on every capture.
- **Report timestamps are culture-invariant.** `{run.StartedAtUtc:yyyy-MM-dd HH:mm:ss}` uses the
  *culture's* time separator for `:`, so on a `fi-FI` machine — which is what these run on — every
  generated report read `19.32.00`. A report is compared across machines; its timestamps have to look
  the same on all of them.

### Harness Version 9 & Scoring Method Version 7 Updates

Prompted by the 2026-09-03 GPT-5.6 Luna run where Q1 was docked to Accuracy 4/6 (losing 28 points on the 55%-weight dimension) with `accuracyEvidence: "Matches rubric."` — a string the prompt offered as the full-level form — and Q5 exhibited the same shape at 5/6. A deduction whose stated basis names no defect is unreviewable: neither a human operator nor the harness can discern whether the awarded level or the evidence string was the error.

- **`ScoringMethodVersion` moves to 7**: A no-fault evidence string such as "Matches rubric" may accompany **level 6 only**. If an assessor awards any level below 6, the evidence string MUST specifically name what kept it below (the rubric point, the claim, or the missing element). Scores are **not comparable** with v6 on any answer graded below level 6.
- **Unevidenced deductions are detected and flagged**: `BenchmarkVerdictConsistency` checks whether deductions below level 6 carry no-fault or unevidenced strings. Violations set `BenchmarkAnswerFlags.UnevidencedDeduction` (64), routing the answer to a second reader. Advisory only; the first verdict stands and no score is altered mechanically.
- **Reporting un-triggered second opinions**: When a second-opinion assessor is configured on a run but no answer meets an activation trigger, the report explicitly states zero coverage instead of remaining silent.
- **Complete advisory-flag breakdown**: The report itemizes the complete set of advisory flags rather than truncating to a subset.
- **Claim verifier role introduced**: Factual claims the assessor could neither confirm nor refute can now be checked against the GnollHack C source code and NetHack/GnollHack wiki by a third model role equipped with read-only exploration tools. Claim verification runs as an advisory post-grading phase and does not alter scores.

### Harness Version 10 Updates

Prompted by grader behavior where assessors continued to penalize answers for unverified claims despite the prohibition introduced in harness 7, grounding accuracy deductions in the fact that a claim could not be verified against the authored rubric alone.

- **Detection of unverified-grounded deductions**: `BenchmarkVerdictConsistency` detects accuracy deductions whose evidence describes unverified status or inability to confirm against the rubric, flagging them under `UnevidencedDeduction` and routing to a second opinion.
- **Claim verifier prompt optimization**: Claim verifier queries place the prompt in the user turn to optimize instruction adherence and tool engagement across diverse frontier model providers.
- **Harness stage failure visibility**: Failures occurring during intermediate harness stages (such as second opinions or claim verifications) are clearly surfaced in the Markdown report and UI Run Integrity Notice rather than failing silently.
- **Live mid-run progress updates**: Progress statistics update dynamically throughout execution.

### Harness Version 11 Updates

Prompted by the 2026-09-04 GPT-5.6 Luna run (run 10), which exposed critical grader fidelity and instrumentation gaps (findings F1–F8):

- **ACCURACY Omission Deduction Prohibition and Pure Detector (F1)**:
  Assessors docked the ACCURACY dimension for omitted content (such as missing racial attribute maxima or unmentioned item materials), double-penalizing the omission on both ACCURACY (55% weight) and COMPLETENESS (25% weight). The prompt (§6) now explicitly instructs: *"An omission MUST NOT reduce ACCURACY — that is what COMPLETENESS grades. Deduct from ACCURACY only for statements the answer actually makes that are false."*
  Complementing this rule, `BenchmarkVerdictConsistency.IsOmissionGroundedAccuracyDeduction` matches omission vocabulary in `accuracyEvidence` without corresponding falsehood terms, setting `BenchmarkAnswerFlags.OmissionAsAccuracy` (256). This flag joins the advisory set and routes the answer to a second reader.
- **Blind Second Opinions Eliminating Anchoring Bias (F2)**:
  Previously, `BuildSecondOpinionPrompt` revealed the first assessor's quality score, critical error flag, and qualitative comments, preceded by the biasing statement *"its verdict was severe enough that the harness asked for an independent second reading"*. This rendered `SecondOpinionMeanAbsDelta` an anchoring residual rather than an independent inter-rater metric.
  Harness 11 introduces **Blind Second Opinions** (`SecondOpinionBlind` on scoring profiles, default `true`; snapshotted on runs as `SecondOpinionBlindUsed`). In blind mode, the second assessor evaluates the answer without seeing the first assessor's scores, deductions, or comments. The prompt uses neutral trigger framing across all triggers. Agreement metrics from blind runs are **not comparable** to earlier anchored runs.
- **Prioritized Claim Verification and Trigger Cascade Integration (F3)**:
  Claim verification now executes per-answer *before* the second-opinion trigger cascade rather than at run completion.
  - New trigger: `RefutedClaim` routes an answer to a second opinion if a factual claim was refuted by the verifier.
  - New trigger: `OmissionAsAccuracy` routes answers with flagged omission-grounded accuracy deductions.
  - The `UnverifiedClaims` trigger now fires only if claims were actually refuted or indeterminate; an answer whose unverified claims were all confirmed true by the verifier no longer triggers an unnecessary second opinion.
  - Verified claim records are provided as factual context to the second reader.
- **Scope-Aware Tool Budget and Early Warning Notice (F4)**:
  Candidate models hitting tool limits were previously met with an inaccurate `"Maximum tool calls per session exceeded"` message. The refusal message is now scoped to the benchmark question: `"Tool call budget for this question is exhausted ({limit} calls). No further tool calls will run — answer now with what you have."`
  Additionally, `AgentLoopRunner` appends a proactive budget warning (`[Tool budget: N of M calls remaining for this question.]`) to tool results when remaining calls fall to $\le \max(3, 20\%)$ (emitted at most once per iteration). Blocked tool attempts are persisted as `BenchmarkRunAnswer.ToolCallsBlocked`.
- **Three Distinct Budget States (F5)**:
  Reports and analytics now distinguish between three budget conditions:
  1. **Pressured**: Answer used $\ge 90\%$ and $< 100\%$ of its allocated budget.
  2. **Budget Saturated**: Answer used exactly 100% of its budget with 0 calls refused (spent all available calls without hitting the blocking limit).
  3. **Budget Exhausted**: Answer attempted calls beyond the cap, displaying the exact number of refused calls.
- **Intelligence Index Standard Error and 95% Confidence Interval (F6)**:
  To distinguish meaningful model differences from finite item-sampling noise, the difficulty-weighted Intelligence Index now computes its standard error:
  $$\text{SE} = \frac{\sqrt{\sum w_i^2 (q_i - \hat{I})^2 \cdot \frac{n}{n-1}}}{\sum w_i}$$
  Reports, admin UI score tiles, and DTOs report $\hat{I} \pm 1.96 \cdot \text{SE}$ (95% CI).
- **Disputed Verdicts Connected to Claim Verification (F7)**:
  In the Disputed Assessments report section and the admin UI Run Integrity Notice, disputed answers display the outcome of any claim verification conducted for those questions (supported, refuted, indeterminate counts).

### Harness Version 12 Updates

Prompted by the 2026-09-04 GPT-5.6 Luna benchmark run (run 11), which revealed eight harness grader defects (**F1–F8**) and six gaps in what the benchmark feeds back to the production chat agent (**T1–T6**):

- **Blind Second Opinion Backfill Migration (F1)**:
  Although Harness 11 introduced blind second opinions, the original migration set `defaultValue: false` and performed no data backfill, leaving existing default scoring profiles anchored (causing run 11 to still run anchored). Harness 12 adds migration `AddBenchmarkAgreementDirection` which explicitly backfills `SecondOpinionBlind = 1 WHERE IsDefault = 1`.
- **Claim Verification Raw Text Capture, Bounded JSON Re-ask, and Retry Endpoint (F2)**:
  When a claim verifier produces unparseable output, the raw text is preserved in `BenchmarkRunAnswer.ClaimVerificationRawText` and surfaced in diagnostics and answer details. If JSON extraction fails, the parser issues a bounded one-turn follow-up requesting only JSON before flagging failure. A dedicated recovery endpoint (`POST /api/admin/benchmark/runs/{id}/retry-claim-verification`) allows retrying failed claim verifications without regrading the entire run.
- **Shared Robust BenchmarkJsonExtractor (F3)**:
  A shared `BenchmarkJsonExtractor` utility replaces fragmented and brittle JSON parsers across candidate answers, per-question assessments, final synthesis, and claim verification using a deterministic 4-stage bounded search (direct parse, markdown fenced code blocks, brace-matching scanner, and trimmed object boundary detection).
- **Substitution Regex Guard in Verdict Consistency (F4)**:
  `BenchmarkVerdictConsistency.IsOmissionGroundedAccuracyDeduction` was augmented with a substitution regex guard (`\binstead\s+of\b`, `\brather\s+than\b`, `\bin\s+place\s+of\b`, `\bnot\s+X\s+but\s+Y\b`) to prevent false-positive `OmissionAsAccuracy` flags when an assessor notes that the candidate stated one thing instead of the correct fact (which is a genuine accuracy finding, not an omission).
- **Assessor Agreement Signed Delta and Critical-Error Splits (F5)**:
  The direction of grader disagreement is now tracked alongside absolute magnitude. `BenchmarkRun.SecondOpinionMeanSignedDelta` records whether the second assessor was systematically harsher (negative) or more lenient (positive) than the primary grader. The Run Integrity Notice and report highlight critical-error splits (questions where one grader called a critical error and the other did not).
- **Synthesis Awareness of Refuted Claims and Second Opinions (F6)**:
  `BenchmarkAssessmentPrompt.BuildFinalSynthesisPrompt` now feeds refuted claim citations and second-opinion scores into the holistic synthesis prompt with a strict instruction: a run containing refuted claims or critical-error splits must NOT be described as free of factual errors in the synthesis prose.
- **Report §5 Formatting Repairs (F7)**:
  Repaired three formatting issues in §5 of the benchmark report: omission question lists now render properly, disputed assessment tables align correctly, and unverified claim counts format consistently.
- **Same-Model Assessor Advisory (F8)**:
  When the second-opinion assessor and claim verifier share the same model configuration, an advisory callout is rendered noting that independent validation is compromised by shared model biases.
- **Candidate System Prompt Configuration Snapshot (T1)**:
  The candidate answers under the production chat prompt (`ChatService.BuildSystemPrompt`). `BenchmarkCandidatePromptOptions` snapshots the exact prompt arguments (`verboseMode`, `hasGameSnapshot`, `spoilerFree`, etc.) into `BenchmarkRun.CandidatePromptOptionsJson`, displayed in the report manifest (*Chat Prompt Under Test*) and UI diagnostics.
- **Response Style Control in Start Dialog (T2)**:
  The benchmark start dialog now features a **Response Style (candidate prompt)** selector (Concise vs. Detailed). Selecting Detailed sets `verboseMode: true`, allowing operators to determine whether a Completeness deficit is caused by the model or the concise prompt instruction.
- **Tool Routing Analysis (T3)**:
  `BenchmarkChatTransfer` aggregates tool calls into five functional families (Source Code, Wiki, Structured Lookup, Knowledge Base, Other), analyzes family shares by difficulty band, computes Pearson correlation ($r$) of source tool share against latency and quality score, highlights knowledge base under-use, and includes caveats noting that tool execution order is not recorded. **This is true of every run through harness 16.** From harness 17 a run whose answers carry per-call rows can read ordering directly from them, and the report's own caveat becomes conditional on that — see **Harness Version 17 Updates**.
- **Response-Style Conflict Advisory (T4)**:
  A deterministic predicate detects when a concise-prompt candidate (`verboseMode: false`) scores Completeness as its lowest dimension with a gap $\ge 13$ points below Accuracy, printing a dedicated advisory explaining the prompt-rubric tension.
- **Knowledge Base Gaps in Suite Health (T5)**:
  Refuted factual claims across benchmark runs are aggregated by `BenchmarkRubricGapDetector` and surfaced in the Suite Health panel as candidate topics for new knowledge base articles, complete with source citations and question references.
- **Benchmark-to-Chat Transfer Framework and Project Skill (T6)**:
  Documentation and the mandatory project skill `server_benchmark_to_chat_transfer` codify the disciplined protocol for translating benchmark empirical findings into production chat system prompt and routing improvements.
- **Instrument Fingerprinting**:
  To guarantee exact reproducibility and detect drift in the evaluation instrument between benchmark runs, the harness computes and persists cryptographic hashes:
  - `CandidateSystemPromptSha256`: Lower-case hex SHA-256 of the exact candidate system prompt string.
  - `CandidateSystemPromptText`: Full prompt text persisted when `Benchmark:StoreSystemPromptText` is `true` (default), enabling exact diffs against historical runs.
  - `ToolGuidesSha256`: SHA-256 across sorted `(relative path, file SHA-256)` pairs in `Overseer/ToolGuides/`.
  - `KnowledgeBaseHeadSha`: Git HEAD commit SHA of the knowledge base repository.
  - `WikiHeadSha`: Git HEAD commit SHA of the GnollHack wiki repository (`WikiPath`). Recorded from harness 16.
  - `SourceCodeHeadSha`: Git HEAD commit SHA of the GnollHack source repository (`SourceCodePath`). Recorded from harness 16.
  Two runs represent an exact reproduction of the evaluation instrument only when `CandidateSystemPromptSha256`, `ToolGuidesSha256`, and `KnowledgeBaseHeadSha` match. `WikiHeadSha` and `SourceCodeHeadSha` are **provenance, not comparability keys** — see **Harness Version 16 Updates**.
- **Contested-Verdict Adjudication (H1)**:
  When the primary assessor and second-opinion assessor split on `CriticalError` or when an answer carries `BenchmarkAnswerFlags.ContestedVerdict`, the answer is automatically selected for claim verification (`RunClaimVerificationAsync`), even if `UnverifiedClaimCount == 0`. The verifier receives a disputed verdict prompt testing both the candidate's claims and the assessor's counter-claims against source code facts. Reports summarize `Critical Errors: {confirmed} confirmed, {contested} contested` and print a **Contested-Verdict Sensitivity** line showing the Intelligence Index if contested verdicts were upheld at the second grader's score. From harness 25 a second advisory figure, **Verification-cleared Accuracy Sensitivity**, is printed beside it; see § *Harness Version 25 Updates*.
- **Estimated Harness Cost Block (H7)**:
  Under `### Harness Cost`, token pricing is resolved with fallback precedence: run snapshot → custom override (Admin System AI Configs) → catalog default (`pricing` object in model catalog JSON). The report renders an **Estimated Cost** breakdown (candidate uncached input, cached input, cache creation, and output; primary assessor; and claim verifier, plus total cost). Cache creation tokens are costed at the model's `cacheWritePerMillion` rate when published. If participating models use different currencies, per-role costs are printed but the total is suppressed with an explanatory note. If any participating model lacks pricing, an advisory notice names the specific role(s) lacking pricing and indicates where to configure custom rates or catalog entries, ensuring no misleading partial totals are displayed. A provenance line distinguishes catalog rates (with `asOf` date) from custom overrides.
  > As of harness 15 the breakdown carries **five** peer roles — candidate, assessor, second opinion, claim verifier, synthesis — plus a Grading subtotal, not the three named above. See **Harness Version 15 Updates**.
- **Heading-Scoped Wiki Snippet Retrieval (T8)**:
  `wiki_search` returns heading-scoped excerpts (`WikiSnippetExtractor`) scored by distinct query-term frequency with 10× heading weighting, rather than concatenating whole articles. Each hit is bounded by `Tools:wiki_search:PerResultChars` (default 2,500) and includes omission markers (`[article: {filename} — {n} further section(s) omitted; use wiki_view for the full text]`) or complete markers, preventing large articles from evicting later search hits. Default result count is raised to 5 (`Tools:wiki_search:MaxResults`).

### Harness Version 13 Updates

Prompted by the 2026-09-05 GPT-5.6 Luna benchmark run (run 13), which produced five harness findings (**H1–H5**) and one suite finding about per-question resource caps (**S2**).

- **Model Calls in the Report and Diagnostics (H1)**:
  `BenchmarkRunAnswer.ModelCallCount` has been persisted since harness 11 but appeared in no artifact an analyst reads, so input-token growth could not be attributed: many small calls and a few large-context calls produce the same total and call for opposite responses. § 2 of the report now carries **Model Calls** (total, mean, and the question with the maximum) and **Input Tokens per Model Call**; § 3's per-question `Tool Budget` line carries `model calls: {n}`; and the copyable diagnostics carry `modelCalls=` on each `[Qn]` line plus a run-level model-call total under `--- TOKENS ---`.
- **Instrument Fingerprint in the Run History (H2)**:
  The three instrument hashes now travel on the run **summary** DTO, not only the detail. The run list shows the first eight hex characters of `CandidateSystemPromptSha256` per row, and badges a row **INSTRUMENT CHANGED** when its triple differs from the next older completed run of the same suite, with a tooltip naming which hash moved. Comparison is client-side over the already-loaded history; no new endpoint. This is the fact that tells an operator at a glance whether two runs form a reproduction — the rule the report already states but the list could not support.
- **One Tool-Family Classifier (H3)**:
  The tool-family counts and the zero-knowledge-base answer count are computed once on the server by `BenchmarkChatTransfer.ClassifyTool` and projected on the run detail DTO. The diagnostics builder reads them instead of its own hard-coded copy of the tool-name lists, which drifted silently every time a tool was added; the client-side loop survives only as a fallback for run details served before the projection existed. The knowledge-base line is also qualified to match the report: a game-mechanics suite making no knowledge-base calls is prompt compliance, not under-use.
- **Assessor Agreement Coverage Advisory (H4)**:
  The Assessor Agreement card carries the same `*` advisory marker the Speed Index card uses whenever the second-opinion mode is not `All` **or** fewer than five answers were graded twice. At n = 1 a displayed `0.0` is the arithmetic of a single point and reads as strong agreement; the tooltip states the coverage and that the figure is conditioned on the first assessor's own uncertainty rather than an unbiased agreement rate.
- **Estimated Cost Breakdown (H5)**:
  The Estimated Cost card gains an interest-triggered tooltip carrying the candidate, assessor and claim-verifier shares of the total. On run 13 this surfaces what the single figure hides: the candidate was 28 % of the cost and grading plus verification 72 %.
- **Unbanded Per-Question Resource Caps (S2)**:
  Run 13 had two Intermediate questions stop at 32 of 35 tool calls while running below the run's own mean, so the band was binding on questions a production chat session would have let run. The three resource caps are now **flat**: `ToolCallBudget` 45, `ToolIterations` 22, `TotalModelCalls` 28 — the Advanced band's figures, for every question. Their configuration keys became plain values (`Benchmark:ToolCallBudget`, not `Benchmark:ToolCallBudget:{Band}`), and the banded sections were **deleted**: a .NET configuration key cannot be both a value and a section, and `GetValue<int>` on a key that has children returns `0`, so a leftover banded key makes the flat read fall through to the compiled default and silently ignores the operator's override.
  `QuestionTimeoutSeconds` **stays banded** at 420 / 600 / 720. It is pinned to the speed-score floor by an invariant `BenchmarkScoringTests` asserts: the binding case inside a band is its lowest difficulty, which has the smallest speed target and so the earliest floor, and a flat 720 s would put the Simple band's floor about 300 s inside the timeout and flatten the Speed Index.
  **Comparability**: runs from harness 13 on are **not** strictly comparable with runs 1–13 on Completeness, because Simple and Intermediate questions now get materially larger allowances. Historical runs keep their own per-answer `ToolCallBudgetUsed` values, and the report still prints the joined `25 / 35 / 45 (per difficulty band)` form for them.
- **Long-Context, Service-Tier and Scheduled Pricing in Run Costing**:
  A model catalog entry may now carry a `longContext` rate card (a second set of absolute rates above a per-request prompt-token threshold), `serviceTierMultipliers` (a scalar per served service tier), and a `scheduledChange` (an announced future price change). Run costing is affected in three ways:
  - The candidate's long-context portion is bucketed **per model call** at answer time — never from an answer's summed tokens, which an agentic answer pushes over any threshold routinely while no single request comes close — and persisted in `BenchmarkRunAnswer.LongContext*Tokens` and `BenchmarkRun.TotalLongContext*Tokens`, because benchmark cost is recomputed from stored totals rather than snapshotted.
  - Candidate costing charges the long-context portion at its own card and the remainder at the base card, then scales by the tier the provider actually **served** (the modal non-null `ActualServiceTierUsed`), never the requested one. The claim verifier's long-context subset is bucketed per call the same way, at verification time, into `BenchmarkRunAnswer.ClaimVerificationLongContext*Tokens` and `BenchmarkRun.TotalClaimVerificationLongContext*Tokens`, because its tool loop can push single calls past a threshold. The other grading roles are single, tool-free calls and are costed flat.
    > As of harness 15 this is true of **per-call** usage only — both roles carry cache-read and cache-creation **aggregates** (`TotalAssessmentCacheReadTokens`/`CacheCreationTokens`, `TotalClaimVerificationCacheReadTokens`/`CacheCreationTokens`). See **Harness Version 15 Updates**.
  - `PricingSnapshotJson` records `longContext` and `serviceTierMultipliers` beside the already-resolved rates. It deliberately does **not** record `scheduledChange`: the snapshot's job is to record what applied when the run started, so replaying it must never re-evaluate a date.
  Under `### Harness Cost` the report prints a **Long-context surcharge** line and a **Service tier** line, each only when it applies — an absent tier is omitted rather than shown as 1.0×, so a reader never has to tell "no surcharge" from "a surcharge of zero". Runs recorded before this existed have zero long-context tokens and recost to exactly what they did before.

**Deferred, with reasons:**
- **H6 — a deliberative-latency scoring profile.** The Speed Index remains structurally advisory whenever a candidate running at a high thinking level is measured against an interactive-latency target. Recording the mismatch (harness 12) is not the same as scoring the candidate against a target that fits it.
- **T11 — a partial-retrieval clause in `Overseer/ToolGuides/_policy.md`.** Confident fabrication under *partial* retrieval failure has been observed twice (run 12 Q12, run 13 Q1), but the two runs differ on `ToolGuidesSha256` — T8 moved it — so for a tool-guide-sensitive finding they are a controlled pair, not a reproduction. Awaiting run 14.

### Harness Version 14 & Scoring Method Version 8 Updates

Prompted by the 2026-09-06 GPT-5.6 Luna benchmark run (run 14). The run reproduced T16 for the fourth time and left the harness unable to say whether a one-run result would survive a re-run at all, so the largest change here is not a fix but an instrument: **replicate sets**.

> [!IMPORTANT]
> **Scoring method version 8 breaks comparability.** Runs before this version are **not** comparable with runs after it on any answer graded below level 6, because two grading rules changed. The **default scoring profile also changed in place** — see below — which resets comparability a second time. Runs 11–14 keep their value as observations and cease to be reproduction halves.

- **Synthesis Accuracy Divergence (scoring method 8)**:
  Run 14's final synthesis described the run as free of factual errors while two per-question verdicts (Q11, Q14) carried accuracy deductions whose evidence named a concrete false assertion. Nothing in scoring method 7 caught this: the guardrail covered refuted claims and critical-error splits, and neither applied.
  Two additions close it. `BenchmarkVerdictConsistency.SynthesisClaimsNoFactualErrors` matches the no-factual-errors family **sentence-scoped, never paragraph-scoped** — the same discipline `FabricationRegex` already keeps, because a paragraph-scoped match accuses a clean verdict. `AnswersWithNamedAccuracyDefects` selects verdicts with `AccuracyLevel < 6` whose `AccuracyEvidence` is non-empty and **is not full-level boilerplate** (`"Matches rubric."` and its variants); that exclusion is what keeps it from firing on every level-5 answer of a strong run.
  The report renders a **Synthesis Accuracy Divergence** advisory beside the existing Synthesis Divergence block. Like its neighbour it names the questions, states that the per-question verdict is what scored, and **changes no score**.
  `BuildFinalSynthesisPrompt`'s CRITICAL INSTRUCTION 2 was widened to match: the prohibition now covers **any answer carrying an accuracy deduction whose evidence names a defect**, those questions must be named in `weaknesses`, and the affected question blocks carry an explicit `Accuracy defect recorded: yes` marker so the constraint is visible per question rather than only in the header.
- **Completeness scope is now a grading rule (scoring method 8)**:
  The COMPLETENESS section states the precedence rule outright — *the question defines the scope; a rubric point the question did not ask for is not an omission and must not lower the level* — and requires the assessor to record such a point in `completenessEvidence` prefixed `OUT-OF-SCOPE:`. The parser sets `BenchmarkRunAnswer.CompletenessOutOfScope` from that marker; a missing marker is the normal case and never an error, and a malformed one does not throw.
  The report prints **Out-of-scope completeness deductions: N (Qx, Qy)** under Dimensional Score Averages. This counter exists to keep the rule honest: it measures exactly how much of any Completeness movement the rule itself can explain. **If Completeness rises by more than the out-of-scope count accounts for, the rule has changed grader behaviour beyond its remit and must be revisited** — it is the instrument's measurable share of the persistent Accuracy-to-Completeness gap, not a licence to flatter the model.
- **`FlaggedPlusSample`, and the default profile's changed grading regime**:
  `BenchmarkSecondOpinionMode` gains `FlaggedPlusSample = 4`: `Flagged`, plus a **deterministic** top-up to `BenchmarkScoringProfile.SecondOpinionMinimumSample`, taking the lowest quality score first with ties broken by ascending order index, so the same data selects the same answers on every run. It runs in two stages like `Flagged`, with no post-scoring sweep. The achieved count is persisted as `BenchmarkRun.SecondOpinionSampleCountUsed`, which may fall short of the target when fewer answers exist, and is meaningless under any other mode.
  What it yields is a *conditioned-plus-sample* agreement rate. It is **still not** the unbiased rate `All` gives, because the flagged half remains conditioned on the first assessor's own uncertainty. It is a cheaper partial measurement, not a substitute.
  The **Standard Intelligence Index (Default)** profile now uses this mode with a minimum sample of 4. Every other profile keeps `SecondOpinionMinimumSample = 0`, which is behaviour-identical to before.
  > The column defaults to `0` and the default profile is set to `4` by an **explicit data step in the migration**, never by a column default. A non-zero column default would have silently changed the grading regime of every profile in the database — including ones created for unrelated experiments — with nothing in any later report saying so. That is the run-11 F1 defect, and this shape is the lesson from it.
- **Claim Verification Yield and an optional verifier token budget**:
  The Harness Cost section gains a **Claim Verification Yield** line: claims checked, supported, refuted, indeterminate, verifier cost, cost per claim, and the verifier's share of run cost. On run 14 that reads *10 claims, 0 refuted, $1.70, $0.17 per claim, 67 % of run cost* — a majority of the run's spend buying no refutation.
  `Benchmark:ClaimVerificationInputTokenBudget` (**default `0` = unlimited**) caps verifier input tokens per run deterministically. When it is exhausted the remaining answers are marked `NotChecked` and the report says so **apart from a verifier failure**: no call was made, so it is not a failure, and the report must not read as though the verifier broke. The budget is seeded from what the run has already spent, so a second pass cannot spend it twice. It is deliberately not the recommended first lever — choosing a cheaper verifier is.
- **Input-token concentration (T18)**:
  The report carries each question's input tokens as a **share of the run total**, and a run-level line naming the top three answers and their combined share (run 14: Q18, Q16, Q13 — 50.8 %). `BenchmarkRunAnswerDto.InputTokenShare` is **computed** from the stored per-answer tokens and the run total, never a stored column.
  This is measurement rather than instruction. Input-token cost is driven by **model-call count**, not tool-call count — the three concentrated answers ran 22–23 model calls each — so the existing batching policy is working, and adding to the chat prompt on the strength of it would be overfitting.
- **Narration is prompt-compliant in production chat (H5)**:
  The § 5 Issues narration line now states that narrating a lookup is what `Overseer/ToolGuides/_policy.md` **asks** the production chat agent to do (*"Briefly tell the player what you're looking up when using a tool"*), and that the benchmark strips it only so the graded text is the answer itself. Without that sentence a future reader would port the scrubber into chat and remove behaviour the prompt deliberately requires.

### Scoring Method Version 9 Updates

Prompted by the 2026-09-07 `gemini-3.5-flash-lite` run (run 22), where Readability was the weakest dimension on several answers whose only stated fault was that the rubric had suggested a different layout.

> [!IMPORTANT]
> **Scoring method version 9 breaks comparability on Readability.** Runs graded under v8 and earlier are **not** comparable with v9 runs on that dimension. Accuracy, Completeness and Conciseness are unaffected.

- **A rubric FORM criterion is no longer a Readability criterion (scoring method 9)**:
  The READABILITY section states it outright — *the level anchors are the whole of this dimension; an answer that meets an anchor meets it regardless of whether the rubric proposed a different presentation* — and requires the assessor to record such a suggestion in `readabilityEvidence` prefixed `FORM:`. The parser sets `BenchmarkRunAnswer.ReadabilityFormOnly` from that marker.
  The anchors already name bullet points and clean headings as the level-5 form, so a rubric FORM criterion was a second, unstated scale grading the same dimension. The suite grades the **production chat system prompt**, which asks for concise prose: a rubric asking for a comparison table therefore docked the candidate for obeying its own system prompt.
  The marker is matched **anchored to the start** of the evidence string, unlike `OUT-OF-SCOPE:` — `form` is an ordinary word, and `readabilityEvidence` carries the marker and nothing else. A missing marker is the normal case and never an error, and a malformed one does not throw.
  The counter this feeds serves the same purpose as the out-of-scope counter: it measures exactly how much of any Readability movement the rule itself can explain. **If Readability rises by more than the FORM count accounts for, the rule has changed grader behaviour beyond its remit and must be revisited.**
- **The synthesis accuracy-defect marker no longer fires on denials (scoring method 9)**:
  `BenchmarkVerdictConsistency.NamesAnAccuracyDefect` excluded only the anchored full-level boilerplate (`"Matches rubric."`), so a sentence-form denial such as *"No factual errors; the answer matches every rubric point"* was printed into the synthesis prompt as `Accuracy defect recorded: yes` and pulled a clean question into the run's stated weaknesses. The denial is now detected unanchored, and is itself disqualified whenever the same evidence names a falsehood, names an omission, or concedes one after a conjunction (`but`, `however`, `although`, …) — so *"no factual errors, but states the level as 40 when it is 25"* still counts as a defect.

### Scoring Method Version 10 Updates

Prompted by the 2026-09-08 `gemini-3.1-pro-preview` runs (runs 24 and 25), where a candidate that thought for 6½ minutes and returned no text contributed *nil* to the Intelligence Index rather than *zero*. Under v9 such an answer was classified `TransportDefect` — "unrecoverable; excluded or invalid" — so a model could improve its index by not answering.

> [!IMPORTANT]
> **Scoring method version 10 breaks comparability whenever either run contains an unanswered question.** Runs graded under v9 and earlier are **not** comparable with v10 runs on the Intelligence Index, the Raw Quality Index, the unweighted mean or the standard error. A v9 run excluded such a question; a v10 run scores it 0. Runs in which every question was answered are unaffected in value, though not in provenance. The **Speed Index and the run status are unaffected**. Stored indices are not recomputed — past runs keep the numbers their own reports state.

- **An unanswered question is scored 0 (scoring method 10)**:
  An answer is *unanswered* when the model ended its turn normally — the provider's own finish reason is one of `stop`, `end_turn`, `completed`, `complete`, `stop_sequence` — and produced no answer text. It is scored **0** and enters the Intelligence Index, the Raw Quality Index and the unweighted mean, weighted by its authored band's fallback difficulty, since no grader read it and it therefore has no assessed difficulty. `BenchmarkRun.DifficultyFallbackUsed` records that a fallback weight was used, which keeps the report's claim about independent assessment honest. The zero **is** the penalty: an unanswered question is not additionally flagged as a critical error.
- **It does not enter the Speed Index**:
  No `SpeedScore` is written, so the speed aggregate excludes it under both versions. An answer that does not exist has no latency worth scoring, and charging one failure on two supposedly orthogonal axes would punish it twice.
- **Attribution and severity are independent**:
  Such an answer is classified `BenchmarkAnswerIntegrity.Unanswered`, disjoint from `TransportDefect`, so the integrity breakdown attributes the *cause* correctly. The run status still reports **`CompletedWithErrors`**: an empty answer is an error whatever produced it, and the two buckets differ on cause, not on severity. The invariant the breakdown asserts is now *clean + transport defects + recovered + harness limits + unanswered = the question count*.
- **An answer destroyed in transit is still excluded**:
  That is not the candidate's fault. A truncated answer's finish reason is `MAX_TOKENS`, which is not a normal stop, so it remains a transport defect. The whole distinction rests on `BenchmarkRunAnswer.ProviderFinishReason`, so answers recorded before that column existed — where it is null — keep the old classification. A null or unrecognised reason never silently reclassifies an answer.
- **No grader is paid to read an empty string**:
  The per-question assessment step returns early on an answer with no text. Where the model produced the emptiness, the answer is marked `Scored` with a comment saying it was scored by rule rather than by grader; otherwise the assessment is marked `Failed` with a plain reason. Previously the assessor was invoked, returned nothing by construction, and its empty verdict was recorded as a harness stage failure — a guaranteed one, paid for at assessor rates. The dimensional levels are left null either way, so the report's dimensional averages stay averages over answers a grader actually read.
- **One predicate, every scoring site**:
  `BenchmarkRunFinalizer.CountsTowardQualityIndex` is the single definition of which answers contribute to a quality index, and the six sites that recompute one — the finaliser, the run detail DTO's `RawQualityIndex`, the report's own raw index, the group statistics, the per-item analysis and `RescoreRunAsync` — all use it. They have to be over the same item set, or two numbers describing one run disagree with no way to tell which is right. Sites that count answers, latency, tokens or coverage keep their `Status == Ok` filters: an answer that does not exist has none of those.
- **A rescore now writes all three quality figures**:
  `RescoreRunAsync` wrote `QualityIndex` and `SpeedIndex` and left `UnweightedQualityIndex` and `QualityIndexStandardError` at the previous profile's values, so a rescored run's report printed an Intelligence Index from one profile beside an unweighted mean and a standard error from another. Since the weighted-versus-unweighted gap is treated as meaningful, all three now move together.
- **The report says so plainly**, in five places: an **Unanswered Questions** line in § 2 naming the question numbers, an **Unanswered** bucket in Run Integrity, a per-question `0 / 100` with a NO ANSWER marker and the provider finish reason, a corrected Aggregation Formulas note in § 4, and `*(Scored 0: no answer produced)*` rather than `*(Note: Excluded from scoring)*` in § 5.

`BenchmarkAssessmentPrompt.HarnessVersion` stays `"12"`: the instrument — prompt, tool guides, knowledge base — does not move, and only the scoring rules change.

### Harness Version 15 Updates

Prompted by an audit of the Harness Cost section against the per-role token columns it reads, which turned up an Anthropic cache-creation double-charge (**H1**) and a `HarnessVersion` constant that had gone stale two versions ago (**H5**).

- **Per-role cost tracking**:
  `### Harness Cost` now tracks five peer roles instead of three: **Candidate**, **Assessor** (per-question assessments only), **Second Opinion**, **Claim Verifier**, and **Synthesis** (the final holistic pass, priced on the assessor's own card — it is the same configuration, not a separate model choice). A **Grading subtotal** line reports `Assessor + Second Opinion + Claim Verifier + Synthesis` and its share of the run's total cost, computed once by `ModelPricingService.ComputeRunRoleCosts` and consumed identically by the report and the admin cost-panel UI, so the two cannot disagree about what the subtotal includes. `BenchmarkRun` gained matching `TotalSecondOpinion*` and `TotalSynthesis*` columns (input, output, cache read, cache creation, duration), and the assessor and claim-verifier roles gained cache-read/cache-creation aggregate columns of their own. A role's cache figures print beside its in/out tokens only when non-zero, so a run with no cache activity for a role reads exactly as it did before this section grew a cache breakdown. A run recorded before harness 15 prints a notice: *"Recorded before per-role cost tracking: the second opinion's spend is inside the assessor line, and the final synthesis is not counted at all."*
- **The `EstimatedAssessorCost` semantic change**:
  Before harness 15, second-opinion spend was pooled into the same answer-level fields the primary per-question assessment used (`BenchmarkRunAnswer.AssessmentInputTokens`/`AssessmentOutputTokens`), so the Assessor cost line silently included it. From harness 15, second opinion has its own columns and its own peer line, so **`EstimatedAssessorCost` now means the per-question assessments alone** — the final synthesis was never in it and still is not; synthesis is its own peer line, priced on the assessor's card. A run's Assessor cost figure under harness 15 is therefore not directly comparable to the same field on an older run, which may have folded second-opinion spend into it.
- **H6 — pipelining vs. measured overlap**:
  The report's pipelining disclaimer ("assessment time overlaps the candidate's and the two do not sum to the wall time") only describes a run with question-level concurrency (`MaxParallelQuestionsUsed > 1`). A sequential run has no such overlap to disclaim, so it now prints a **measured overlap** instead: wall clock (`TotalDurationMs`) minus the summed candidate, assessment, second-opinion, claim-verification and synthesis durations. Synthesis was the largest missing term in that sum before this round; on one measured sequential run, counting it dropped the residual to 17 seconds.
- **H1 — Anthropic cache-creation tokens were charged twice**:
  The per-call costing path billed a call's cache-creation tokens at the cache-write rate and then billed the same tokens again at the base input rate, because it partitioned the prompt using `TokenUsageReport.UncachedInputTokens`, which still contains the cache-creation tokens. `TokenUsageReport` gained `BillableUncachedInputTokens` (`TotalPromptTokens − CacheReadTokens − CacheCreationTokens`), and every caller that bills a call now uses it instead. Only Anthropic calls carrying cache-creation tokens were affected — Google and OpenAI report no cache-creation tokens on any run on record, so their recorded costs are unchanged by this fix.
  Every past Anthropic run's recorded cost drops when its report is regenerated. On run 27 the total moves **$4.40 → $3.82** and the candidate line **$2.00 → $1.42** (precisely $1.414233). This is a correction to a costing bug, not a price change: it applies uniformly to every stored run carrying Anthropic cache-creation tokens, and it takes effect the moment a report is (re)built from the stored token totals — no migration touches the totals themselves (see "Persisted chat cost is not backfilled" below for why the same fix cannot reach chat's already-written cost figures).
- **H5 — the `HarnessVersion` constant was stale**:
  `BenchmarkAssessmentPrompt.HarnessVersion` read `"12"` from harness 12 through harness 14, while this document described harness 13 and 14 as landed, with runs recorded under each. It is now `"15"`, with the v13, v14 and v15 deltas recorded in its own XML doc comment history. **Nothing repairs the mislabelled rows**: every run started under harness 13 or 14 was stamped `HarnessVersion = "12"`, and that column is a snapshot of what the constant read at run time, not a live fact the harness can retroactively correct. A comparison keying on `HarnessVersion` should treat `"12"` as "12, 13, or 14" for any run recorded in that window; the three are told apart, where it matters, by `CandidateSystemPromptSha256`, `ToolGuidesSha256` and `KnowledgeBaseHeadSha` instead. `ScoringMethodVersion` is untouched by this round (still 10): no grading rule changed, and resetting it without one would have opened a second, unnecessary comparability break.
- **`get_item_stats` macro parsing repair**:
  `GameDataParser`, which the `get_item_stats` tool uses to read macro-defined item stat blocks out of the GnollHack source, now strips `//` and `/* */` comments and treats string and character literals as opaque before splitting a macro body into arguments — a comma or parenthesis inside a literal, or inside a comment, no longer ends an argument early or shifts every later one. Backslash-continued `#define` directives are joined into one logical line before parsing, including when the continuation falls inside the parameter list rather than only the body, which a macro spanning several source lines needs in order to parse at all.
- **Not in scope of a run's cost**:
  The one-off difficulty assessment the harness runs when a suite's questions are (re)authored is a config-level call (`BenchmarkService.RecordJobUsageAsync`, via `SystemAiConfigService.RecordUsageAsync` with `roleContext: 4`) that happens outside any `BenchmarkRun` and is billed to the assessor configuration directly. It is correctly absent from every run's Harness Cost section — "the cost of running the whole benchmark suite" invites the reading that it should be there, and it should not be: it is a property of the suite's authoring, not of any one run that grades against it.
- **Persisted chat cost is not backfilled**:
  H1 fixes cost computed **at report or dashboard render time** from stored token totals. It does nothing for `SystemAiUsageLog` rows already written for Anthropic turns with cache-creation tokens before this fix, whose stored cost figures keep the doubled-charge convention. Admin cost totals that mix rows from before and after this fix therefore mix two different costing conventions for the same token counts, and there is no reconciling them after the fact: `SystemAiConfigService.RecordUsageAsync`'s `inputTokens` parameter is `TokenUsageReport.TotalPromptTokens` — the **inclusive** total, not `BillableUncachedInputTokens` — stored as `SystemAiUsageLog.InputTokens` alongside `CacheCreationInputTokens`. A backfill would need to know, per historical turn, how many of those input tokens were cache-creation tokens *at billing time*; the value stored is not that split, and no historical record carries per-turn cache-creation counts separately once the row is written. The gap is **impossible to close, not merely deferred**. Any future costing of these stored rows must apply the same disjoint partition (`inputTokens − cacheReadTokens − cacheCreationTokens`) itself, rather than trusting the stored `InputTokens` to already exclude cache-creation tokens.

### Harness Version 16 Updates

Prompted by the observation that a benchmark run grades the production chat system prompt with the production tool registry behind it, so every tool call it makes is a live sample of what a real chat session does — and that for the two largest corpora a run could not say which revision it had read. A "not found" from a source or wiki tool was indistinguishable from a corpus that was stale, incomplete, or excluded by an indexer limit.

- **Two corpus fingerprints**:
  `BenchmarkRun` gains `WikiHeadSha` and `SourceCodeHeadSha` — the Git HEAD commit SHA of the GnollHack wiki corpus (`WikiPath`) and the GnollHack source corpus (`SourceCodePath`) at run time, stamped by `BenchmarkService.PopulateInstrumentFingerprint` beside the existing `KnowledgeBaseHeadSha` and read through `GitHelper.GetGitHeadSha`. Three of the five corpora a run can reach are now fingerprinted. A finding about a corpus can name the revision the run actually read instead of inferring it from `StartedAtUtc`.
- **They are provenance, and deliberately not comparability keys**:
  `BenchmarkComparabilityKey` treats an absent value as a real value (`NoValue = "(none)"`), and `BenchmarkComparabilityKeyKind.Instrument` holds that exactly one differing instrument key is Tier C — the deliberate single-variable experiment — while two or more is an uncontrolled comparison that drops below Tier B. Every historical run is null on both new columns. Registering them as `Instrument` keys would therefore make **every** new run differ from **every** historical run on two keys at once, silently converting the whole accumulated run history into non-comparable data, and nothing would error. The `HarnessVersion` bump to `"16"` is the one key that marks this change; a difference in either corpus hash is a fact to investigate, not an automatic tier drop.
- **The series resume guard covers them, with no backfill**:
  `BenchmarkRunSeries` gains `FirstMemberWikiHeadSha` and `FirstMemberSourceCodeHeadSha`, and the resume guard compares all five hashes rather than three. The comparison returns early on an empty recorded value, so a series created before harness 16 reports no drift on the new keys and stays resumable. **No historical row is backfilled**, and none can be: the corpus revision a past run read is not recoverable after the fact.
- **Two corpora are still unfingerprinted, and both are reachable from a run**:
  The NetHack source corpus (`NetHackSourceCodePath`) is a Git working tree but is not fingerprinted; the NetHack wiki (`NetHackWikiPath`) is not version-controlled at all — it is generated wholesale by `Overseer/Scripts/NetHackWiki/convert_nethackwiki_dump_md.py`, so there is no revision to record. Meanwhile `nethack_wiki_search` and `nethack_wiki_view` are in `Benchmark:AllowedTools`, and every source tool accepts `repository: "nethack"`. **A NetHack-corpus finding therefore has no run-recorded provenance**, and must fall back to comparing the run's `StartedAtUtc` against the corpus on disk and stating the residual uncertainty in the finding. This is a deliberate limit rather than an oversight; a future round may add a content manifest for the generated wiki, and the columns added here are independent of it.
- **A pre-16 run reads null as "not recorded"**:
  Both new columns are nullable, and null means *not recorded* — never "no corpus" and never "unchanged". Run reports render `not recorded`, identical to the existing `KnowledgeBaseHeadSha` convention, and every drift detector treats a null on either side as no drift rather than as a change.
- **The group manifest carries one stacked `Fingerprints` column**:
  Five hashes per run is too many for five Markdown columns, so `BenchmarkGroupReportBuilder`'s manifest table collapses `Prompt SHA`, `Guides SHA` and `KB SHA` into one `Fingerprints` cell holding five `<br>`-separated `LABEL hash` entries, labelled `PROMPT`, `GUIDES`, `KB`, `WIKI`, `SRC`. The run list and the multi-run picker use the same labels, so the three surfaces read identically, and every entry carries a visible label as well as a colour so the stack stays legible in greyscale.
- **The multi-run picker's fingerprint column is no longer sortable or filterable**:
  It showed the tool guides hash alone, and sorting or filtering on one hash out of five invites reading it as *the* fingerprint. The column keeps its place and now shows all five; its sort header, its filter input and both accessors are gone. The comparability tier preview remains the authoritative check when assembling a group.
- **Tool-layer diagnostics are a documented method**:
  Three project skills — `server_tool_data_sources`, `server_tool_parameter_reference` and `server_benchmark_tool_diagnostics` — cover resolving each corpus path, what each index silently excludes, and how to tell "no access" from "no data" from "a broken tool" for any tool call in any run. `server_benchmark_to_chat_transfer` gains a fourth triage category, **Corpus / Environment Defect**, for a finding whose cause is the data a tool read rather than the model or the suite.

### Harness Version 17 Updates

Prompted by the gap harness 16 left standing: fingerprinting three of the run's five corpora still could not say what any one tool call actually asked or received, so every tool-layer finding kept resting on reconstruction from the question text and the answer's own citations, or on a scratch replay — because a benchmark answer creates no `ChatMessage` rows and `AgentRunRequest.ShowDebugLog` is hardcoded `false` at every benchmark call site. **Nothing the candidate model receives changes in this round** — no system prompt edit, no tool description change, no policy change — so **harness 16 and harness 17 scores remain directly comparable**; this round only widens what the harness records about calls the candidate already made.

- **A per-call record, one row per attempt.** `BenchmarkRunAnswerToolCall` (`GnollHackServer.Data/BenchmarkRunAnswerToolCall.cs`, migration `AddBenchmarkToolCallRecords`) is a new table, one row per tool call **attempted** during an answer's turn, cascade-deleted with the answer and indexed on `(BenchmarkRunAnswerId, SortOrder)`. `SortOrder` is the call's position in emission order across the whole turn, dense and 0-based; `BenchmarkToolCallRecorder.Build` assigns it by enumeration order rather than sorting on the source `ChatMessageToolCall.SortOrder`, because a nested sub-agent call is appended to that list after its parent completes and carries no meaningful value in that field there — sorting by it would scramble the turn rather than preserve it. `IterationIndex` is the tool round the call belongs to (`ChatMessageToolCall.BatchIndex`); `Name`, `ToolCallId`, `Status`, `QueueWaitMs`, `ExecutionMs`, `Depth` and `AgentName` (which sub-agent, if any, made the call) complete the shape. `ArgsText` and `Result` are the payloads the retention rule below prunes; `Error` is a payload too but carries no truncation flag of its own, because a tool error's diagnostic content is in its first line and a cut first line is still that. This is deliberately **not** `ChatMessageToolCall`: that record's foreign key is to a `ChatMessage`, which a benchmark answer has none of, and the chat retention sweep joins through `ChatMessage.TimestampUtc` — a benchmark row parked there would be silently invisible to it. Rows exist only for runs from harness 17 onward; an answer with no rows means the run predates the record, never that the model made no tool calls, and `BenchmarkRunAnswer.ToolCallSummary` remains the only source for those.
- **`ResultLengthChars` is the true pre-cap size, and it is never pruned.** Every row records the length the tool actually produced, before any cap and before the retention sweep, even when nothing was truncated. That is what keeps a truncated or pruned record usable: a null `Result` beside a non-zero `ResultLengthChars` means *pruned*, and a zero means *the tool returned nothing* — the same shape, opposite facts, and this column is what tells them apart.
- **The result cap is derived, not written as a literal.** `BenchmarkToolCallRecordLimits.Resolve` reads `Benchmark:ToolCallRecord:MaxArgsChars` (default 4,000) and `MaxErrorChars` (default 2,000) directly, but derives `MaxResultChars` as `Benchmark:MaxResultLength + 2,000` — 12,000 at today's configuration — instead of giving it a default of its own. `ToolExecutor` already truncates every successful tool result to `MaxResultLength` before it reaches a record, so a stored result cannot exceed the derived cap at the current configuration; a hardcoded 16,000 would either be a cap that never fires, or would silently become wrong the day an operator raises `Benchmark:MaxResultLength`. The derivation also covers a ceiling the benchmark itself never sets: `Benchmark:AllowedTools` is operator-configurable, and a sub-agent tool added to it would put that tool's results under `MaxSubAgentResultLength` (30,000) instead — reading the cap from the same value the agent context was actually given is what keeps the record honest if either figure moves, rather than a copy of one that can drift out of step with it.
- **A three-way outcome split, and the failure mode it exists to catch.** `BenchmarkToolCallRecorder.Outcomes` partitions every row into `Succeeded`, `Failed`, or `RefusedByBudget` — mutually exclusive and exhaustive, so the three sum to the row count exactly. The reason this exists: `ToolCallSummary` lists only calls that completed with no error, so a call whose JSON result exceeded the result cap — which `ToolExecutor` converts into an error rather than a success — appears in **no** tool-name count anywhere in the report. A model that repeatedly over-fetched from `source_code_search` left no trace at all in the Tool Usage Profile; the profile read as sparse rather than as wasteful. `### Tool Usage Profile` now carries a **Tool Call Outcomes** line (succeeded / failed / refused by budget) stating this split explicitly, for exactly this reason.
- **The budget-refusal wording is scope-dependent, and matching only one wording was itself a defect.** `ToolExecutor` picks between two refusal messages on whether `ToolExecutionContext.ToolBudgetScopeId` is set: unset, it emits *"Maximum tool calls per session exceeded."* — the chat wording; set, it emits *"Tool call budget for this question is exhausted…"* — the benchmark wording. Every benchmark executor sets a per-question scope, so a benchmark refusal always reads the second and never the first. `BenchmarkToolCallRecorder.IsBudgetRefusal` is the single owner of matching both, so `ToolCallSummary`'s blocked-count suffix and `Outcomes`'s refused bucket cannot disagree about what "refused" means. Matching only the session wording is what left `ToolCallSummary`'s `"(N blocked by budget)"` suffix reading **zero on every benchmark run** since per-question scoping was introduced; `BenchmarkRunAnswer.ToolCallsBlocked` was the only trustworthy signal for a refused call in the meantime, and remains the signal of record for any run before harness 17.
- **A rerun replaces its rows, never appends to them.** The rerun path deletes an answer's existing `BenchmarkRunAnswerToolCall` rows before writing the new turn's, so re-running a question a second time does not double its recorded call count.
- **One counting rule, and the comparability argument for it.** `BenchmarkChatTransfer.ToolCallCountsFor` counts an answer's per-tool-name calls from its rows when it has any, and falls back to parsing `ToolCallSummary` otherwise — every reader in this class (`AggregateToolCounts`, `AnalyzeToolRouting`, and their downstream callers in `BenchmarkReportBuilder` and `BenchmarkGroupStatistics`) goes through this one function, so a run-wide total and a per-answer share can never be drawn from two different sources. The row path counts **succeeded rows only**, grouped by name. That is deliberate, not an oversight: `ToolCallSummary` only ever listed successes, so folding the failed and refused rows into the same counts — the obvious "use the richer data" move — would inflate a harness-17 run's tool-name counts above a harness-16 run's for identical model behaviour, and every family share and correlation drawn from them would be incomparable across that boundary while looking perfectly fine. The failed and refused calls are reported on their own, from `Outcomes`, never folded into a name count.
- **The tool-ordering caveat is now conditional, and the unqualified branch has to stay.** `### Tool Usage Profile`'s *"Note on tool ordering"* used to assert flatly that ordering is not recorded. For a run with rows it now says the opposite and says why: the per-question tables in § 3 list every attempted call in emission order with the tool round it belonged to, so whether wiki tools were attempted before source code tools on a given question is read directly off that table rather than inferred from the family totals above it. For a run without rows — every run before harness 17 — the caveat is exactly the sentence it always was, because that remains exactly true of those runs: deleting it would assert of every historical report that its tool ordering can be read, which it cannot, by anyone, ever.
- **Payloads are never inlined in the report; the endpoint is the only way to read one.** § 3's new per-question table (round, tool, status, exec ms, result size) prints `ResultLengthChars`, never a character of the argument or result text — a single tool result can be tens of thousands of characters of game source, and a report is written to be pasted whole into a chat or an issue. Arguments and results are served only by `GET /api/admin/benchmark/runs/{id}/answers/{answerId}/tool-calls`, admin-authenticated, returning the rows in `SortOrder` order with full arguments and results — a separate endpoint rather than an addition to `BenchmarkRunAnswerDto`, because that DTO loads every time the run dialog opens and would multiply its size for a view almost nobody opens. `BenchmarkRunAnswerDto` itself gains only `ToolCallsSucceeded`, `ToolCallsFailed` and `ToolCallsRefused` — all **nullable, where null means "not recorded" and never zero**, following the `NarrationBlockCount` precedent. The Angular run-detail card's new **Tool calls** disclosure loads against this endpoint lazily, per answer, only when an operator opens it.
- **A 90-day retention window, keyed on the run's age, not the row's.** `ChatRetentionSettings.PruneBenchmarkToolCallResultsDays` defaults to **90** — three times chat's own `PruneToolCallResultsDays` (30), because a benchmark run stays evidence for a study longer than a chat turn stays evidence of anything. `ChatRetentionService.PruneAgedBenchmarkToolCallPayloadsAsync` is a new numbered step (step 5) in `RunFullMaintenanceAsync`'s sweep, and it nulls `ArgsText` and `Result` for every call whose **run** — via `BenchmarkRunAnswerToolCall.BenchmarkRunAnswer.BenchmarkRun.StartedAtUtc` — started before the cutoff, because the row carries no timestamp of its own: a run re-analysed long after it finished should keep its evidence until the run itself is old enough, not until an unrelated clock on the row ticks over. `Name`, `Status`, `Error`, `SortOrder`, the timings and `ResultLengthChars` are never pruned — they are a few bytes each, and they are what the aggregates and the tool-layer diagnostics actually read.
- **Run-forward, with no backfill and no exception.** Rows exist only for runs from harness 17 onward, and none can be added to an older run after the fact — the arguments and results a pre-17 answer's calls carried were never captured, by construction, and no later pass can recover what was never written. Every consumer keeps its `ToolCallSummary` path for those runs permanently. `BenchmarkAssessmentPrompt.HarnessVersion` moves to `"17"`; `ScoringMethodVersion` stays at **10**, because no grading rule changed — this round only widens what the harness records about calls the candidate already made.

### Reporting and Tool-Layer Round (2026-09-09) — No Version Bump

A remediation round drawn from run 28's analysis. It changes **what the report says** and **what
three tools return**, and it changes **no scoring rule**: `BenchmarkAssessmentPrompt.HarnessVersion`
stays at `"17"` and `ScoringMethodVersion` stays at **10**.

**That non-bump is a deliberate trade, and it is the one thing in this round worth arguing about.**
Some of these changes do alter what the candidate receives — three tool guides, `_policy.md`, the
`source_code_search` miss payload, the plain-text truncation suffix, and a `get_item_stats` result
that now carries structured values. By the standard the harness-16-to-17 note states, that is
exactly what a version bump records. Bumping it here would also mark the run that *verifies* this
round non-comparable with run 28, which is the only run these changes were motivated by, and the
verification would measure nothing. So the round is recorded through the **instrument
fingerprints** instead — `ToolGuidesSha256` and `CandidateSystemPromptSha256` both move, and the
comparability machinery treats them as provenance rather than as keys, which is precisely the
distinction that makes this possible. A future reader comparing a pre-round run with a post-round
run must therefore read the fingerprints, not the harness version, and the run registry in
`server_benchmark_to_chat_transfer` § 11 is where the two values are written down.

#### Report changes

- **The cost breakdown is computed once, in the pricing service.** `ModelPricingService` gains
  `ModelCostBreakdown` (uncached input, cache read, cache write, output, plus the long-context
  portion as a *subset* of those four, not a fifth bucket) and
  `ComputeCostBreakdownFromTotals`. `ComputeCostFromTotals` returns that breakdown's `Total`, so
  the parts and the total are the same arithmetic by construction.
  `ComputeRunRoleCostBreakdowns` produces the five roles' breakdowns and `ComputeRunRoleCosts`
  reads its totals from it. The report no longer multiplies a rate card by a token count at all.
  Two defects went with the old local arithmetic: it priced each grading role's *total* prompt
  column at the uncached input rate, so a role's printed `in:` figure could exceed its own total;
  and it modelled neither the long-context split nor the service-tier multiplier, so a candidate
  with a long-context card would have misprinted its own components.
- **All five roles are itemised**, with the same conditional shape: `uncached in` and `cached in`
  are separated only where the card publishes a distinct cached rate, since otherwise cache reads
  bill at the input rate and naming them apart would imply a saving the run did not get. The
  **Long-context surcharge** line now also states how many dollars of the candidate's total were
  billed at that card.
- **The narration-removal wording is omitted when nothing was detected.** With `reasoning bleed: 0`
  the Advisory Flags note used to claim either that the text "was removed before grading" or that
  it was "removed in 0 of 0" — both describing text that never existed.
- **Band Agreement carries a signed drift summary** before the per-question list: how many
  questions were assessed harder than authored, how many easier, and the mean signed delta against
  the authored band's midpoint (the 25 / 55 / 85 map in `BenchmarkRunFinalizer.FallbackDifficulty`).
  When every mismatch shares a direction the line says so explicitly, because assessed difficulty
  is the Intelligence Index weight — a one-directional drift moves the headline, and a list of
  per-question band changes does not show that. The Angular Band Agreement panel carries the same
  line.
- **Early terminations and near-ceiling answers are reported, beside the Harness Limits line and
  never inside it.** `TerminationReason` was persisted and rendered nowhere. Run Integrity now
  carries an **Early Terminations** line with the reason breakdown and question numbers whenever
  any answer did not end on its own, a **Near a Ceiling** line for an answer that finished within
  one step of a configured cap without the cap firing, and a per-question **Termination** line.
  `BenchmarkRunFinalizer.HasHarnessLimit` is deliberately **unchanged**: it feeds `Classify`,
  `ToolStarvedAnswerCount` and the run status, so widening it for a reporting gap would move the
  clean-answer count and the run status of every future run. A terminated answer therefore still
  classifies as `Clean` with `Harness Limits: 0`, and a test asserts that.
  The round count itself is not persisted on an answer; `ModelCallCount` stands in for it, which
  is exact for a tool-using turn because the agent loop makes one model call per round.
- **A saturated Speed Index is demoted, and from harness 28 it is also re-tuned.** When at least
  half the scored answers sit at the Speed Index ceiling, or when a deliberating candidate ran
  against an interactive-latency profile, § 2 and § 7 Final Indices both lead with **median model
  time** and mark the index advisory; the Angular score card does the same, with the index on its
  sub-line. That demotion is unchanged. What changed is that re-tuning is no longer forbidden:
  re-tuning was rejected for three rounds because `speedTargetMs`, `speedDecayK` and
  `speedDifficultyScaling` sat inside `BenchmarkScoringProfileService.CanonicalSignature`, which is
  hashed into the `ScoringProfile` comparability key, so a profile differing *only* in its speed
  target marked its runs non-comparable on every **quality** dimension as well — for a reason that
  cannot touch a quality score. Harness 28 moves the three constants out of that signature into
  `SpeedCalibrationSignature`, reached by a `SpeedCalibration` comparability key of kind
  SpeedAndCost, and then recalibrates them (below). A recalibration now degrades the **speed**
  aggregates across the boundary and leaves quality comparable, which is the treatment the
  difference always deserved. Demotion still covers the case a calibration cannot: a candidate run
  far outside the profile the run was scored against.
- **The confidence interval carries a caveat when answers were capped.** A critical-error cap
  replaces a score with 25, and that deviation enters the variance weighted by the item's assessed
  difficulty *squared*, so a run with critical errors reports a wide interval for a reason that is
  not item sampling. The formula is unchanged; the reader is told which figure to read instead —
  the **Critical Errors** count.
- **The difficulty-fallback line states a guarantee instead of implying a measurement.**
  `BenchmarkRunLauncher` refuses to launch a suite carrying any question without an assessed
  difficulty, and `BenchmarkService` coalesces the authored fallback into the stored
  `AssessedDifficulty` when it writes an answer, so `DifficultyFallbackUsed` is false on every run
  that can exist. The line now says so and names the guard. `FallbackDifficulty` itself stays: it
  is still the defensive default in `BenchmarkRunFinalizer` and the report's assessed-difficulty
  label.
- **Assessor Agreement is reported by trigger, and over the verification-uninformed subset.** A
  second opinion on an answer carrying a refuted claim is handed that refutation in its own prompt
  (`BenchmarkAssessmentPrompt`'s fact-check verification block), so its disagreement is partly the
  verifier's finding rather than an independent second reading. The section now prints the trigger
  breakdown of the covered answers, and a second agreement figure over the answers that saw no
  refuted claim. The existing pooled figures are unchanged, so no historical number changes
  meaning.
- **Diagnostics capture.** `diagnosticsModeName` switches on the `BenchmarkSecondOpinionMode` enum
  rather than on bare integers, so `FlaggedPlusSample` is named instead of reported as `unknown`,
  and a mode added later cannot regress it. The `outlier delta` figure prints only under
  `FlaggedAndOutliers`, the one trigger that reads it.

#### One ordering change, which is not presentational

`RunClaimVerificationAsync` now runs **before** the outlier sweep and the second-opinion sample
top-up, and again after them. Before, it ran only after: a flagged answer's second opinion was
handed its refutation (the per-answer path verifies before its own second opinion) while an
outlier-selected or sample-selected one was not, so the pooled agreement figure mixed two
different measurements depending on which trigger had selected the answer. Running it first makes
every second opinion in the run read the same verification state. The **second** call is what keeps
an existing behaviour: a critical-error split is one of the things that makes an answer a
verification candidate, and only a second opinion can produce one. The pass filters on
`ClaimVerificationJson` and `ClaimVerificationError` both being null, so it re-checks nothing and
returns before any model call when the two stages found no split. The second opinion is advisory
and enters no index, so no score changes.

#### Tool-layer changes

- **`get_item_stats` has a Level 1.** `ObjectsMacroResolver` is loaded from
  `SourceCodeService.ParseGameData()` on every re-index, with both `src/objects.c` and
  `include/objclass.h` — the header supplies the enum constants that the ternary conditions in
  `CHARGEDRING`, `MISCELLANEOUSITEM`, `GENERAL_TOOL`, `GENERAL_SPELLTOOL`, `CONTAINER` and
  `GENERAL_ROCK` compare against, and without it roughly sixty entries return C ternary text in
  place of a value. `GetItemStats` populates `StatsResponse<ItemStats>.Stats` from the resolution
  and keeps the raw definition beside it; on a resolve failure it falls back to the raw dump plus
  macro and struct context, with the failure reason in `message`, and never throws.
  `NetHackSourceCodeService` overrides `ParseGameData()` with a no-op, so the resolver is
  GnollHack-only without a guard.
- **The item result states its own units.** `ac_bonus` is the stored `oc_armor_class`, which
  GnollHack writes as `10 - ac`; `base_ac` is that `ac` argument; and the game negates `ac_bonus`
  into the hero's AC, so a positive bonus *lowers* AC. Magic cancellation is a stored level
  adjusted further at run time, and the spellcasting penalty's player-visible form is
  `spell_casting_penalty_percent`. All three conventions are emitted as notes with the values, not
  left in source comments — a model reading `ac_bonus: 9, base_ac: 1` cannot otherwise tell which
  number is which, and that is the confusion that produced a spurious critical error on run 28.
- **A name several object classes share is no longer silently resolved to one of them.**
  `objects.c` holds 947 entries under 904 distinct names; the resolver keeps every entry, reports
  the sharing classes in `ambiguous_object_classes`, notes which one the values came from when it
  picked for the caller, and accepts an object class to select among them.
- **Flag unions are lists.** A slot whose value is an OR of symbolic flags is returned as a list of
  those flags, matching the shape `get_monster_stats` already returns for its own flag fields.
- **`source_code_search`'s miss names a next action.** The bare 30-character
  *"No relevant source code found."* carried no near-miss information, so a model that guessed an
  identifier got an answer indistinguishable from "the game does not contain this" and its cheapest
  recovery was another guess — 20 tool rounds of it on one run-28 question. The miss now probes the
  index for near neighbours of an identifier-shaped query, states explicitly that a multi-word
  query matched no line *as a literal substring*, reports which individual terms matched which
  files, and names the `file_filter` in play. It stays short on purpose: every tool result is
  re-sent on each subsequent round of the same question, so a verbose miss would undo the saving.
- **The truncation suffix is actionable, and it is no longer a fixed-length marker.**
  `ToolExecutor`'s `... [Result truncated for length]` said nothing a model could act on, and
  `SourceCodeService`'s own *"refine your query or use source_code_view"* suffix was appended at
  character 100,000 and then cut away by the 10,000-character cap, so the model had never once
  received it. The suffix now states how many characters of how many are shown and what to do
  about it. **Consequence for diagnostics:** the stored `10033` fingerprint — 10,000 characters
  plus a 33-character marker — no longer identifies a truncated result. The marker is
  `... [Truncated: showing {shown} of {total} characters. …]`, 107 characters plus the two figures'
  digits, so a truncated plain-text result now stores roughly 10,117. Match on the `[Truncated:`
  prefix rather than on a length.
  `MaxSourceResultLength` is left at 100,000 and remains dead; raising it fixes nothing, and
  raising `MaxResultLength` would raise input-token cost on every subsequent round of every
  question.
- **Tool guides.** `source_code_search.md` states the matcher contract its parameter prose used to
  contradict — one literal substring, matched per line, never split into terms, unable to span a
  line break, and blind to file and symbol names. `get_item_stats.md` describes the fields the tool
  now returns and states the AC convention. `get_monster_stats.md` states the `ac`, `mc` and `mr`
  scales and which direction is favourable for the monster, without naming any monster or value.
  `_policy.md` scopes tool narration to the moment of the lookup and keeps it out of the answer's
  opening, and adds miss-recovery guidance.

#### The rubric FORM contract

Scoring method v9 abolished the link between a rubric's FORM section and the Readability
dimension, and the assessor prompt now says so outright: *"A rubric FORM or format suggestion is
not a READABILITY criterion… do not lower the level"*. **The label a rubric must carry for that**
existed in exactly one place in the repository — the placeholder text in the question editor:

```
**FORM** (not graded — presentation note only)
```

Every one of suite 6's eighteen rubrics instead says `**FORM** (readability)`, asserting a grading
link that no longer exists. `BenchmarkGenerationPrompt` is the upstream cause and now carries the
annotated label in its numbered instruction, its worked example and both JSON examples, so a newly
generated suite cannot reproduce the defect. The heading shape is load-bearing:
`BenchmarkRubricCitationValidator` bounds the `**SOURCE**` section with a look-ahead for bold
ALL-CAPS headings at line start, and a parenthetical **after** the closing `**` still matches —
`**FORM** (…)` is safe, `**FORM (…)**` is not.

Repairing the eighteen live rubrics is a separate, deliberate step: editing `ExpectedPoints` calls
`BenchmarkQuestionAssessment.Clear`, which increments `ItemRevision` and nulls the whole
assessed-difficulty snapshot, and `SuiteItemRevisions` is a **Fundamental** comparability key — so
every run of that suite after the edit is non-comparable with every run before it, and the suite
cannot be run at all until difficulty is re-assessed for all eighteen questions.

### Harness Version 18 Updates

Prompted by an audit of what a run's own integrity counts actually meant: a transport failure was
classified from an exception's message, which on a real host is an operating-system string in the
machine's display language, so the classifier only held on an English-locale box; and a `Failed`
or `ProviderError` answer sat in the same **Clean** bucket as an answer that actually produced
graded text, so a run that outright lost a question could still report itself 100% clean.
`ScoringMethodVersion` stays at **10** — no scoring formula changed — but
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **18**, because the integrity bucketing, the
gradeable population every report figure is drawn from, and the fingerprints a run keeps around a
re-run all change what a report — or a comparison across the boundary — means.

- **Provider-error classification reads the exception, not its text.** `BenchmarkProviderErrorClassifier`
  gains `Classify(Exception? exception, string? errorMessage, bool callerCanceled)`, which walks the
  exception chain (unwrapping an `AggregateException`'s branches) and classifies from
  `SocketException.SocketErrorCode`, `OperationCanceledException`, `TimeoutException`,
  `IOException`/`AuthenticationException`, and `HttpRequestException` — types and enum values, none
  of which a locale can rewrite. `callerCanceled` tells a user-initiated cancel apart from a
  cancellation the transport itself raised, since only the caller knows which happened; the new
  overload falls back to the existing message-only `Classify(string?)` when nothing in the chain
  matches. That message-only overload — the only path open to the streamed `"error"` event, which
  carries a bare string — gained its own locale-independent substrings (`"connection attempt
  failed"`, `"forcibly closed"`, `"No such host is known"`, `"Name or service not known"`,
  `"actively refused"`, `"SSL connection could not be established"`), so a transport failure
  reaching it that way is not misclassified either.
- **The bucket that error lands in changed.** `BenchmarkRunFinalizer.HasTerminalFailure` is new —
  status `ProviderError` or `Failed`, nothing else — and `HasTransportDefect` now returns true for
  it ahead of every other check, so `Classify` puts such an answer in **TransportDefect**, not
  **Clean**. Say this plainly: it moves the clean count and the provider-error count of every run
  reported from harness 18 on, and a reader comparing a run stamped 17 against one stamped 18 must
  read the difference as a bucketing change, not a regression. No index, no dimensional score and
  no run status moves — `ComputeStatus` and the scoring path are untouched — which is exactly why
  `ScoringMethodVersion` does not move with it.
- **One gradeable-answer denominator, used everywhere "answered question(s)" is printed.**
  `BenchmarkRunFinalizer.CountsTowardQualityIndex` — an `Ok` status, or a model-produced empty
  answer scored 0 under method 10 — is now the population behind every such figure in
  `BenchmarkReportBuilder`, behind `BenchmarkChatTransfer.AnalyzeToolRouting`, and behind the
  client's diagnostics capture. The second-opinion trigger cascade and the grader-agreement
  aggregates are drawn from the same population, so a transport-defect answer can no longer consume
  a second-opinion slot and then contaminate the agreement figure. This **changes a published
  advisory figure** — the agreement mean — which stays advisory, folds into no index, and is always
  printed with its coverage caveat.
- **Two advisory flags.** `BenchmarkAnswerFlags.OutOfRubricAccuracyDeduction` (512) is set from the
  prompted `Not in rubric:` marker (`BenchmarkAssessmentParser.OutOfRubricAccuracyMarker`) that
  nothing previously consumed; it also becomes a second-opinion trigger, with
  `ResolveSecondOpinionTrigger` positioning it after `ContestedVerdict` and before
  `UnevidencedDeduction`, gated on `(answer.AccuracyLevel ?? 6) <=
  BenchmarkVerdictConsistency.UnevidencedDeductionMaxLevel`. `BenchmarkAnswerFlags.AnswerFramingOpener`
  (1024) is set from `BenchmarkArtifactScrubber.HasAnswerFramingOpener`, which matches a
  claim-of-sufficiency opener — "I now have everything I need", "Let me give you the answer" —
  anchored at the start of the answer text. **The opener is detected and counted only; the text is
  not removed.** Scrubbing it would replace the very text the assessor grades, which is a
  scoring-method change rather than artifact removal — the same reasoning that keeps
  `ContestedVerdict` and the rest of the advisory set out of `TransportDefectFlags`. The report
  states explicitly that the opener reaches production chat unmodified and violates the
  answer-opening rule in `Overseer/ToolGuides/_policy.md`. Both flags get a run-level count —
  `OutOfRubricAccuracyAnswerCount` and `AnswerFramingOpenerAnswerCount` — recomputed from the
  persisted `AnswerFlags` every time `ApplyTotals` runs. Both columns are non-nullable and default
  to 0, which is the *correct* value for every run before 18: the flags did not exist for those
  answers to carry, so a genuine zero is what recomputing them produces. That is a different
  convention from the fingerprint and timestamp columns below, where a 0-shaped value would be
  wrong and null is the only honest reading.
- **A non-gradeable answer no longer publishes a speed score.** `BenchmarkRunFinalizer.Apply` nulls
  `SpeedScore` on every answer `CountsTowardQualityIndex` excludes, and the report suppresses the
  line for it. `SpeedIndex` itself does not move: it was already computed only over `Status == Ok`
  answers, so the filter had already excluded them.
- **The re-run's own fingerprint and timestamp columns.** Migration `BenchmarkHarness18Integrity`
  adds four nullable `BenchmarkRun` columns for a re-run's own instrument — the failed-question
  re-run's, and from 2026-09-24 the single-answer re-run's as well, so they describe the most recent
  re-run of either kind (§ *Runs Are Independent of Later Suite Changes*):
  `RerunCandidateSystemPromptSha256`, `RerunToolGuidesSha256`, `RerunStartedAtUtc`,
  `RerunCompletedAtUtc`. The re-run records its own fingerprints instead of overwriting the run's
  original five, because those five are the only record that the instrument did not move between
  two runs; overwriting them on a re-run would falsify the provenance of every answer the re-run
  did not touch. The same reasoning covers the wall clock: `CompletedAtUtc` and `TotalDurationMs`
  stay the original execution's, and `BenchmarkRunFinalizer.Apply` gained an optional
  `preserveCompletedAt` parameter (default `false`, the previous behaviour) that both re-run paths
  (`RunFailedQuestionsAsync` and `RerunSingleQuestionAsync`) pass as `true` — a re-run launched hours later must
  not absorb that interval into the run's own elapsed time. **All four columns read as "not
  recorded" on a run that was never re-run, never as zero.** Harness 22 later added a fifth,
  nullable `RerunHarnessVersion` (`nvarchar(16)`) alongside these four, stamped with the re-run's
  own `BenchmarkAssessmentPrompt.HarnessVersion`; see § *Harness Version 22 Updates*. The same
  migration also adds
  `OutOfRubricAccuracyAnswerCount` and `AnswerFramingOpenerAnswerCount` from the advisory flags
  above — six new `BenchmarkRun` columns in total — but those two are ordinary non-nullable counts
  and do not follow this "not recorded" convention; see the advisory-flags item for why 0 is
  correct for them.
- **The failed-question re-run fails safe.** `RunFailedQuestionsAsync` gained the same two terminal
  handlers `ExecuteRunAsync` already had: `OperationCanceledException` sets `Canceled`, and a
  general `Exception` sets `Failed` with `ErrorMessage` and `CompletedAtUtc`. Before this, a throw
  partway through a re-run could leave the row reading `Running` with no owner — an unrecoverable
  state, because cancelling it sets `Canceled`, and a re-run then refuses an aborted run outright.
  `AdminBenchmarkController.RerunFailedQuestions` now accepts an orphaned `Running` row
  deliberately — it is the one action that repairs such a row rather than ending it — while still
  refusing `Canceled` and `Failed`.
- **Cancelling a retry no longer locks the run out of later re-runs.** The bullet above left one
  gap: cancelling a *retry* of an already-finished run wrote `Canceled` too, which every re-run
  gate then read as "the suite is incomplete". Run #37 (2026-09-11) reached exactly that state —
  all 18 answer rows present, **CANCELED**, every re-run refused. Two changes close it. Every
  retry handler now restores the answers-derived status through `RestoreTerminalStatusAsync`
  instead of writing `Canceled`, and `POST .../runs/{id}/cancel` does the same for a row whose
  answer rows cover its suite. And the gates test what the refusal text claims:
  `BenchmarkRunFinalizer.IsAbortedRun` is `Canceled` or `Failed` **and** fewer answer rows than
  `TotalQuestionCount`, which repairs every existing row in that state without a database edit and
  keeps the gate correct if some future path writes `Canceled` again. The verdict reaches the
  client as the `isAborted` DTO flag. `ExecuteRunAsync`'s own handlers are unchanged: a run
  cancelled during its original execution genuinely did stop before finishing its suite.
- **The re-run executes the full run-level stage sequence.** Where it previously ran one
  verification pass, `RunFailedQuestionsAsync` now runs the same sequence `ExecuteRunAsync` does —
  verification, outlier sweep, sample top-up, verification again, synthesis — because that ordering
  (verification ahead of second-opinion selection, and again after it) is what keeps the pooled
  agreement figure measuring the same thing regardless of which trigger selected an answer; a
  re-run that skipped the middle stages would reintroduce the mixed-measurement problem that
  ordering fix removed, for a run whose figures are then compared against a clean one's.
- **A four-stage progress model.** `BenchmarkRunManager` gains `BenchmarkRunStage` (`Answering`,
  `Verifying`, `SecondOpinion`, `Synthesizing`, `Terminal`) plus `InFlightVerification` and
  `InFlightSecondOpinion` — per-answer in-flight sets alongside the existing `InFlightQuestions` —
  all exposed on the run-detail DTO. The client prefers the server's `stage` and falls back to
  deriving one from the answer rows only when it is absent. The server's figure is needed because
  nothing else can tell the two middle stages apart: no answer row changes while verification or
  the second-opinion pass runs, which on one measured run held for nine of the run's nineteen
  minutes. The state is in-process only — `BenchmarkRunManager` keeps no server-side log of it — so
  a run whose process restarts mid-flight reports no stage, the same as every other in-flight
  signal this dialog already falls back on. The **dialog** later stopped rendering these five
  values as four rail items — see the 2026-09-10 round below — while the enum itself is unchanged.
- **Tool result-budget parity.** `WikiSearchTool.MaxResultLengthOverride` is now `13000`, because
  the tool's own budget — `Tools:wiki_search:MaxResults` × `PerResultChars`, 5 × 2,500 = 12,500 —
  exceeded the generic 10,000-character cap (`Benchmark:MaxResultLength`), so a full-yield search
  was always truncated mid-article on its last hit. `ToolExecutor.ExecuteAsync` and
  `GetEffectiveMaxResultLength` both take `Math.Max(baseMaxLen, handlerMax)`, so an override is a
  **floor** and can never lower a cap; the shared `MaxResultLength` — every other tool's cap, and
  the live chat default — is deliberately **not** raised alongside it. `AgentLoopRunner`'s
  batch-budget exemption now compares a tool's effective cap against the *batch* budget
  (`Math.Max(ToolExecutionLimits:MaxBatchResultLength, MaxResultLength)`, 40,000 by default) rather
  than against the per-tool cap alone, so an override that fits inside the batch budget stays
  accountable to it: `wiki_search`'s 13,000 does, `refresh_snapshot`'s 60,200 does not and stays
  exempt — which is what the exemption was written for. `nethack_wiki_search` gained the per-result
  cap it never had — `NetHackWikiSearchTool.CapArticle`, configured at
  `Tools:nethack_wiki_search:PerResultChars` (default 3,000) — capping each returned article
  individually rather than leaving the whole result bounded only by the generic cut, which used to
  drop every article after whichever one Lucene's ordering happened to place last. These are
  `Overseer/appsettings.json` values, and **`ToolGuidesSha256` hashes the guide files, not the
  configuration**, so a tool-limit change like this one is invisible in every run record on its
  own; only the accompanying guide edits move that hash.
- **The comparability consequence.** `HarnessVersion` **is** an `Instrument`-kind key in
  `BenchmarkComparabilityKey`, and this round also moves `ToolGuidesSha256` — the wiki-tool guide
  and result-cap changes above touch the guide tree. It does **not** move
  `CandidateSystemPromptSha256`: the candidate system prompt inlines `_policy.md` and the policy
  overrides, not every per-tool guide, so editing a per-tool guide changes the hashed `ToolGuides`
  tree without changing the built prompt text. Run 30 measured this directly, recording a
  `CandidateSystemPromptSha256` byte-identical to run 29's despite the wiki-tool guide edits between
  them (`server_benchmark_to_chat_transfer` § 11). Per `BenchmarkComparabilityKey`'s tier resolver,
  exactly one differing `Instrument` key is Tier C — the deliberate single-variable experiment —
  and **two or more drops the set to `NotComparable`, below Tier B** (`instrument > 1` in the
  resolver). The first run stamped 18 therefore differs from a run stamped 17 on **two** instrument
  keys at once (`HarnessVersion`, `ToolGuidesSha256`) and is **not** a Tier-B reproduction of it:
  compare the two on counts and per-question thresholds, not on the index.
- **Gemini usage accounting, 2026-09-10.** `GoogleProvider.ParseStreamAsync` emits exactly **one**
  `usage` event per model call, after the stream ends, carrying the last `usageMetadata` the stream
  delivered. Gemini attaches `usageMetadata` to every streamed chunk — `promptTokenCount` constant,
  the output and thought counts cumulative — and `AgentLoopRunner` sums every `usage` event it
  receives into the run result's token totals, into `ModelCallUsages` (the per-call cost basis) and
  into `AgentRunBudget.AddActualTokens`. Until this date the provider emitted one event per chunk,
  so every Gemini model call was counted roughly **once per chunk**. **Every run recorded before the
  fix therefore carries inflated Gemini-role token and cost figures**: the primary assessor and the
  synthesis on every run, and the candidate on run 22 (Gemini 3.5 Flash-Lite) — its cache-read share
  possibly included. Run 33 shows the scale: the assessor reported ≈ 39,600 input tokens per
  assessment against ≈ 3,500 per call for the second opinion's prompt of the same shape, and its
  reported $1.97 total corresponds to roughly $1.2. Anthropic and OpenAI roles were never affected;
  each of those providers emits a single usage report per response. Live Gemini chat sessions were
  inflated the same way — per-message token and cost figures, and the budget's actual-token tally.
  Token totals and costs are **not** comparability keys and no record shape changed, so
  `HarnessVersion` stays at `"18"`; but a cost or token comparison **across this date** that involves
  any Gemini role compares an inflated figure with a corrected one, and the stored pre-fix figures
  are not rewritten.
- **Run 34 round, 2026-09-10 — reporting, detector and one default; no version bump.**
  `HarnessVersion` stays at `"18"` and `ScoringMethodVersion` at **10**: nothing a run records
  changes shape, and the only stored figure that can move is the advisory
  `AnswerFramingOpenerAnswerCount`. The round's chat-side edits (`_policy.md`, the
  `get_function_definition` continuation contract, `get_monster_stats` attack dice) move
  `CandidateSystemPromptSha256` and `ToolGuidesSha256`, recorded in `server_benchmark_to_chat_transfer`
  § 11; the four changes below move neither.
  - **The Run Integrity Notice counts the second opinions that completed.** When some second-opinion
    calls failed and others completed, the admin notice said grader agreement *"is not measured for
    this run"* directly under an agreement card reporting a coverage of 3 of 18. It now says agreement
    is measured over the answers whose second opinion completed, and keeps *"not measured"* for
    coverage 0 only — the distinction `BenchmarkReportBuilder` already drew.
  - **`AnswerFramingRegex` gains two alternatives**: a pronoun subject claiming sufficiency without
    naming a source (*"This has full detail"*, *"This covers it well"*), and the *"— here's the
    rundown / summary / breakdown / short version / answer"* tail within an answer's first 80
    characters, which announces that the substance follows instead of starting it. Run 34's hand
    count was 4 against a detector count of 2, the sixth consecutive under-count. Still
    **detect-and-count only**.
  - **The Claim Verification Yield line prints per-claim cost to three decimals below $0.01**, so a
    non-zero cost ($0.04 over 15 claims) no longer reads `$0.00/claim`.
  - **`Overseer/appsettings.json` sets `Benchmark:SecondOpinion:TimeoutSeconds` to 600** (it was
    900; the code fallback in `BenchmarkService` for a missing key stays 900). On run 34 one second
    opinion at `xhigh` ran the full 900 s and doubled the run's wall time; a healthy call at `high`
    took about 84 s on run 33, so 600 s still stops only a hung call. A timeout is recorded in
    `SecondOpinionError` with the raw head, as before. No run record fingerprints this setting, so the
    registry entry records it per run.

### Run Progress Dialog Round (2026-09-10) — No Version Bump

The four-stage rail introduced with harness 18 described a pipeline the executor does not run.
`BenchmarkAssessmentPrompt.HarnessVersion` stays at `"18"` and `ScoringMethodVersion` stays at
**10**: nothing a run records, sends or scores changed here. What changed is when one transient
in-process mark is set, and what the dialog draws.

Three defects, all from the same mismatch:

- **A scored row went on reading as finished while the verifier re-read it.** `RunSecondOpinionAsync`
  had always set its in-flight mark for every caller, but the verification mark was set only inside
  the run-level loop in `RunClaimVerificationAsync`; the per-answer call in
  `ExecutePerQuestionAssessmentAsync` reached `VerifyAnswerClaimsAsync` directly and marked nothing.
  With `MaxParallelQuestions = 1` the next question is not dispatched until the current one's
  assessment, verification and second opinion have all returned, so the visible result was a scored
  row, a **Pending** row, and no explanation for the gap between them.
  `VerifyAnswerClaimsAsync` is now a wrapper that sets and clears the mark in a `finally` around
  `VerifyAnswerClaimsCoreAsync`, exactly as the second-opinion path does, and the run-level loop no
  longer marks anything of its own.
- **The rail moved backwards.** It mapped `BenchmarkRunStage` one-to-one, and the server marks
  `Verifying` → `SecondOpinion` → `Verifying` → `Synthesizing`, so stage 3 lost its done state late
  in every run. The two middle values now share one rail item, "Follow-up grading passes", and the
  status line and diagnostics name which pass is running. The enum is untouched — it still names the
  pass precisely, which is what the status line and the diagnostics need.
- **Two progress bars had no honest maximum.** "Claims verified" and "Second opinions" both drew
  against the answered count, though only a candidate answer is ever verified or re-graded, so they
  sat full or empty rather than measuring anything. They are counts in the statistics strip now,
  each shown only when its role is configured.

The dialog's single live region moved into the Assessments block along with the bars it used to
follow. Not changed, and deliberately: the stage stays in-process only, the executor's ordering is
untouched (sequential mode still waits for the full grade of question *n* before dispatching *n*+1 —
this round makes that wait legible, it does not remove it), and the multi-run progress dialog's rail
describes series stages rather than run stages and keeps its own.

### Run 30 Round (2026-09-10) — No Version Bump

The round implementing run 30's analysis. `BenchmarkAssessmentPrompt.HarnessVersion` stays at
`"18"` and `ScoringMethodVersion` stays at **10**: what changed is report and UI rendering, a
read-only export, an advisory detector widened, one tool payload added, and two tool
implementations changed — none of it touches an index, a dimensional score, an integrity bucket or
a run status.

The round moves **`ToolGuidesSha256` only**, through `wiki_view.md`. Per-tool guide edits do not
move `CandidateSystemPromptSha256`, because the candidate system prompt inlines `_policy.md` and
the policy overrides rather than every per-tool guide — see the corrected bullet above, which run
30 is the measurement behind. With the claim verifier held at GPT-5.6 Luna for the confirming run
(§ 6 of `server_benchmark_to_chat_transfer`), the confirming run is **Tier C** against run 30: one
differing instrument key, not two or more.

#### Report and UI fixes (H1–H4, H7)

- **The report's three P50 lines — model time, turn duration, TTFT — now use the statistical
  median**, the mean of the two middle values for an even count, matching what the Angular score
  card already computed; P90 and maximum stay nearest-rank. **This changes a published figure for
  every run re-rendered from now on**: run 30 itself re-reads median model time as 22,283 ms where
  the report previously rendered 19,406 ms for the same stored data. It is report-only and folds
  into no index and no comparability key.
- **The per-question tool table gained an `Args` column**, a bounded 80-character single-line
  preview of the call's arguments, with `(pruned)` where the retention sweep had already nulled the
  payload.
- **Disputed Assessments now renders the second reader's stored `comment`**, previously captured
  but not displayed.
- **Band Agreement now opens by stating what the section actually describes**: assessed difficulty
  is a suite-item snapshot, so the section is describing the suite, not the run being read.
- **The admin advisory-flag mask gained `OutOfRubricAccuracyDeduction` (512) and
  `AnswerFramingOpener` (1024)**, which `BenchmarkRunFinalizer.AdvisoryFlags` already carried on the
  stored answer — the mask that renders the Run Integrity Notice had not been widened to match, so
  the notice had been counting three flagged answers while naming only two questions.

#### The tool-call log export

A new admin-only `GET runs/{id}/tool-call-log`, returning `text/markdown` and downloadable from the
run detail page as **Tool-call log**, covers every answer of the run: the per-call table, plus per
call the full arguments, the error, and the first 600 characters of the result (from harness 25, its last 240 as well), with
`(pruned by retention)` markers wherever the sweep nulled a payload. Payloads render inside fenced
code blocks rather than table cells, so no escaping can corrupt them. It loads the run's answers
with their tool calls included, which the run-detail endpoint deliberately does not.

**Why it exists**: the run-30 analysis had to leave several questions undetermined for want of the
stored arguments and results. The export settled every one of them within minutes of shipping —
including a `wiki_view` resolution defect that no amount of report-reading across six prior runs
had found.

#### The detector widening (H3)

`BenchmarkArtifactScrubber.AnswerFramingRegex` now admits `both` and `every` as objects. It remains
**detect-and-count only** — the matched text is never removed, because scrubbing would replace the
very text the assessor grades and would move `ScoringMethodVersion`.

#### The tool changes

- **`SourceCodeService.FindDefinition` builds its patterns once per call** and gates each line on a
  literal `Ordinal` `Contains` before any pattern runs against it; the output is byte-identical for
  every `kind`, and a rendered-output test pins that. On run 30 this method cost 1,338–2,265 ms per
  call — **8,806 ms of the run's 10,544 ms of tool time from 6 % of its calls** — and a live chat
  turn pays the identical cost.
- **`WikiService.GetArticle` gained the ordered resolution branches**: request normalization
  (including the `.md`/`.txt`/`.html` extension tolerance), an exact path-form match against a
  stored `relpath`, then title-equality collection with a disambiguation payload for two or more
  hits, the resolved article for exactly one, and the prior top-scoring-hit behaviour — now scoped
  to that last branch only — for none. The result header and `wiki_search`'s snippet headers now
  show the article's repository-relative path. The wiki indexer now skips any file whose path
  relative to the wiki root has a segment beginning with `.`.

The tool-limit and index-scope halves of this move **no fingerprint at all**, exactly as the
harness-18 section above already says of `Overseer/appsettings.json` tool limits.

#### What was deliberately not done

No `ChatService.BuildSystemPrompt` prose was edited, and no rung 5, 6 or 7 action was taken.

**H6 — the strictly serial advisory grading stages (9m 19s of run 30's 22m 25s) — is deferred, with
its reason.** Both the verification loop and the second-opinion loop share one
`ApplicationDbContext`, which is not thread-safe, and the verifier's token budget is accounted
sequentially; parallelising either is a scoped refactor and gets its own round.

**The suite-6 rubric repair and the band-drift repair stay deferred to one single deliberate
comparability break**, which must not land in the same round as a verification run: the `#if 0`
group-size divisor in Q16's rubric, the out-of-scope Completeness points, the FORM `(readability)`
labels on all 18 rubrics, and the `BenchmarkDifficultyPrompt` band-drift repair. **N3** — a `section`
that matches no heading returning the whole truncated article instead of its heading list — is
deferred for the reason given above: it changes a contract `wiki_view.md` and
`server_tool_parameter_reference` § 5 both document, so it needs its own pre-declared criterion and
rollback.

### Run 31 Round (2026-09-10) — No Version Bump

The round implementing run 31's analysis. `BenchmarkAssessmentPrompt.HarnessVersion` stays at
`"18"` and `ScoringMethodVersion` stays at **10**: what changed is one tool's section matcher, three
tool guides, one source-indexer allow-list, and two harness scheduling changes. The round moves
**`ToolGuidesSha256` only** — through `wiki_view.md`, `monster_lookup.md` and `wiki_search.md` —
and `CandidateSystemPromptSha256` **must not** move, which a test in `BenchmarkServiceTests`
pins. With the grader roster held at run 31's for the confirming run, that pair is **Tier C**: one
differing instrument key, not two or more.

#### Grading is pipelined with the candidate (H1)

Per-question grading — assessment, claim verification and any per-answer second opinion — used to be
awaited between two candidate turns in the sequential branch. One critical-error second opinion at
`max` idled run 31 for **5 m 13 s between Q5 and Q6** and evicted the Anthropic prompt cache while it
ran (Q6 cache creation 23,034 tokens against ~11,000 typical); second opinion took 57 % of the run's
wall time for four opinions.

Grading now starts as a task and is **not** awaited before the next candidate turn. Each grading task
owns the DI scope its candidate ran in, so no `DbContext` is touched from two tasks at once, and the
pipeline is bounded by **`Benchmark:MaxConcurrentGrading`** (default **2**) so the assessor provider
is not hammered. The candidate never waits on that semaphore. The pipeline drains with a single
`Task.WhenAll` before the run-level stages, every one of which needs the full set of scores. The
`FlaggedPlusSample` sample top-up likewise runs its selected opinions concurrently under the same
bound, each in its own scope with its answer re-loaded by id; "lowest quality score first" remains
the *selection* rule and never governed execution order. The credential-collision path is unchanged
— it already deferred all assessment to after the loop.

**The candidate is still strictly sequential**, and `DurationMs`, `TtftMs` and `ToolTimeMs` are still
measured inside the candidate's own turn, so speed comparability across runs is untouched.

**What a run's timings now mean.** *Assessment Time* and *Second Opinion Time* remain **sums of
stage durations**, and those stages now overlap each other and the candidate, so each sum will
exceed its own wall-clock span and the report's *measured overlap* line will report a large
**negative** overlap. That is the arithmetic reporting a pipelined run honestly, not a defect. No
score, index, integrity bucket, run status or comparability key reads either figure. A run's
`TotalDurationMs` still measures the wall clock, which is the figure that should fall.

#### The candidate request carries the segmented prompt (H2)

`ChatService` has built the system prompt in three cache segments — frozen prefix, session prefix,
volatile suffix — since the prompt-cache work, but the benchmark passed only the flat string, so the
25,682-character prompt was written to the Anthropic cache on **every question**: $0.79 of run 31's
$1.35 candidate cost was cache write. The candidate `AgentRunRequest` now carries `FrozenPrefix`,
`SessionPrefix`, `VolatileSuffix` and `SegmentedPrompt`, built through
`BenchmarkCandidatePromptOptions.BuildSegmentedSystemPrompt` under the same
`PromptCacheSettings:EnableSegmentedPrompt` gate `ChatService.BuildSystemPrompt` uses.

`SystemPrompt` stays the flat string and `CandidateSystemPromptSha256` still hashes it, so **the
instrument does not move**: the segments concatenate to that string byte for byte, and a test asserts
that concatenation for the default options and for `verboseMode: true`. Only the Anthropic provider
reads the segments today; Google's stable-prefix caching and OpenAI's automatic caching key on the
byte prefix, which this does not change. In a benchmark the volatile suffix is empty — there is no
wiki context — and the provider already skips an empty block.

**This was a benchmark-side defect only.** Live chat has always sent the segmented prompt, so a
run's cost and cache-read share were never representative of chat on this axis; a comparison between
a pre-round and a post-round run's candidate cost is not a model result.

#### `wiki_view` section matching (T1)

`WikiService.ExtractMarkdownSection` matched a `section` by case-insensitive equality on the whole
heading text, and 12.7 % of the GnollHack wiki's headings (1,192 of 9,367) carry an emoji prefix — so
`section: "Elbereth"` could not reach `## 🔮 Elbereth` and the tool returned the whole article
truncated at 10,000 characters instead. Seven occurrences across runs 30–31; Q4 of run 31 alone cost
277K input tokens and 8 model calls to it.

Matching is now two passes: exact case-insensitive equality first, then — only if no heading matched
exactly — equality after normalising both sides, stripping every *leading* character that is not a
Unicode letter or digit and collapsing internal whitespace runs. Stripping is leading-only and the
exact pass runs first, so an article with both `## Notes` and `## 📝 Notes` still answers `Notes`
with the exact one.

The section-miss line now carries the article's headings, in document order and as written so one
can be copied straight back, `; `-separated and capped at 600 characters:

```
[Section 'X' not found in article. Headings: ℹ️ Overview; 📝 Engraving Mechanics; 🔮 Elbereth; …. Returning full text.]
```

The whole article still follows it, so the documented contract — a section that matches no heading is
not a miss — is kept; the line only adds information. This is run 30's deferred **N3** in its
non-breaking form. `nethack_wiki_view` is **not** changed and still matches exact titles only.

> **Extended in the Harness Version 41 round**: on an article longer than the result cap, the line ends
> *"Showing the first M of N characters; call wiki_view again with one of the headings above as
> section."* and only the start of the article follows, landing at exactly the cap — in `wiki_view` and
> `nethack_wiki_view` alike. See § *Harness Version 41 Updates*.

#### The monster-page template in the guides (T2)

`monster_lookup.md` warned about "the difficulty number" without naming the label the model actually
sees on the page, and on run 31 Q14 reported Master Kaen as level 40 — his difficulty rating — where
he is level 25. Measured on 539 of 624 wiki monster pages, the template is a `## Level N …` header
followed by a `Hit dice: M` line. Both `monster_lookup.md` and `wiki_search.md` now say so: the
header number is the difficulty rating, `Hit dice` is the level, and `get_monster_stats` is the
fallback when the level is needed and only the header is present. Guide text only — no code change,
and `ToolGuidesSha256` moves.

#### `winprocs.h` reaches the source index (C1)

`SourceCodeService`'s platform-header heuristic excludes any `win*.h`, sparing only `wintype.h`. That
also excluded `include/winprocs.h`, so `search_definitions("window_procs")` returned nothing for a
struct that exists. The heuristic now spares `winprocs.h` as well, with both comparisons
case-insensitive. This moves **no fingerprint** — `SourceCodeHeadSha` is the repository's Git HEAD,
not a description of what the indexer kept — so a run before and after this change reports the same
`SourceCodeHeadSha` over different index contents.

#### The detector widening (H3)

`BenchmarkArtifactScrubber.AnswerFramingRegex` reported 1 answer-framing opener on run 31 where a
hand count found 4. The three it missed all made the claim **about the sources** rather than about
the model, so the pattern gained two alternatives: one with a source noun as the sentence's subject
(*"The wiki has this well documented."*), one with it as the object after the sufficiency word
(*"This is well covered by the wiki."*), the second insisting on that noun precisely so it does not
claim ordinary prose. It remains **detect-and-count only** — the matched text is never removed,
because scrubbing would replace the very text the assessor grades and would move
`ScoringMethodVersion`.

#### What was deliberately not done

No `ChatService` prose was edited and no rung 5, 6 or 7 action was taken. **T4 — the answer-framing
prompt half — is a triggered rung-7 candidate that is deliberately deferred**: the rule's threshold
(3 or more openers on two consecutive runs) is met, but the undetected openers scored 100 on
Conciseness, `_policy.md` already forbids the form, and no measurable quality cost motivates the
edit. The detector is widened so the count stays honest, and the trigger is recorded in
`server_benchmark_to_chat_transfer` § 11.

**The grader roster is frozen at run 31's for the confirming run** — assessor Gemini 3.7 Flash @
`high`, second opinion GPT-5.6 Luna @ `max` blind on `FlaggedPlusSample`, verifier GPT-5.6 Luna @
`max` — so that only `ToolGuidesSha256` moves across the pair.

**S1 (Q18) and S2 (Q3) join the deferred single suite-6 rubric repair**, which must not land in the
same round as a verification run.

### Run 32 Round (2026-09-10) — No Version Bump

The round implementing run 32's analysis. `BenchmarkAssessmentPrompt.HarnessVersion` stays at
`"18"` and `ScoringMethodVersion` stays at **10**: nothing a run records changes shape, and no
candidate-side input moves — `CandidateSystemPromptSha256` and `ToolGuidesSha256` both stand still.
The one expected effect on a run's figures is that fewer second opinions are lost, so agreement
coverage may rise; that is the grading stage succeeding more often, not a change in what it measures.

#### Second-opinion parse recovery (H1)

Run 32 lost 3 of 5 GPT-5.6 Luna second opinions at `max` to JSON parsing, and the stage ran
26 m 33 s for two usable verdicts while the run looked stuck. Three changes bound that:

- **Balanced extraction.** `BenchmarkJsonExtractor.Extract` still prefers a fenced JSON block, but
  outside a fence it now returns the first *complete* JSON object or array in document order, found
  by running a `Utf8JsonReader` (trailing commas allowed, comments skipped) from each `{` or `[`. A
  bracketed word in prose before the object (`[Rubric 2]`) no longer wins, and text after the object
  no longer rides along. The old first-to-last bracket span is the last resort, so a malformed object
  still reaches the parser and its error is the one recorded.
- **Timeout and one re-ask.** `RunSecondOpinionCoreAsync` mirrors the claim-verification path: a
  linked cancellation after **`Benchmark:SecondOpinion:TimeoutSeconds`** (default **900**; set to
  600 in `appsettings.json` from the run-34 round), and on a
  parse failure one JSON-only re-ask (**`Benchmark:SecondOpinion:ParseRetryEnabled`**, default
  `true`) inside the request's existing two-model-call budget. The re-ask's tokens and duration are
  added to the answer's `SecondOpinion*` figures and to usage. A timeout is recorded in
  `SecondOpinionError` exactly like a parse failure (`Second opinion timeout exceeded (N s).`); a
  cancel of the run itself still cancels. 900 s rather than the verifier's 300 s because run 32's
  healthy `max` calls took about 5 minutes each; the ceiling is there to stop a hung call, not a slow
  one.
- **The raw head is kept.** An unusable verdict's `SecondOpinionError` carries the failure message,
  then ` | raw: ` and the first 600 characters of the model's last response, newlines collapsed,
  under the column's 2048-character cap — so the next parse failure can be read from the record. No
  new column.

#### The measured-overlap line (H2)

With grading pipelined behind the candidate (run-31 round, H1), the summed stage durations can
exceed the wall clock, and `FormatDuration` rendered the negative residual field by field as
`-1.-1s`. It is now sign-aware, and a negative residual gets its own sentence: *"the summed stage
durations … exceed the wall clock by 16m 1s (961,135 ms) — grading stages ran concurrently with
candidate answering."* A non-negative residual keeps the original wording.

#### The detector widening (H3)

`AnswerFramingRegex` reported 1 answer-framing opener on run 32 where a hand count found 3. Its
"clear answer" alternative now admits *gives / provides / offers* beside *has / is* (*"This gives a
clear answer already."*), and a new interjection-led alternative claims *"Good — I now have a clear
picture of …"*. Both carry non-matching controls in the tests (*"This gives the player a clear
advantage."*, *"Good — the sword is cursed."*). Still **detect-and-count only**.

#### Dot-directories leave the source index (H4)

`SourceCodeService`'s file read (then `IndexRepository`, now `ReadFiles`) skips any file whose path relative to the repository root
has a segment beginning with `.`, the same test `WikiService` applies to the wiki, and logs the
skipped count once per pass. Run 32's Q16 surfaced a Visual Studio cache file
(`win/win32/xpl/…/.vs/…/HierarchyCache.v1.txt`) in a `filenames_only` search; it was the only such
file on disk. The indexer is shared, so the NetHack source skips dot-directories too. This moves
**no fingerprint**: `SourceCodeHeadSha` is the repository's Git HEAD, not a description of what the
indexer kept.

> **Extended in the Harness Version 20 round**: the same method (renamed
> `IsUnderExcludedDirectory`) also skips any segment equal to `bin` or `obj`, case-insensitively —
> see § *Harness Version 20 Updates* for the 483-file measurement this caught.

#### The run-progress dialog question list (H5)

The dialog's question list (`.run-question-list`) no longer has its own height cap and scroller; the
dialog body is the only scroller. `.job-item-list` keeps its `20rem` scroller everywhere else.

> **Refined in the Harness Version 41 round**: this holds for the dialog's narrow, one-column layout.
> From `60rem` of dialog content width the list sits in its own right-hand *Questions* column, which
> scrolls on its own while the overview column stays in view — see § 1, **Run Progress Dialog**.

#### What was deliberately not done

No `ChatService` prose was edited and no tool guide was touched. **The `_policy.md` opener wording
(run-32 T2) is deferred one round**, so the prompt hash and tool guides stay still while the grader
roster moves; the detector is widened now so the next count is honest. The `Praying.md` precision
paragraph (T1) is made in the GnollHack wiki repository's own session.

**The grader roster does move before run 33, by operator decision**: the second-opinion and
claim-verifier configurations (both GPT-5.6 Luna) go from `max` to one chosen thinking level (`high`
recommended). Those are **two** Instrument keys, so run 33 is below Tier B against run 32 and verifies
this round's countable criteria only; the first agreement and verifier figures at the new level are
a baseline, not a comparison.

### Multi-Run Replicate Sets (Harness Version 14)

Four consecutive runs reproduced the same Completeness gap, and the harness still could not say whether any single figure would survive a re-run. A one-run result mixes the thing being measured with the noise of measuring it once, and no amount of care in the report separates them. Replicate sets do.

The statistical method is documented in full in **[`ai-benchmark-multi-run.md`](ai-benchmark-multi-run.md)**; this section covers the machinery.

#### Series: N runs of one identical request

`BenchmarkRunSeries` is a launched series — *N* executions of one validated `StartBenchmarkRunRequest`, run **strictly one at a time**. `StartBenchmarkRunRequest` gains `RunCount` (default `1`) and `AllowCapWait`; a `RunCount` of 1 is the pre-multi-run path exactly, creating no series row and no group.

- **Sequential is not merely a constraint.** `BenchmarkRunManager` permits one run at a time, so a series could not overlap members even if it wanted to. It is also correct: the report already calls this timing mode *"Sequential (comparable speed)"*, and replicate speed measurement is only meaningful when every member ran under the same contention.
- **One launch path.** `BenchmarkRunLauncher.CreateAndLaunchRunAsync` owns every validation the single-run endpoint used to perform inline, and both `POST runs` and the orchestrator call it. Two copies of that validation would drift, and the drift would show up as a series whose members were admitted under different rules — precisely what a replicate set may not be.
- **`RunCount` is bounded by the live configured `MaxRunsPerDay`, never by a constant.** Raising the series ceiling and raising the daily spend cap are then the same action. A series may never be a way around the cap.
- **The cap is a rolling 24-hour window**, not a calendar day, and `GET runs/limits` reports it the same way `CanSpendAsync` counts it. `BenchmarkComplianceGuard.GetLimitsAsync` is the single owner of that arithmetic; no caller re-derives it, because a client that computed "today" as midnight-to-now would disagree with the guard that actually refuses the run. The arithmetic works out exactly: a series of *N* = `MaxRunsPerDay` launched from an empty window passes, because the guard tests the count *before* creating each run and the last member sees *N* − 1.

**Status, stop reasons and resume.** Status is `Pending | Running | WaitingForCap | Stopped | Completed | CompletedWithErrors | Cancelled | Failed`, with `StopReason` ∈ `MemberFailed | RunCapReached | SpendDenied` set whenever the status is `Stopped`. A cap denial either parks the series in `WaitingForCap` with a bounded, cancellable retry (`AllowCapWait`) or stops it resumably. A member failure stops the series and **keeps the completed runs**. Cancellation cancels the in-flight member through the run manager — so the run's own finalisation path runs rather than being bypassed — and `Cancelled` is terminal and **not** resumable: the operator said stop, which is a different statement from a series that halted on its own.

`POST runs/series/{id}/resume` continues from `CompletedRunCount + 1`, and:

- **It works after a process restart.** The orchestrator is transient in-memory state; the series is a row. Resume reconstructs everything from the row, and `ReconcileOrphanedSeriesAsync` moves any series left `Running` by an unclean shutdown to `Stopped` at startup, so the Continue button appears instead of the row sitting in a state nothing is advancing.
- **The instrument guard refuses by default.** The series records member 1's `CandidateSystemPromptSha256`, `ToolGuidesSha256` and `KnowledgeBaseHeadSha`. Resume recomputes all three and **refuses when any has moved, naming which** — a replicate set whose members straddle a deployment is not a replicate set, and the failure is silent: every downstream statistic would still compute, confidently, over incomparable runs. An explicit `acknowledgeInstrumentChange` override continues and marks the series, which forces the auto-created group to **Tier C**, making pooling impossible by construction rather than by discipline.
- Resume is refused for `Cancelled`, `Completed` and `Failed`, goes through `BenchmarkRunManager.TryStart` like every other launch (so pressing Continue twice cannot double-start a member), and re-checks `CanSpendAsync()` first: a resume is a new run and is capped like one.

On completion with two or more successful members, a `BenchmarkRunGroup` is created automatically, named `<Suite> · <Model> · <date> · R=<n>` and analyzed at once, with its tier **resolved from the runs and asserted** rather than assumed. A series is Tier A by construction — but "by construction" is an argument, and the whole point of the tier machinery is that the argument is checked. Any disagreement that is not an acknowledged instrument change is logged as a harness defect.

#### Comparability tiers: what may be computed over which set

`BenchmarkComparabilityKey` extracts the keys from a run and resolves a set's tier. This is the guard against this feature's worst failure — a confident pooled index computed over runs that were never comparable.

| Tier | Meaning | Pooling |
|---|---|---|
| **A — Replicate** | Every key matches: suite **and every question's item revision**; the full candidate specification and prompt options; all three instrument hashes; harness and scoring-method versions; scoring profile **and its canonical scoring-semantics signature**; assessor, second-opinion and claim-verifier configurations; per-question budgets **(tool-call budget, iteration cap, model-call cap and question timeout, all four bands)**; question parallelism | **Yes** — the only tier at which a pooled index is sound |
| **B — Quality-comparable** | Tier A relaxed on question parallelism and the pricing snapshot, which affect speed and cost only | Quality yes; **speed and cost aggregates carry a degraded flag** |
| **C — Cross-condition** | Candidate identical, exactly one instrument key deliberately moved | **Never.** Such a set is two groups, and the tool's job is to *compare* them |
| Below B | The runs measure different things | No aggregate over them means anything |

The scoring profile is keyed by its **canonical scoring-semantics signature** (see § 9), not its
raw snapshot and not its id alone, because scoring method 8 edits the default profile in place and
because a non-semantic field inside that snapshot — the profile's name, its default flag, or its
timestamps — must not be able to end a comparable series by itself. Item revisions are keyed
because a rubric edit changes the answer key — which is exactly what the Rubric Gap Author does on
purpose.

The resolver returns, for a set that fails a tier, **which keys differ and on which runs**. A boolean verdict with no reason is unusable in a dialog or a bug report, so the reasons travel to the UI, into the group's `TierReasonsJson`, and into the copyable diagnostics.

**Enforcement**: a group below Tier B **cannot be persisted**, and Tier C requires an explicit `crossCondition` flag. These rules live in the controller rather than the UI, because the UI is not the thing that must not be bypassed.

#### Groups, analysis and the report

`BenchmarkRunGroup` ↔ `BenchmarkRunGroupMember` is many-to-many: a run may sit in several analysis groups — a baseline run belongs both to its own replicate set and to the cross-condition pair it anchors — while belonging to at most one series. `BenchmarkGroupAnalysis` persists a computed result with its member run ids and versions, so a group report stays reproducible after a run is deleted or the membership changes. A group whose membership moved since its last analysis, or one of whose members was re-run in place after it (`RerunCompletedAtUtc`), is **badged stale rather than discarded**: a stale analysis is not wrong, it is a correct statement about a different set of runs and answers.

`BenchmarkGroupStatistics` is pure arithmetic — no I/O, no AI. `BenchmarkGroupReportBuilder` renders it as Markdown with **no AI-written synthesis**: every figure is reproducible arithmetic, which is what makes the report usable as an instrument rather than as another opinion. `GET runs/groups/{id}/report` mirrors `GET runs/{id}/report` exactly, and is built from the **persisted analysis** rather than recomputed.

Two points the report and the UI both state explicitly, because both are misread otherwise:

- **The item-sampling interval does not shrink with *R*.** The two variance components answer different questions and are always rendered separately; under statistics method 2 they are diagnostics beside the bootstrap interval, under method 1 they were then combined. Reproducibility SE = SD(run indices)/√*R* answers *"would a re-run move this?"* and **does** shrink with *R*. Item-sampling SE answers *"would a different set of questions move this?"* and **does not**, because every run uses the same items. A reader who expects it to shrink will report the code as broken.
- **Multi-run cannot separate candidate noise from grader noise.** Run-to-run variance mixes the two, because each run produces a new answer graded once. Separating them requires re-grading identical answers (`SecondOpinionMode = All`, or a re-assessment pass); `FlaggedPlusSample` is the partial answer. Without this stated, an operator will attribute item instability to the model when it may be the grader.

Per-item differences in a group comparison are **exploratory, under Benjamini–Hochberg FDR control**, and labelled as such everywhere they appear. Eighteen simultaneous item tests without correction would manufacture findings.

**Groups are analyzed when they are created.** A manual create of a Tier A or Tier B group, the group a completed series creates, and each per-suite group a battery with two or more runs per suite creates (before the battery composite) are analyzed on the server at once, through `BenchmarkGroupAnalysisService.TryAnalyseNewGroupAsync`, so a group's card shows its index, speed and cost without a second action. A Tier C group is not analyzed; it is compared. An analysis that fails or is refused is logged and never fails the create, the series or the battery run. The latest analysis's headline figures (`HeadlineIndex`, `HeadlineHalfWidth`, `HeadlineSpeedIndex`, `HeadlineCostPerRun`) are stored as columns of `BenchmarkGroupAnalysis`, so the group list shows them without reading the result JSON; migration `GroupAnalysisHeadlines` backfilled them from the stored results.

**Suggested groups.** `GET runs/groups/suggestions?suiteId=` clusters the suite's newest 300 settled runs (`Completed`, `CompletedWithLimits`, `CompletedWithErrors`) by their full comparability key hash and returns the clusters of two or more runs that resolve Tier A and that no existing group equals or contains, newest first, at most 20. Multi-Run Analysis shows them as *Suggested groups* cards: *Create group* creates and analyzes one in a click, and *Dismiss* hides it in this browser. Suggestions are never created automatically, because overlapping clusters would multiply groups. Creating a group whose member set equals an existing group of the suite is refused (*Group #12 already holds exactly these runs.*, with `duplicateOfGroupId`), and the preview says so before the create.

**Names.** A group needs no name. When none is given the server stores `Suite · Model · yyyy-MM-dd · R=n` (`BenchmarkRunGroupNames.Default`, at most 256 characters), the same form the series and battery groups get; a typed name over 256 characters is refused. The UI has no name field: a card's title is the model and its prominent line is the member runs, and a name someone typed in the past shows as a caption (`NameIsGenerated` false).

**Statistics method 2.** Every Multi-Run Analysis analysis since 2026-10-25 records `StatisticsMethodVersion = 2` (absent or null is method 1, and a stored analysis is never rewritten). Its combined 95 % index interval is the percentile interval of a crossed (pigeonhole) bootstrap over runs and questions, and the reproducibility and item-sampling standard errors are diagnostics beside it rather than terms added in quadrature, because both contain the residual term. Its comparison has the difficulty-weighted index difference as the primary estimand, with a paired bootstrap interval, a bootstrap p and the minimum detectable difference, and keeps the question-level tests as secondary; an item without a variance estimate is untestable rather than significant. Method 2 covers the group analysis, the comparison, the group report, the analysis dialog and the model batch result; the battery composite, Model Comparison and the run report's paired tests still compute method 1. The full statement is in [`ai-benchmark-multi-run.md`](ai-benchmark-multi-run.md) §§ 5, 8 and 12.

#### What the group report adds: per-run scores, TTFT, model calls, the reproducibility interval

`BenchmarkGroupReportBuilder` numbers its sections with a running counter, so the references below
(§2.1, §4, §5, §7) are **that report's own headings**, not this document's:

- **§2.1 — the reproducibility SD's own interval.** Beside the point estimate, the report states the
  reproducibility standard deviation's own 95 % confidence interval on σ itself, from the
  χ²(*R*−1) distribution, tabulated for *R*−1 = 2 through 19 (*R* = 3 through 20). Null below
  *R* = 3, where there is no SD to bound, and null above *R* = 20, where the warning it carries no
  longer applies. At *R* = 3 the upper bound is roughly **6.3×** the point estimate, so **two
  groups' SDs are not comparable point estimates**: a set reporting an SD ten times another's can
  have an interval that overlaps it completely, and a reader who compares the bare numbers will
  conclude the instrument became ten times less reproducible when nothing measurable did.
- **§4 — per-run scores, and two kinds of unstable item.** The Per-Item Statistics table gains a
  **Per-run scores** column rendering each item's scores in run-id order (e.g. `25 / 97 / 97`),
  with that order stated once under the table; an item whose score and run-id vectors disagree in
  length renders `—` rather than a mispaired list. Unstable items split into two kinds: **unstable
  because the critical-error ceiling tripped in some runs and not others** (critical-error rate
  strictly between 0 and 1 — the SD is the ceiling moving rather than a score earned differently,
  and the item's Accuracy mean sits well above its total mean), rendered `unstable — ceiling`; and
  **unstable with a critical-error rate of 0**, earned on the rubric itself. The two look identical
  in the table without this split and are entirely different problems — a rubric that cannot
  decide a borderline case, versus an answer that genuinely varies.
- **§5 — pooled time to first token.** A pooled TTFT line (P50 / P90 / max) sits beside the pooled
  model-time line, over its own answer count — kept separate from the model-time count because TTFT
  is nullable where model time is not. This is the latency a chat user actually waits through; a
  production speed claim rests on this line, not on model time, which a thinking-heavy
  configuration can dominate without moving TTFT at all.
- **§7 — model calls, and the claim verifier's yield as arithmetic.** Beside the tool-call block,
  the report carries total and per-run **model calls**, with the point that **input cost tracks
  model calls, not tool calls**: every model call resends the whole conversation, so two tools
  batched into one call pay the input once and the same two tools in two calls pay it twice. Where
  claim verification ran, a Claim Verification Yield block reports cost per claim checked, cost per
  refutation (stated as "this ratio does not exist" when there were no refutations, rather than as
  a zero or an infinity), and the indeterminate share.
- **§1.1 correction — the *Chat Prompt Under Test* batching line is now three-way.** `Disabled` and
  `OnRequest` each name the override file they select (`_policy_parallel_disabled.md` /
  `_policy_parallel_on_request.md`); **`Enabled` selects no override file, and the batching
  guidance already in `Overseer/ToolGuides/_policy.md` applies unchanged.** The line previously
  claimed `Enabled` selected `_policy_parallel_on_request.md`, which is prompt text the prompt
  never contained.

Every field above is computed from data the run already stored — no migration, no backfill.
Because the statistics live in the persisted `BenchmarkGroupAnalysis.ResultJson` rather than being
recomputed on every read, **a group analysis computed before these fields existed still renders
the new lines as `—`, not as a missing section, until Run Analysis is pressed again.** An absent
value renders as an em dash rather than as a zero deliberately: a stale analysis reporting "0
model calls" would be a false statement about a run that made calls nobody has counted yet.

### Harness Version 19 Updates

*2026-09-10.*

Prompted by a count nobody had audited: of the five critical errors ever published on the Claude 5
Sonnet series, **three were the grader's mistake rather than the model's** — run 28 Q3 (the rubric
quoted `objects.c` macro *arguments* as player-visible values), run 31 Q18 (erosion on attack, which
is the game's own code, proven against `src/engrave.c`), and run 35 Q1 (*"Immune to lycanthropy"*,
which is `src/attrib.c:117` and `Races/Gnoll.md:25`). A critical error caps quality at 25 regardless
of the four levels, so it is the single most consequential judgement in the assessment prompt, and
on run 35 the *blind* second opinion agreed with the false verdict — meaning the existing
second-reader safeguard does not catch this class at all. The harness already owns a model whose
whole job is checking a claim against the game's source and wiki, and it was never pointed at the
one claim that costs the most to get wrong.

`ScoringMethodVersion` stays at **10** — nothing here changes a score, a cap, an index or a run
status — but `BenchmarkAssessmentPrompt.HarnessVersion` moves to **19**, because the assessment
prompt's own text changes, a run records a new count, and two tool contracts move
`ToolGuidesSha256`. A run stamped 19 therefore differs from a run stamped 18 on **two** instrument
keys (`HarnessVersion`, `ToolGuidesSha256`) and not on `CandidateSystemPromptSha256`: `_policy.md`
is untouched and per-tool guides are not inlined into the candidate prompt.

- **Critical-error quotes are adjudicated on the claim-verifier pipeline.** The per-answer
  verification dispatch, and the post-run pass that backfills it, now also fire when an answer
  carries `CriticalError` with a non-empty `CriticalErrorQuote` — not only when it has unverified
  or disputed claims. The quote is inserted at the head of the claim list, the verifier prompt
  gains a `CRITICAL ERROR ADJUDICATION:` preamble telling it that the first claim was marked a
  confidently asserted material falsehood and that *a claim absent from the rubric is not thereby
  false*, and the assessor's own accuracy evidence is handed over as the counter-claim (previously
  emitted only for a disputed verdict). The quote is deliberately **not** written to
  `UnverifiedClaimsJson` or `UnverifiedClaimCount`: that column means "claims the assessor could
  not adjudicate", and the quote is the opposite. It is carried in the prompt only and matched back
  by the verifier's verbatim echo, exactly as an unverified claim is. Cost is roughly one verifier
  call per critical error — measured well under $0.10 per run at the current roster.
- **`BenchmarkAnswerFlags.ContestedCriticalError` (2048) and `BenchmarkRun.ContestedCriticalErrorAnswerCount`.**
  Set when the quote's own verdict comes back `Supported` — the parser having already demoted a
  citation-less Supported to Indeterminate, so a supported verdict always carries a citation. A
  `Refuted` or `Indeterminate` verdict sets nothing. The flag joins `BenchmarkRunFinalizer`'s
  `AdvisoryFlags`, so it counts under `AdvisoryFlagAnswerCount` and **never** moves the clean count,
  the run status, the cap or any index. `ClaimVerificationJson` already stores every verification
  including this one, so no new column records the verdict itself. The count reads as *not recorded*
  rather than zero on any run before 19.
- **The flag says *contested*, never *overturned*, and every surface that prints it says so.**
  Report § Run Integrity carries a `Contested Critical Errors:` line naming the questions, the
  Advisory Flags breakdown gains `contested critical errors: N`, § 5 Issues reads
  *"Contested critical error (advisory, changed no score)"*, and the synthesis footer counts them
  beside refuted claims and disputed verdicts. The run detail's Run Integrity Notice and the
  diagnostics `--- INTEGRITY ---` line agree with all of it, and the per-answer badge carries the
  same wording. The reason for the insistence is symmetrical to the standing verifier caution,
  which by run 35 stood at seven recorded instances of the verifier being wrong — in both
  directions, a confident refutation of a true claim and a confident support of a false one — so
  **both verdicts are advisory evidence, and a human reads the cited code path before anything
  rests on either.** The synthesis prompt is additionally told, for each such answer, *"do not
  describe this answer as fabricating it"* — the one place the flag changes what a model is told,
  because the synthesis had previously narrated a spurious critical error as a fabrication.
- **Assessment prompt § 5 CRITICAL ERROR gains one sentence.** *"A claim the rubric does not mention
  is not thereby invented. Mark criticalError only for a claim the rubric's ground truth or your own
  verified knowledge contradicts; a claim the rubric merely omits belongs in `unverifiedClaims`
  (section 7), where the harness checks it against the source."* This is the failure mode all three
  spurious errors shared, and § 7 is the route that already existed for it.
- **Two source-tool contract fixes.** `source_code_view` **defaults `start_line` to 1** when neither
  it nor `search_term` is given, instead of failing the call: its schema had always listed only
  `file` as required and described `start_line` as optional, while the handler returned
  *"Missing start_line or search_term parameter"* and the tool guide documented `start_line` as
  **required** — three statements, two of them wrong, and a model that followed the schema paid a
  failed tool call for it (run 35's only failed call). Schema and guide now agree with the code.
  `get_function_definition`'s **miss payload** stops being information-free: it still opens with the
  service's own `No definition found for '<name>' of kind '<kind>'.` — which is what a reader and
  the diagnostics skill match on — and then names, from one bounded `filenames_only` probe (max 3
  files, 1,000 characters, non-regex, case-insensitive, exceptions and `Error:`-prefixed content
  swallowed into "no hit"), where the identifier occurs with match counts, or states that it does
  not occur in the indexed repository; then always the guidance that a struct member, function
  pointer or macro alias has no extractable body under that name and is read with
  `source_code_search` (with `context_lines`) or `search_definitions` instead. The whole payload is
  capped at **600 characters** — every tool result is re-sent to the model on each subsequent round
  of the same question, so a verbose miss is paid once per remaining round — and the builder sits
  inside a `catch` returning the bare sentence, which is therefore the resolver-defect payload
  rather than the ordinary-miss one. Both changes move `ToolGuidesSha256` and nothing else a run
  records.
- **Two instrument lines the run record already supported and no surface printed.** Each
  per-question tool-budget line gains `, tool rounds: R (X.X calls/round)`, counted as the distinct
  `IterationIndex` values across the answer's per-call rows, with a matching run-level **Tool
  Rounds** line in the Tool Usage Profile; and the run detail's Tool Usage Profile gains the
  three-way **outcome split** (`N succeeded, N failed, N refused by budget`) summed over the
  answers. Both obey the same null rule as every harness-17 column: **omitted, never zero**, when
  the answer has no per-call rows — and the outcome split is withheld entirely unless *every* answer
  that made a tool call has recorded outcomes, since a partial sum would read as a run-wide figure
  while silently omitting the answers it could not see. Rounds are what separate "many calls" from
  "many serial round-trips" as the cause of a question's latency, which is the measurement the
  standing serial-rounds observation has been waiting on.
- **The answer-framing opener detector widened again**, after under-counting against a hand count on
  seven consecutive runs: `fully` joins the source-as-subject sufficiency alternation,
  and the *"here's the …"* tail gains a second form — a sufficiency word inside the first sentence,
  then a sentence boundary, then the tail — which catches run 35's Q2 (*"covers it fully. Here's the
  breakdown"*). The tail branch still **requires** a sufficiency clause, because `_policy.md:11`
  forbids opening with the act of finding rather than with a lead-in to substance; a negative test
  guards the distinction. Detection only, as since harness 18: the text is not removed, because it
  is exactly what production chat sends.
- **Grader roster of record**, unchanged by this round and to be held still through the confirming
  run: assessor **Gemini 3.7 Flash @ `high`**, second opinion **GPT-5.6 Luna @ `high`**, claim
  verifier **GPT-5.6 Luna @ `high`**. Run 35 closed the Claude 5 Sonnet candidate series, so the
  confirming run opens a **new candidate series** and is a baseline rather than a comparison — the
  instrument criteria above are properties of the harness and the tools and verify whatever the
  candidate is, while every quality, latency and cost reading is the new model's first figure. Which
  is precisely why the graders must not move with it.

`ContestedCriticalErrorAnswerCount` is one added `int` column with a default of 0
(`AddContestedCriticalErrorAnswerCount`); nothing else needed a migration, and no figure is
backfilled.

### Harness Version 20 Updates

*2026-09-11.*

Prompted by run 36 (GPT-5.6 Sol, the first candidate on the new series): two of the run's two
refuted claims and its one out-of-rubric Accuracy deduction were **all three wrong**, and each was
checkable on disk. The claim verifier refuted a fear-spell saving-throw claim citing the wiki's
general skill-modifier table, when `src/zap.c:949` (plus the shared code at `:772`, `:815`, `:850`)
applies an *extra* per-skill-level penalty on top of that table that the page never states. It
refuted a −4 magic-cancellation claim about the touch of death citing a monster data table's `mcadj`
field, when the code that actually applies the penalty is `src/mcastu.c:793`. And the assessor's own
out-of-rubric deduction — that an experience-level-dependent prayer-timeout claim was wrong — was
itself wrong: `src/rnd.c:200` shows `rne`'s cap rising with `u.ulevel` past level 15. In every case
the grader cited a table or a secondary text instead of the code that computes the effect, and
nothing in the harness had ever told it not to. Run 36 also measured, at rung zero, that 483 of 781
candidate files under the GnollHack source's four target directories are git-ignored `bin`/`obj`
build output, indexed as game source since at least 2026-09-09.

`ScoringMethodVersion` stays at **10** — nothing here changes a score, a cap or an index —
but `BenchmarkAssessmentPrompt.HarnessVersion` moves to **20**, because the claim-verification
prompt's own text changes, a run records a new advisory count, and three tool guides move
`ToolGuidesSha256`. A run stamped 20 therefore differs from a run stamped 19 on **two** instrument
keys (`HarnessVersion`, `ToolGuidesSha256`) and not on `CandidateSystemPromptSha256`: `_policy.md` is
untouched and per-tool guides are not inlined into the candidate prompt.

- **The claim-verification prompt gains instruction 3a.** *"A claim about how a spell, attack or
  effect is computed is checked in the code that implements it — the case or function that applies
  the effect — not only in a data table (`src/monst.c`, `src/objects.c`) or a wiki page. A table or
  page that omits a term does not refute a claim that names the term; a Refuted verdict needs code,
  or a wiki statement, that contradicts the claim."* This is the shape both run-36 refutations
  shared, and the seventh, sixth and earlier standing verifier-caution instances before them.
- **The out-of-rubric Accuracy deduction is adjudicated on the same pipeline.** When an answer
  carries `OutOfRubricAccuracyDeduction` (512), `BenchmarkService.ExtractOutOfRubricBasis` reads the
  assessor's own accuracy evidence for the text after the `Not in rubric:` marker, up to the first
  sentence end or line break and capped at 600 characters, and submits it to the claim verifier as
  an adjudication claim — after the critical-error quote when an answer carries both (quote first,
  basis second), alone otherwise — under a new `OUT-OF-RUBRIC DEDUCTION ADJUDICATION:` preamble. The
  basis is the **assessor's** statement, not the answer's, so its verdict is excluded from the
  answer's Supported/Refuted/Indeterminate claim counts, from `RefutedClaim`, from the claims handed
  to the second reader, from the synthesis's refuted-claims list and from the report's Refuted Claims
  section — it stays only in `ClaimVerificationJson`, where its citation is the record, and is never
  written to `UnverifiedClaimsJson` or `UnverifiedClaimCount`. `NeedsClaimVerification` covers the
  new case, so the post-run backfill pass reaches it too.
- **`BenchmarkAnswerFlags.ContestedAccuracyDeduction` (4096) and
  `BenchmarkRun.ContestedAccuracyDeductionAnswerCount`.** Set when the basis's own verdict comes back
  `Refuted` — the statement the deduction rests on is false. `Supported` or `Indeterminate` clears
  it. The flag joins `BenchmarkRunFinalizer.AdvisoryFlags`, so it counts under
  `AdvisoryFlagAnswerCount` and **never** moves the clean count, the run status, the deduction, the
  cap or any index — advisory in the same sense as `ContestedCriticalError`, and the same caution
  applies: the flag says *contested*, never *overturned*. `ContestedAccuracyDeductionAnswerCount` is
  `int?`; it reads as **not recorded**, never zero, on every run before harness 20, which never
  adjudicated an out-of-rubric basis at all.
- **Every surface that prints `ContestedCriticalError` gains the matching line for this flag.**
  Report § Run Integrity carries a `Contested Accuracy Deductions:` line naming the questions when
  the count is non-zero; the Advisory Flags breakdown gains `contested accuracy deductions: N` or
  `not recorded`; § 5 Issues reads *"Contested out-of-rubric accuracy deduction (advisory, changed no
  score)"*; the synthesis footer counts it beside refuted claims, disputed verdicts and contested
  critical errors, and the synthesis prompt is told, per such answer, not to describe the deduction
  as an error of the answer. The admin API's run-detail DTO, the Angular Run Integrity Notice, the
  diagnostics `--- INTEGRITY ---` line (`contested accuracy deductions: N` / `not recorded`) and the
  per-answer badge (dashed red, labelled "contested deduction") all agree with it.
- **Three tool-contract fixes**, all found on run 36 and all moving `ToolGuidesSha256`:
  - `get_function_definition`'s `start_line: 0` now behaves as omitted — starts the body at the
    beginning — instead of returning the explicit out-of-range message it returned from the
    run-34 round on. `0` is never printed by any truncation notice, so it cannot be a stale value; it
    is the 0-based idiom for "from the start," and four of run 36's calls meant exactly that.
  - `nethack_wiki_search` declares its own `MaxResultLengthOverride` —
    `Tools:nethack_wiki_search:MaxResults × (PerResultChars + 128) + 500`, **16,140** at the current
    settings — so a full five-article yield of capped articles is no longer cut mid-article by the
    generic per-tool cap the way run 36 recorded four times at exactly 10,117 characters. The 128 is
    headroom for `CapArticle`'s own per-article truncation note, appended after the 3,000-character
    cut.
  - `nethack_wiki_view` now announces a non-exact resolution instead of silently returning the
    wrong article. `NetHackWikiService.GetArticleResolved` still takes the top hit of the
    title/filename query with no relevance floor — the article chosen has not changed — but when
    the normalised request and the normalised resolved title differ, `NetHackWikiViewTool` prepends
    `[No NetHack wiki article titled 'X'. Showing 'Y'. Other candidates: A; B; C; D.]`, built from
    the top five hits of the title/filename query and the top five of a `summary`-field query,
    distinct, capped at 600 characters. Run 36 Q11 asked for *"Two weapon combat"* and silently
    received `--- Combat ---` twice; the corpus's actual article is `Twoweapon`, reachable only
    through its summary text. An exact-title hit still carries no line — this is an ordinary
    `Success = true` result, never a miss.
- **The GnollHack source indexer skips `bin` and `obj` directories, alongside dot-directories.**
  `SourceCodeService.IsUnderExcludedDirectory` (renamed from `IsUnderDotDirectory`, see § *Harness
  Version 18 Updates*, H4) now also skips any repository-relative path segment equal to `bin` or
  `obj`, case-insensitively, logged in the same *"Skipped {Count} source file(s) under dot-, bin or
  obj directories."* line. `NetHackSourceCodeService` inherits the fix, since the indexer is shared.
  Measured 2026-09-11: 483 of 781 candidate files under the four target directories were git-ignored
  build output under `win\win32\xpl\**\(bin|obj)` — 480 `.txt` and 3 `.h` — indexed since at least
  2026-09-09; the index now holds about 298 files under those directories. This is a fix to the
  indexer, not to a prompt, and moves **no fingerprint**: `SourceCodeHeadSha` is the repository's Git
  HEAD, not a description of what the indexer kept.
- **Grader roster and everything else about the round.** No `ChatService` prose or `_policy.md` text
  was touched, so `CandidateSystemPromptSha256` does not move. The round's tool-contract and
  indexer fixes reach live chat identically to a benchmark run, since both read the production tool
  registry and the production source index.

`ContestedAccuracyDeductionAnswerCount` is one added nullable `int` column
(`AddContestedAccuracyDeductionAnswerCount`); it is left `NULL` on every existing row, read as *not
recorded* rather than zero, and no figure is backfilled.

### Harness Version 21 Updates

*2026-09-11.*

Prompted by run 37 (GPT-5.6 Sol, the confirming run for run 36's round): an OpenAI in-stream overload
took out 12 of the run's 18 questions, and the harness graded the 12 error strings as if they were
answers, reported `Provider Errors: 0`, and still published an Intelligence Index computed over the
6 surviving questions — a number over a sixth of the suite, carrying the same confidence as a
complete run. Nothing before this round distinguished a provider failure from an ordinary short
answer once the failure had already been turned into text and handed to the assessor.

`ScoringMethodVersion` stays at **10** — the scoring formula itself is unchanged, only whether a
partial run is allowed to publish a number over it — but `BenchmarkAssessmentPrompt.HarnessVersion`
moves to **21**. No `ChatService` prose and no `Overseer/ToolGuides/` file changed in this round, so
unlike harness 19 and 20 this is a **single-instrument-key** move: a run stamped 21 differs from a run
stamped 20 on `HarnessVersion` alone, not on `ToolGuidesSha256` or `CandidateSystemPromptSha256`.

- **A shared retry vocabulary now covers every provider.** New `ProviderErrorRetryPolicy.IsRetryable(string?)`
  is the one place the agent loop asks whether a provider error code is worth retrying, replacing the
  per-provider logic that had let an Anthropic or Google overload retry while an OpenAI one failed
  outright. An explicit deny list (`invalid_request_error`, `insufficient_quota`,
  `context_length_exceeded`, `authentication`) wins over the allow tokens, so a request that is wrong
  rather than merely rejected never retries.
- **`OpenAiResponsesProvider` stops discarding the failure it already has.** It now parses
  `response.failed` and a top-level `error` object into `OpenAI stream error: [{code}] {message}`,
  instead of the previous bare `OpenAI stream error: response.failed` that dropped both the code and
  the message. `ChatEvent.Detail` is new: a bounded raw provider failure payload, set only on `error`
  events, and `OpenAiResponsesProvider` fills it alongside the formatted message.
- **`AgentLoopRunner` logs a non-2xx status and a bounded response body at warning level
  unconditionally** — no longer gated behind the debug-log flag every benchmark call site leaves off
  — so a transport failure now leaves a trace in the server log even for a run that never set
  `ShowDebugLog`.
- **`BenchmarkProviderErrorClassifier` recognises four more shapes**: `server_error`,
  `[server_error]`, `Our servers are currently overloaded`, `rate_limit_exceeded`, and a bracketed
  numeric HTTP status — exactly the strings the `[code]` formatting above now puts in front of it.
- **`BenchmarkService` captures the first error and keeps later, distinct ones.** An answer that
  fails more than once records the first error text; a later attempt whose text differs is appended
  after ` | ` rather than discarded or overwritten. A **terminal-failure answer** — one classified
  `ProviderError` or `Failed` — now stores `AnswerText = null`, `ThoughtText = null`, and `0` output
  tokens whenever the provider reported no usage, instead of persisting the error text as if it were a
  graded response. The new `BenchmarkRunAnswer.ProviderErrorDetail` (`nvarchar(4000)`, nullable)
  carries the raw detail from `ChatEvent.Detail` when one was captured. The assessor is **skipped** on
  such an answer, with `"Not assessed: the provider failed the request; excluded from scoring."` in
  place of a score.
- **`BenchmarkRunFinalizer` withholds the indexes rather than publishing a partial number.** New
  `BenchmarkRun.TerminalFailureAnswerCount` (`int?` — `null` means *not recorded*, i.e. the run was
  finalised before harness 21). When **any** answer in the run carries a terminal failure (status
  `ProviderError`, `Failed` or `Canceled`), `QualityIndex`, `QualityIndexStandardError`, `UnweightedQualityIndex`
  and `SpeedIndex` are all stored as `null` rather than computed over the survivors. A run that is
  `CompletedWithErrors` only because of assessment failures or model-produced empty answers is
  unaffected and keeps its indexes — the suppression is specific to a terminal *provider* failure.
  Re-running the failed questions re-finalises the run, so a fully repaired run regains its indexes.
  A rescore (`BenchmarkService.RescoreRunAsync`) withholds the same indexes on the same condition,
  counting terminal failures from the answers when `TerminalFailureAnswerCount` is `null`, and leaves
  that column unwritten. The *Raw Quality Index* the run detail and the report derive from the
  answers is withheld with them, so a withheld run prints none.
  The report-pack fact sheet follows the model comparison instead: its `quality.index`,
  `quality.rawIndex` and `quality.unweightedMean` are taken over each run's scored items, and
  `quality.scoredItems` states how many those are.
  A minimum-item threshold (publish an index once fewer than some fraction of questions failed) was
  considered and rejected: it would still publish a number over an item set that no longer matches the
  suite's, and that number is comparable with no complete run.
- **A run's own surfaces print no run-level index or mean when its indices are withheld; surfaces
  that pool or compare runs compute over the scored answers and mark the withheld runs.** A run is
  *withheld* (`BenchmarkRunFinalizer.IndexWithheld`) when its stored Quality Index is null and an
  answer failed terminally; a run finalised before harness 21 that kept its index is not, and gets no
  mark. On the withholding side: the run detail and run history read *Not computed*; the run report
  prints *Not computed* for its headline, its Raw Quality Index, a panel run's Member A alone, Member B
  alone and Reference reader (advisory), replaces every sensitivity figure in § 2 with
  `- **Sensitivity figures:** not computed — each recomputes the Intelligence Index, which is withheld for this run.`
  and in § 7 with
  `### Sensitivity Figures: not computed — the Intelligence Index is withheld; see § 2.`, and its Tool
  Usage Profile names no run mean and prints no *Budget/Quality Correlation*; the battery planner treats
  the run as unusable, and a single-run model-batch member shows its index as withheld. On the marking
  side: the model comparison charts the entry and adds a *Notices* warning naming the withheld runs;
  Multi-Run Analysis marks the member *Index not computed* in the manifest and adds a note under the
  point estimate, and its Markdown report reads `withheld` in the member's Index cell; a model-batch
  series member notes how many of its runs withhold their own index; the report-pack fact sheet carries
  `quality.withheldRuns`. Paired tests and the panel diagnostics compute over the scored answers too
  and are covered by the comparison's notice: paired tests count a failed question as unpaired and print
  no run-level index.
- **The report says so instead of showing a number.** § 2 and § 7 print
  `Not computed — N of M questions failed at the provider` in place of an index whenever the
  suppression above applies; `Provider Errors` now counts terminal failures directly, so run 37's own
  report would have read 12 rather than 0; § 5 Issues prints the answer's full `ErrorMessage` and the
  HTTP status rather than a truncated form; and the Run Integrity block gains a
  `Terminal provider failures: N` line.
- **The tool-call log names the real reason for an empty answer.** An answer with no `ToolCalls` rows
  now reads `*No tool calls attempted — the answer failed before its first tool round.*` when the
  answer failed terminally, and the existing `*No tool calls attempted on this answer.*` otherwise; a
  run recorded before harness 17 keeps its own existing sentence, since it has no rows to reason about
  either way.
- **Admin UI.** The run history table's Cost column now shows the model-under-test's own cost with the
  whole run's catalog total (grading included) beneath it, rather than one blended figure. The run
  detail dialog gained a status badge and, when the run carries any terminal failure, a top failure
  alert carrying a **Re-run Failed Questions** button. Every index cell reads **"not computed"** rather
  than a blank or a stale figure whenever the suppression above applies.
- **The failed-question re-run selects empty answers too.** `BenchmarkRunFinalizer.NeedsReExecution`
  is now the single predicate behind both the controller gate and `RunFailedQuestionsAsync`, and it
  covers `EmptyAnswer` alongside `ProviderError` and `Failed`. Two cases made the old pair wrong: a
  cancel that lands while a question is in flight leaves the in-flight answer as `EmptyAnswer` with no
  finish reason, so cancelling a re-run created a row the re-run could never repair; and an answer with
  no text is an unanswered question whatever produced it, including a model that ended its turn
  normally and is scored 0. The client already agreed — `isAnswerFailed` counts `EmptyAnswer`, the
  button is enabled for one and the scope chip lists it — so this closes a client/server scope
  disagreement in which the server either refused with a 400 or silently skipped the row. The refusal
  text is now `This run has no failed, provider-error or empty answers to re-run.` Repairing a
  scored-0 empty answer replaces that 0 with a graded score and therefore moves the run's Intelligence
  Index; the re-run's own instrument fingerprints and scope are recorded as before.
- **A user cancel mid-answer records `Failed`, not `EmptyAnswer`.** Both answer status blocks in
  `BenchmarkService` now classify a run-level cancel that produced no text as `Failed` with
  `Canceled before the answer completed.`, ahead of the empty-flag branch. A per-question timeout
  cancels only its own linked token and is still reported as `Per-question timeout exceeded`.
- **`HarnessVersion` stays at `21` and `ScoringMethodVersion` stays at `10`** for the two bullets
  above: nothing changes about how a graded answer is scored or how the candidate is prompted — what
  changes is which rows an operator action repairs.
- **`BenchmarkAssessmentPrompt.HarnessVersion` is now `"21"`.**
- **2026-09-11: a cancel mid-answer now records `Canceled` (value 6), not `Failed`.** New
  `BenchmarkAnswerStatus.Canceled = 6` records that the operator canceled the run while a question's
  request was in flight; `BenchmarkService` writes `Status = Canceled`,
  `ErrorMessage = "Canceled by the operator before the answer completed."` and `HttpStatusCode = null`
  for such an answer. `BenchmarkRunFinalizer.HasTerminalFailure` and `HasUnresolvedWork` both cover the
  new status, and `NeedsReExecution` and `HasTransportDefect` cover it through them, so a canceled
  answer keeps the transport-defect treatment a `Failed` one already had. The classifier's caller-cancel
  check — `BenchmarkProviderErrorClassifier.Classify(Exception, string, bool callerCanceled)` — now runs
  ahead of its socket, I/O and HTTP rules rather than after them, so a caller-initiated cancel is never
  misclassified as a provider error regardless of which transport exception wraps it. `HarnessVersion`
  stays at `21` for the same reason as the bullet above: nothing about scoring or prompting moved.
- **2026-09-11: the run-detail DTO gains three re-run progress fields.**
  `BenchmarkRunDetailDto.rerunScopeOrderIndexes`, `rerunAnsweredOrderIndexes` and
  `rerunScoredOrderIndexes` report a server-tracked re-run's scope and progress, beside the existing
  `inFlightOrderIndexes`. The Angular client's `effectiveRerunScope` prefers the server-reported scope
  over its own client-captured `rerunScopeOrderIndexes` field whenever the server reports a non-empty
  one, and the new `runMeterTotal`, `runMeterAnswered`, `runMeterScored` and `runMeterFailed` getters
  read against that scope instead of the whole run once one is active, so the run progress dialog's
  meters and `runStageLabel` describe the re-run's own population rather than the suite's.
  `runProgressRows` checks `inFlightOrderIndexes` ahead of an answer row's own status, so a question
  re-executed in place reads `Answering`, and while the re-run is running a scope member not yet in
  `rerunAnsweredOrderIndexes` reads `Pending` rather than its previous failure. `runElapsedLabel`
  measures from `rerunStartedAtUtc` under a re-run scope, since `CompletedAtUtc` is preserved.
  `rerunCompletedAtUtc` is ignored by this label while the run's status is `Running`, since harness
  22 clears that column when a re-run starts rather than leaving it at a stale value.

**The motivating case.** Run 37 on 2026-09-11 lost 12 of its 18 questions to an OpenAI in-stream
overload. The harness graded the 12 error strings as if they were answers, reported
`Provider Errors: 0`, and still published an Intelligence Index computed over the 6 surviving
questions. Every change in this round traces back to closing one piece of that: the error is now
retried when transient (the shared retry policy), captured with its code and detail instead of
discarded (`OpenAiResponsesProvider`, `ChatEvent.Detail`), excluded from scoring rather than graded
(`BenchmarkService`), and the run's indexes are withheld rather than published over the remainder
(`BenchmarkRunFinalizer`).

Migration adds `BenchmarkRunAnswer.ProviderErrorDetail` (`nvarchar(4000)`, nullable) and
`BenchmarkRun.TerminalFailureAnswerCount` (`int`, nullable). Both are `NULL` on every existing row,
read as *not recorded* rather than as "no failure" or zero, and no figure is backfilled.

### Harness Version 22 Updates

*2026-09-11.*

Prompted by run 37's completed (repaired) report, once the failed-question re-run round finished: a
second re-run's own "Re-run elapsed" stat read 0s, because `RerunCompletedAtUtc` still carried an
earlier re-run's end stamp and that stamp fell before the new re-run's own start; and run 37 Q1 came
back Accuracy 5/6 with evidence reading "Matches rubric; …" — naming no defect — which went
unflagged while the synthesis went on to assert an accuracy defect nobody had named.

`ScoringMethodVersion` stays at **10** — nothing here changes how an answer is scored — and
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **22**. No `ChatService` prose, no
`Overseer/ToolGuides/` file, and no knowledge-base article changed in this round, so — as with
harness 21 — a run stamped 22 differs from a run stamped 21 on `HarnessVersion` alone, not on
`ToolGuidesSha256` or `CandidateSystemPromptSha256`.

- **`RerunCompletedAtUtc` is cleared, not merely left stale, when a re-run starts.** Both
  `AdminBenchmarkController`'s re-run start and `BenchmarkService.RunFailedQuestionsAsync` now null
  the column at the same point they stamp `RerunStartedAtUtc`, and the Angular run-progress dialog
  ignores `rerunCompletedAtUtc` while the run's status is `Running`. Previously a second re-run's own
  "Re-run elapsed" timer read 0s, because the first re-run's end stamp predated the second re-run's
  start and the dialog subtracted the wrong pair.
- **`BenchmarkRun.RerunHarnessVersion`** (nullable, max 16 — migration
  `AddBenchmarkRerunHarnessVersion`) records the harness version the re-run itself ran under,
  stamped by `PopulateRerunInstrumentFingerprint` from `BenchmarkAssessmentPrompt.HarnessVersion`,
  and mapped through to the admin DTO. The exported report now renders a **"Repaired by a
  re-run"** manifest block (worded *failed-question re-run* before 2026-09-24, when the single-answer
  re-run began recording into the same columns) whenever `RerunStartedAtUtc` is set — not only when the
  re-run's prompt or ToolGuides hash differs from the original run's — naming the re-run's own span
  and its harness version, printing *"not recorded (re-run predates harness 22)"* for a re-run
  stamped before this round. The End Time line is now labelled **"original execution"**, followed by
  a **"Re-run span (UTC)"** line; Total Candidate Answer Time carries a note that it includes
  re-executed answers while the wall time stays the original execution's; and the report's "Measured
  overlap" line is not computed for a repaired run — replaced by a sentence that stage durations
  include the re-run, which lies outside the original wall clock. The run detail dialog's Elapsed
  Wall Time and Answer Duration cards carry the matching notes. **Caveat**: an earlier repaired run
  whose `CompletedAtUtc` already moved keeps its stored value, so the "original execution" label may
  be inaccurate on those legacy rows.
- **`BenchmarkVerdictConsistency.UnevidencedDeductionMaxLevel` moves from 4 to 5.** A level-5
  Accuracy or Completeness verdict whose evidence names no defect — the shape run 37 Q1 hit,
  "Matches rubric; …", unflagged, ahead of a synthesis that asserted an accuracy defect nobody had
  named — is now flagged `UnevidencedDeduction`, routed to the blind second reader, and, where the
  evidence reads `Not in rubric:`, submitted to the claim verifier as an out-of-rubric deduction
  through the same pipeline as § *Harness Version 20 Updates*. Expected cost: roughly one extra
  second opinion per run.
- **`wiki_search`'s `max_results` is clamped to `1..max(1, configured)`**, where *configured* is
  `Tools:wiki_search:MaxResults` (5) — mirroring the clamp `nethack_wiki_search` already had. Its
  tool-schema description now reads *"default and maximum 5; larger values are clamped"*. The clamp
  is what keeps a full yield inside the 13,000-character per-tool result override; run 37 Q4 asked
  `max_results: 10` and got 13,117 stored characters, cut mid-result at the override.
- **The source definition matcher gains two more shapes, in `SourceCodeService`.**
  `search_definitions` and `get_function_definition` now try a second function alternative after the
  original NetHack-style `^name\s*\(` line — a same-line return type followed by `[*]name(`, where
  the first token is neither `extern` nor a control keyword (`return`, `else`, `if`, `while`, `for`,
  `switch`, `case`, `goto`, `sizeof`) and the line does not end in `;` — and, for kinds `type` or
  `any`, a closing-brace typedef alternative `^\s*\}\s*name\s*;` whose body locator walks back,
  bounded at 400 lines, to the nearest `typedef struct|union|enum` opener and returns the whole
  block, falling back to the closing line and its usual 10-line window when no opener is found. Run
  37 Q15 missed both shapes: `void lib_print_glyph(...)` at `win/win32/xpl/libshare/libproc.c:470`,
  and `} gbuf_entry;` at `src/display.c:161`.
- **Admin UI.** The run-progress dialog is now full viewport height (`calc(100dvh - 16px)`, 8px on
  phones), and the run detail dialog prints "n/a" for cache-creation tokens when the provider —
  OpenAI — reports none, rather than a stray zero.

Migration `AddBenchmarkRerunHarnessVersion` adds `BenchmarkRun.RerunHarnessVersion` (`nvarchar(16)`,
nullable). It reads `NULL` as *not recorded* on every row from before this round, never as an empty
harness version, and no figure is backfilled.

### Harness Version 23 Updates

*2026-09-11.*

Prompted by run 38 (GPT-5.6 Sol @ `medium`, harness 22, Intelligence Index 95 ± 4, 0 critical
errors, 190 tool calls with 0 failures). The run confirmed the harness-22 round on every countable
criterion except one: the level-5 unevidenced-deduction detector did not fire on the sentence shape
it was added for. Q1 came back Accuracy 5/6 with evidence reading *"Matches rubric; accurately
describes Gnoll alignment options, available roles, and core racial traits without error."* — a
denial written as a sentence rather than as the boilerplate `IsNoFaultEvidence` matches — and Q6
came back Completeness 5/6 with nothing in its evidence but an `OUT-OF-SCOPE:` clause, which is a
point the instruction says not to deduct for.

`ScoringMethodVersion` stays at **10** — nothing here changes how an answer is scored — and
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **23**. No `ChatService` prose and no
knowledge-base article changed, so `CandidateSystemPromptSha256` does not move; **two
`Overseer/ToolGuides/` files do change**, so `ToolGuidesSha256` does. A run stamped 23 therefore
differs from a run stamped 22 on `HarnessVersion` **and** `ToolGuidesSha256`, which is below Tier B:
compare the two on counts and per-question thresholds, not as a reproduction pair.

- **The unevidenced-deduction detector reads for a named defect, not for a boilerplate string.**
  `BenchmarkVerdictConsistency.HasUnevidencedDeduction`'s Accuracy clause now asks
  `!NamesAnAccuracyDefect(...)` instead of `IsNoFaultEvidence(...)`, so the denial vocabulary
  `DefectDenialRegex` already recognised — *"… without error."*, *"… with no factual errors."* —
  flags when it carries no `FalsehoodRegex`, `OmissionRegex` or `ConcessionRegex` word. Evidence
  naming a rubric point and an incorrect value is unaffected.
- **A Completeness deduction whose only evidence is an `OUT-OF-SCOPE:` clause is flagged too.**
  `NamesACompletenessDefect` strips the marker's own sentences from the evidence and applies the
  same two tests to what is left, so the marker no longer stands in for a defect nobody named. The
  companion predicates `IsOutOfScopeOnlyDeduction` and `IsFormOnlyDeduction` are what the report and
  the admin DTO count: how many of the recorded `OUT-OF-SCOPE:` and `FORM:` points sit beside a
  level below 6 with no in-scope defect named. The Completeness case raises `UnevidencedDeduction`
  and routes to the blind second reader; the Readability case is **counted only** — Readability is
  not a flagged dimension. Expected cost: roughly one extra second opinion per flagged answer
  (run 38 would have added two).
- **The exported report and the run-detail card say what the instruction was, not that it was
  followed.** Both blocks now read *"recorded under the `OUT-OF-SCOPE:` marker; the instruction is
  not to deduct for them"*, followed — only when the count is non-zero — by a line naming how many
  of them sit beside a sub-6 level with no in-scope defect named, and which questions they are.
- **`readabilityEvidence` is persisted.** `BenchmarkService.BuildEvidenceJson` gains a `readability`
  key beside `accuracy` and `completeness`. On a run graded before this round the key is absent and
  the per-answer `ReadabilityFormOnly` column is the only marker signal, which is what the
  `FORM:` count falls back to; it cannot distinguish a marker-only evidence string from one that
  also named a real defect, and a run from before this round is read on that basis.
- **The tool-call log export prints the size the tool returned.** `BenchmarkToolCallLogBuilder`'s
  truncated-result label read *"Result (first 600 of 12,897 chars, stored 12,000)"* from this round until harness 25 added the tail —
  `ResultLengthChars` is the length `ToolExecutor` handed over, and the stored note appears only when
  the recorder kept less than that. Previously the label named the stored length as if it were the
  result length, which reads as a tool returning less than it did.
- **The run-detail summary cards carry the model-under-test cost.** A **Model Under Test** card
  showing `EstimatedCandidateCost` and its share of the catalog total sits immediately before the
  **Estimated Cost** card, which keeps its whole-run catalog figure — the pair the Run History cost
  cell already shows. The card is rendered only when the candidate cost is priced.
- **Two chat-visible tool contracts** (they move `ToolGuidesSha256`; both were found at rung zero in
  run 38's tool-call log):
  - **`source_code_view` stops at a whole line.** `SourceCodeService.GetFileExcerpt` takes a
    character budget, which `SourceCodeViewTool` fills from `ToolExecutionContext.MaxResultLength` —
    the same cap `ToolExecutor` applies afterwards — and appends
    `[Output truncated at line X of Y requested (file line N). Call again with start_line=N+1 to
    continue.]` when the requested range does not fit. A budget of 0 keeps the unbudgeted behaviour
    for every other caller. Three of run 38's 12 `source_code_view` calls were cut mid-line by the
    generic cap, with nothing saying where to resume.
  - **`get_function_definition` falls back to any kind.** When the requested `type` has zero matches
    and a definition of another kind exists, the tool returns it behind
    `[No {kind} named '{name}' in the indexed {repository} source; showing the {found} definition
    instead.]`. The fallback fires only on a zero-match requested kind, so a name with both a
    function and a macro still returns the function when `function` is asked for. Three of run 38's
    23 calls spent a tool round each missing a macro under `type: "function"`.

No EF Core migration: the two new counts are computed at DTO build time from the run's answers, as
`CompletenessOutOfScopeCount` already is.

### Harness Version 24 Updates

*2026-09-12.*

Prompted by run 39 (Gemini 3.7 Flash @ `medium`, harness 23, Intelligence Index 68 ± 8, both of its
applied critical errors traced to rubric defects) and its tool-diagnostics pass: `wiki_search` missed
an article whose title differed from the query only by an inflection, costing 22% of the run's input
tokens recovering from it; every Anthropic grading call paid the 1.25× cache-write price and never
read a cache back; the Critical Errors line could read "0 confirmed" while two caps were in fact
applied and disputed; and five suite items were re-assessed between runs 38 and 39 with no
comparability key moving, so the report could not show why the weights had changed.

`ScoringMethodVersion` stays at **10** — nothing here changes how an answer is scored — and
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **24**. `Overseer/ToolGuides/wiki_search.md`
gains a sentence on query matching, so **`ToolGuidesSha256` moves**; no `ChatService` prose and no
knowledge-base article changed, so `CandidateSystemPromptSha256` does not move. A run stamped 24
therefore differs from a run stamped 23 on `HarnessVersion` **and** `ToolGuidesSha256`, which is
below Tier B: compare the two on counts and per-question thresholds, not as a reproduction pair.

- **`wiki_search` stems both wiki indexes (T1, T1b).** `WikiService` and `NetHackWikiService` build
  their Lucene analyzer as `EnglishAnalyzer` (Porter stemming) rather than `StandardAnalyzer`, so a
  query differing from an indexed title only by inflection (`material` / `materials`) still engages
  the title's ×5 boost. `GetRelevantSnippets` gains an overload that also returns the query's total
  hit count, and `WikiSearchTool` appends *"[Showing N of M matching articles — narrow the query, or
  add a distinctive word from the article's title, to see others.]"* whenever a query matched more
  articles than were returned.
- **Grading prompts carry their shared preamble as a frozen, cacheable segment (H1).**
  `BenchmarkAssessmentPrompt.BuildPerQuestionPrompt` splits into `BuildPerQuestionPreamble` (the text
  identical across every question of a suite) and `BuildPerQuestionBody` (the per-question
  remainder). `AgentRunRequest` gains `CacheConversationTail` (default `true`); the assessor, second
  opinion, claim verifier and synthesis grading call sites in `BenchmarkService` set it `false` and
  send the preamble as a `SegmentedPrompt` frozen prefix, so a single-shot request whose only message
  is never re-sent gets no conversation-tail cache breakpoint — the preamble is written to cache once
  per suite and read on every later question instead of being rewritten, uncached, on each one.
- **The Critical Errors line states the applied count before any split (H2).** It now reads *"N
  applied (question(s) …)"*, followed — only when the count is non-zero — by how many of those the
  second reader disputed, how many critical errors the second reader raised on its own that the
  assessor never applied, and which applied quotes the claim verifier checked against the source or
  wiki and found supported. The Contested-Verdict Sensitivity line is recomputed over the disputed
  set alone and reworded *"… with each split resolved at the second reader's score (raises and lowers
  both)"*.
- **A Fundamental `SuiteAssessedDifficulties` key, and both revision axes are shown (H5).** Assess
  Difficulty rewrites `BenchmarkQuestion.AssessedDifficulty` without bumping `ItemRevision`, so two
  runs could previously agree on `SuiteItemRevisions` and still have been weighted by two different
  exams with nothing to say so. Each question header now prints `Item rev N`, the Comparability
  block gains a *Suite item revisions* line and an *Assessed difficulties* line (both Q-by-Q), and the
  Band Agreement sentence is qualified *"… until the item is re-assessed or edited"* rather than
  claiming unconditional byte-identity.
- **Default suites move from one hardcoded file to a discovered catalog, and runs record their
  origin.** See *Default Suites* under § 5.

Migration `AddBenchmarkDefaultSuiteKey` adds `BenchmarkSuite.DefaultSuiteKey` (`nvarchar(64)`,
nullable), `BenchmarkSuite.DefaultSuiteVersion` (`int`, nullable) and `BenchmarkRun.DefaultSuiteKeyUsed`
(`nvarchar(64)`, nullable); no data is backfilled, so a suite imported before this round reads
`DefaultSuiteKey` as `null` — "unknown, match by name" — rather than as "custom".

### Harness Version 25 Updates

*2026-09-12.*

Prompted by run 40 (Gemini 3.7 Flash @ `medium`, harness 24, Intelligence Index 68 ± 8, unchanged
from run 39): on seven of eighteen questions the assessor deducted Accuracy for statements the
candidate had taken verbatim from the wiki or the source its tools returned, and the claim verifier
later supported every such claim it checked. The unevidenced-deduction detector caught one of the
nine, because it matches only `verif*` vocabulary and this assessor wrote "not corroborated by the
rubric", "asserted without source support" and "could not be adjudicated"; the final synthesis, which
sees refuted claims but not supported ones, called four verifier-supported facts invented. Two tool
records were also unreadable rather than wrong: the tool-call log export cut every result to its
first 600 characters, hiding the end markers a `wiki_search` result carries, and a
`search_definitions` miss returned a bare sentence with nothing to act on.

`ScoringMethodVersion` stays at **10** — nothing here changes how an answer is scored, and the new
index is advisory — and `BenchmarkAssessmentPrompt.HarnessVersion` moves to **25**.
`Overseer/ToolGuides/wiki_search.md` and `Overseer/ToolGuides/search_definitions.md` each gain a
sentence, so **`ToolGuidesSha256` moves**; no `ChatService` prose and no knowledge-base article
changed, so `CandidateSystemPromptSha256` does not move. A run stamped 25 therefore differs from a
run stamped 24 on `HarnessVersion` **and** `ToolGuidesSha256`, which is below Tier B: compare the two
on counts and per-question thresholds, not as a reproduction pair.

- **The unevidenced-deduction detector matches the vocabulary assessors actually use (H1).**
  `BenchmarkVerdictConsistency.UnverifiabilityRegex` also matches *corroborat*, *unsupported*,
  *without basis / support / source support / corroboration*, *adjudicat*, *beyond the verifiable
  rubric*, *outside the rubric*, *not in / from / covered by / supported by / given in the rubric*,
  *the rubric does not support / cover / mention / corroborate / state / include*, and *withheld /
  kept / held below level 5 or 6*. The `DefectRegex` guard is unchanged, so evidence that also names
  a real fault still counts as a legitimate deduction. The `not in the rubric` alternative carries a
  `(?!\s*:)` lookahead so the mandatory `Not in rubric:` marker below is read on its own path rather
  than here.
- **Two sentences in the assessment prompt (H2).** After preamble instruction 8: *"A claim outside
  the rubric does not lower the ACCURACY level either — do not withhold level 5 or 6 because the
  answer states something the rubric does not cover. Levels 5 and 6 are withheld only for a named
  defect."* (From scoring method 11 the last sentence reads *"Award an ACCURACY level below 6 only for
  a named statement in the answer that is wrong or imprecise."* — see Harness Version 31.) And the
  evidence rule now makes the marker mandatory rather than exemplary: an
  out-of-rubric deduction's evidence sentence **MUST** begin with `Not in rubric:`, because that
  basis is what the harness sends to the claim verifier, and a deduction written without the marker
  is never checked.
- **The final synthesis receives the verifier-supported claims (H3).** Each per-question verdict
  summary now carries up to six supported claims (300 characters each), with the out-of-rubric basis
  and the critical-error quote excluded as they already were from the refuted list, and the synthesis
  prompt names them: *"Verifier-supported claims (checked against source/wiki; do not describe any of
  these as invented, fabricated, unsupported, uncorroborated or inflated)"*. Instruction 2 adds that
  a claim listed as verifier-supported is a fact of the game whatever the rubric omitted, so naming
  it as embellishment is a grading error rather than a finding. Costs roughly 2k input tokens per
  synthesis.
- **Verification-cleared Accuracy deductions, and a sensitivity index for them (H4).** An answer is
  *verification-cleared* when it carries `UnevidencedDeduction`, has unverified claims, has no
  refuted and no indeterminate claim, and sits at Accuracy level 5 or below — that is, Accuracy was
  docked citing only claims the rubric did not cover, and every such claim the verifier checked was
  supported. *Assessor Findings* names them after the *Unverified Claims* line, and **§ 2** and
  **§ 7 Final Indices** print a **Verification-cleared Accuracy Sensitivity**: the Intelligence Index
  recomputed with Accuracy one level higher (capped at 6) on exactly those answers, every other level
  and every other answer unchanged, the critical-error cap and the unanswered-at-0 rule applied as in
  the real index, and quality recomputed from the run's own scoring profile snapshot. It is the
  instrument's share of the Accuracy shortfall, as `OUT-OF-SCOPE:` is of Completeness. Advisory: it
  changes no score, has no DTO, no column and no client surface, and is omitted when the population
  is empty — exactly like *Contested-Verdict Sensitivity*.
- **Claim counts exclude the critical-error quote (H5).** The quote is the assessor's statement about
  the answer, not a claim the answer makes, and it was already excluded from the refuted list and the
  `RefutedClaim` flag by way of `WithoutOutOfRubricBasis`'s sibling treatment of the basis. A
  `WithoutCriticalErrorQuote` filter now removes it from `ClaimsSupportedCount`,
  `ClaimsRefutedCount` and `ClaimsIndeterminateCount` as well, so *Unverified Claims* and *Claim
  Verification Yield* total the unverified-claim count. `ClaimVerificationJson` still stores every
  verification, and the `ContestedCriticalError` decision still reads the unfiltered set.
- **The tool-call log export writes the tail of a cut result (H6).** A result longer than 600 + 240
  characters is written as its first 600 characters, the marker `… [head of 600 chars; tail of 240
  chars follows]`, and its last 240; the label reads *Result (first 600 and last 240 of N chars…)*.
  A shorter result is written whole. The end of a tool result is where `wiki_search` puts its
  `[Showing N of M matching articles …]` line and `source_code_search` its truncation notice, and
  head-only export made both invisible to a diagnostics pass.
- **A `search_definitions` miss says where the symbol does occur (H7).** The occurrence probe
  `get_function_definition` has carried since the run-35 round moves into a shared
  `SourceMissContentBuilder`, and `search_definitions` uses it with its own guidance: on a hit, that
  the symbol occurs but no definition line matched this kind, so try `kind: "any"` or
  `source_code_search` with `context_lines` on the named file; on no hit, to check the spelling or
  use `list_indexed_files` / `source_code_search` with `filenames_only: true`. Bounded and capped at
  600 characters as before, and inside a `catch` that returns the service's bare sentence, which is
  therefore the resolver-defect payload. `get_function_definition`'s own payload is byte-identical to
  what it produced before the lift. `search_definitions.md` gains one sentence saying a miss is to be
  followed rather than retried. (From harness 47 a call whose `kind` was `any` or omitted is no longer
  told to try `kind: "any"`; see *Harness Version 47 Updates*.)
- **`wiki_search.md` gains a stop rule (T1).** *"When a returned article answers the question as
  asked, answer from it — including its examples and lists — and go to the source only for a part the
  article does not cover or when the question asks for the implementation."* Run 40's Q2 spent 17
  rounds and 21 % of the run's input tokens exploring the source after the wiki article had already
  answered; this is the fourth observation of serial over-exploration and the second candidate to
  show it.

### Harness Version 26 Updates

*2026-09-12.*

Prompted by run 41 (Gemini 3.7 Flash @ `medium`, harness 25, Intelligence Index 78 ± 3): on ten of
eighteen questions the assessor docked Accuracy citing only claims the rubric did not cover, and the
claim verifier later supported every such claim it checked on eight of them. The detector caught
three, because its defect guard fired on words inside clauses that *denied* a defect — "no
adjudicable falsehood found", "nothing stated contradicts the rubric" — and its vocabulary lacked
*unconfirmed* and *beyond what can be confirmed*; and the `Not in rubric:` marker harness 25 made
mandatory was written **zero** times, so no such deduction reached the verifier. Seventeen of
seventeen `FORM:` markers again sat beside a sub-6 Readability with nothing else named. At rung zero
the run also showed `monster_lookup` returning neighbouring articles beside the exact hit, and the
tool-call record cutting a `wiki_search` result that had reached the model whole.

`ScoringMethodVersion` stays at **10** — the new index is advisory and no formula changed — and
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **26**. `Overseer/ToolGuides/monster_lookup.md`
and `Overseer/ToolGuides/item_lookup.md` each gain a sentence, so **`ToolGuidesSha256` moves**; no
`ChatService` prose and no knowledge-base article changed, so `CandidateSystemPromptSha256` does not
move. The candidate message, which no key fingerprints, now carries the no-greet instruction (H5).
The difficulty prompt is re-anchored (§ D below), so a suite re-assessed under it moves
`SuiteAssessedDifficulties` for every item and `SuiteItemRevisions` for any item edited alongside:
**a run of suite 6 stamped 26 is not comparable with any earlier run of suite 6** on
`HarnessVersion`, `ToolGuidesSha256`, `SuiteAssessedDifficulties` and `SuiteItemRevisions`.

- **The unverifiability detector reads denials as denials (H1).**
  `BenchmarkVerdictConsistency.IsUnverifiabilityGroundedDeduction` strips each clause that denies a
  defect — *no / nothing / none / neither … false, falsehood, contradicts, error, inaccurate,
  misstated*, and *the rubric does not state / mention / include / cover / list* — before applying
  `DefectRegex`, so only the remainder can veto the flag. A concession leading into a real charge
  ("no error in the table, but the level is wrong") keeps its charge: only the denial clause is
  removed. `UnverifiabilityRegex` also matches *unconfirmed*, *beyond (the) verifiable*, *beyond what
  can be verified / confirmed*, *without (any) rubric support*, *adjudicable* and *not established /
  supported by the source / rubric*. The ten run-41 and seven run-40 evidence strings are unit tests.
- **A flagged deduction is adjudicated even without the marker (H2b).** When the detector flags an
  Accuracy deduction whose evidence carries no `Not in rubric:` marker, `BenchmarkAssessmentParser`
  also sets `OutOfRubricAccuracyDeduction`, and `BenchmarkService.OutOfRubricBasisOf` falls back from
  the marker's sentence to `BenchmarkVerdictConsistency.UnverifiabilityBasisOf` — the first evidence
  sentence carrying the unverifiability wording, capped at 600 characters. The verifier checks it
  exactly as it checks a marked basis, and a Refuted verdict sets `ContestedAccuracyDeduction`;
  an Indeterminate one sets nothing. The flag's meaning is unchanged: the assessor docked Accuracy
  from its own knowledge.
- **FORM-cleared Readability Sensitivity (H3).** Beside *Verification-cleared Accuracy
  Sensitivity*, § 2 and § 7 Final Indices print the Intelligence Index recomputed with Readability one
  level higher (capped at 6) on every answer whose only Readability basis was a rubric `FORM:`
  suggestion, through the same recompute as the Accuracy line. Advisory, no score, no DTO, omitted
  when no answer qualifies.
- **The tool-call record stores what the model received (H4).** When
  `Benchmark:ToolCallRecord:MaxResultChars` is unset, `BenchmarkToolCallRecordLimits.Resolve` derives
  it from the larger of `Benchmark:MaxResultLength` and the largest `MaxResultLengthOverride` among
  the run's allowed tools (`ToolRegistry.LargestResultLengthOverride`), plus 2,000 — 18,140 at current
  settings, from `nethack_wiki_search`'s 16,140. A stored cut ends
  `... [Record truncated: stored N of M characters]`, so it can no longer be mistaken for
  `ToolExecutor`'s pre-run-28 `... [Result truncated for length]`, which it had reused.
- **The candidate message carries chat's no-greet instruction (H5).** Chat appends
  `[System instruction: Do not greet me, unless I greet you first.]` to every non-first user turn;
  the benchmark message carried neither that nor the greeting instruction, so on run 41 Q8 the model
  introduced itself as the frozen prompt's greeting rule asks. The string is one constant,
  `ChatService.NoGreetInstruction`, used at both sites; the chat text is byte-identical.
- **`monster_lookup` and `item_lookup` return an exact-title article alone (T1).**
  `WikiService.GetLookupContext` runs the category query for the top 8 hits; when exactly one title
  equals the normalised request it returns that article and one `[Other matches: …]` line naming up
  to four other titles, two or more exact titles return the `Several wiki articles are titled '…'`
  disambiguation, and anything else returns the previous top-5 join. The unfiltered fallback is
  unchanged. Each guide gains: *"When the name matches an article title exactly, only that article is
  returned, with other matching titles listed on one line; pass one of those titles to get a
  different article."*
- **The difficulty prompt anchors bands on the work an answer needs (§ D).** The Advanced band had
  named *"subtle patch-specific GnollHack changes"* and the Simple band *"widely known NetHack lore"*,
  so on a suite that is GnollHack-specific by design every item drifted upward (+25 to +29 mean
  signed delta on every run since 29, 11 of 18 above the authored band on run 41). The bands now read:
  Simple — a single fact, value or short list from one wiki article or one structured stats lookup,
  whichever variant it belongs to; Intermediate — two or more sources or mechanics, a formula whose
  terms, conditions and exceptions must all be stated, or a NetHack-versus-GnollHack contrast on one
  mechanic; Advanced — reasoning over the C implementation, multi-function control flow, probability
  or scaling derivations, or interactions across several systems. A new critical instruction says
  that a fact being GnollHack-specific does not by itself raise the band. The authored bands are
  untouched. Suite 6 was re-assessed as a whole after this change.

### Harness Version 27 Updates

*2026-09-12.*

Prompted by run 42 (GPT-5.6 Luna @ `high`, harness 26, Intelligence Index 76 ± 5): at rung zero the
run showed two tool contracts that had never worked as written. Four `wiki_search` calls whose
unfiltered query had hits returned nothing at all, solely because a `category` of `monster` or `item`
was set; and `item_lookup` on an exact article title returned a guide article rather than the article
whose title it had been given, because the exact-title branch harness 26 added sits behind the same
filter and was therefore unreachable. Separately, `nethack_wiki_view("Spellcasting")` resolved twice
to *Spellcaster* while *Spellcasting* itself was listed as a candidate. On the grading side one answer
was recorded at Readability **0** beside Accuracy 5, Completeness 5 and Conciseness 3, with nothing in
the assessor's comment naming a readability defect — worth about 2.6 index points, unflagged and
ungated by a second reader — and the assessor's own text is stored nowhere, so whether the field was
omitted or deliberately zero cannot be settled from the record. The detectors again caught fewer
instances than a hand count (9 of 14).

`ScoringMethodVersion` stays at **10** — no formula changed and no flag here moves a score — and
`BenchmarkAssessmentPrompt.HarnessVersion` moves to **27**. `Overseer/ToolGuides/wiki_search.md` gains
one sentence, so **`ToolGuidesSha256` moves**; no `ChatService` prose changed, so
`CandidateSystemPromptSha256` does not move. Two columns are added by the
`AddDimensionOutlierAndAssessmentRawText` migration: `BenchmarkRuns.DimensionOutlierAnswerCount` and
`BenchmarkRunAnswers.AssessmentRawText`.

- **The `category` filter is case-insensitive and matches inside the wiki (T1).** `WikiService`
  indexes a `pathlower` `StringField` — the wiki-relative path with its extension, lower-cased and
  forward-slashed — and `GetRelevantContext`, `GetRelevantSnippets` and `GetLookupContext` build their
  category clause against it, folding the supplied value the same way. A `StringField` is one exact,
  case-sensitive term, so the previous clause over the raw absolute `path` could never match a
  capitalised directory from a lower-case category, and a category value excluded every hit rather
  than narrowing them; because `monster_lookup` and `item_lookup` run the category query first, the
  harness-26 exact-title contract was reached only through their unfiltered retry, which does not
  narrow. Indexing against the wiki-relative path also means a category can never match a directory
  above the wiki root. The `wiki_search` schema and guide now name the wiki's real top-level
  directories — Artifacts, Conducts, Development, Difficulties, Dungeon, Guides, Items, Monsters,
  Races, Roles, Rooms, Skills, Spells — and say the match is case-insensitive.
- **`nethack_wiki_view` prefers an exact title (T2).** `NetHackWikiService.GetArticleResolved` takes
  the first title/filename hit whose normalised title equals the normalised request — trimmed,
  internal whitespace collapsed, lower-cased, the rule `NetHackWikiViewTool` already applies when it
  decides whether to prepend a resolution line — and falls back to the top hit when none does. The
  title query widens from 5 hits to 8 so a stem-equal title cannot crowd the exact one out of the
  window; the candidate list keeps its first-5 semantics. Under Lucene's English stemmer
  *Spellcasting* and *Spellcaster* reduce to the same token, which is how the top hit came to be the
  wrong article.
- **The four assessor levels are required, and the assessor's text is kept (H1).**
  `BenchmarkAssessmentParser` reads `accuracyLevel`, `completenessLevel`, `concisenessLevel` and
  `readabilityLevel` through `TryGetIntProperty`; a missing or non-numeric one fails the parse with a
  message naming the field, which the existing per-question retry feeds back to the assessor, and a
  second failure follows the existing parse-failure path to `AssessmentStatus.Failed`. A level of 0 is
  now something the assessor stated rather than something the parser supplied. Every graded answer
  stores the assessor's final text in `BenchmarkRunAnswer.AssessmentRawText`, capped at 8,000
  characters, whether or not the parse succeeded.
- **A collapsed dimension is flagged and read twice (H2).**
  `BenchmarkVerdictConsistency.IsDimensionOutlier` is true when exactly one of the four levels is 1 or
  below while the other three are 3 or above, and neither the assessor's comment nor that dimension's
  evidence names a defect of that kind — the class's own defect and omission vocabulary for Accuracy
  and Completeness, and *filler / rambling / verbose / padding / tangent / repetition* and *format /
  markdown / heading / table / garbled / unreadable / wall of text / incoherent / disjointed* for
  Conciseness and Readability, which carry no evidence string of their own. Answers that do not count
  toward the quality index are excluded at the call site, so a provider error graded 0/0/0/0 never
  qualifies. The verdict carries `BenchmarkAnswerFlags.DimensionOutlier`, is counted into
  `DimensionOutlierAnswerCount`, appears in the Run Integrity breakdown, in an Assessor Findings line
  and as a per-question harness note, and triggers a second opinion — placed after `OmissionAsAccuracy`
  and before `UnverifiedClaims`, so the stronger triggers keep their priority. Advisory: no index moves.
- **The detectors read more of the assessor's vocabulary (H3).** `UnverifiabilityRegex` also matches
  *not supported* (outside the *by the rubric* form it already carried), *not established*, *does not
  define*, *lacking / lacks / without / no source-level or implementation detail or precision*, and
  *below level 6 beyond*; `UnverifiabilityDenialRegex` reads *incorrect* and *wrong* as denied defects,
  so *"no incorrect claim"* and *"nothing wrong"* no longer veto the flag; and `OmissionRegex` matches
  *never stated / states / mentioned* and *is not stated*. The five run-42 evidence strings are unit
  tests, alongside four strings from the same run that name a real defect and must stay unflagged.

### Cross-Model Comparison Round (2026-09-12) — No Version Bump

*Prompted by runs 43–46.* Nothing here grades anything: `BenchmarkAssessmentPrompt.HarnessVersion`
stays at **27**, `ScoringMethodVersion` at **10**, and `CandidateSystemPromptSha256` and
`ToolGuidesSha256` do not move. The round repairs the Admin → AI Benchmark → Run History →
*Cross-model comparison* wizard, which the four-run set had exercised harder than any earlier round.

**The wizard is four steps, not three.**

| Step | Title | Reachable when |
|---|---|---|
| 1 | Sources | always |
| 2 | Comparability & filters | a comparison has been computed |
| 3 | Table | a comparison has been computed |
| 4 | Figures | something in it can actually be charted |

The comparison table used to sit at the bottom of step 2, below the filters, the caveats and the
exclusions, and could not leave the screen. It is now step 3 of its own, and step 4 is the figures.
A set that no figure can draw therefore still opens its table: step 3 is reachable on a comparison
alone, and only step 4 is gated on a chartable entry.

- **The table step carries the provenance line the figures already carried** — suite, pricing basis,
  the reference condition's must-match signature abbreviated to twelve hex characters, and the time
  the comparison was computed — so an exported table is matchable against the wizard's methods block
  and against an exported figure from the same comparison.
- **Eight export formats**, chosen from the *Table export format* select and written by **Download
  table**: **Excel (`.xlsx`)**, CSV, TSV, Markdown, JSON, HTML, PNG and WebP. Excel is first and is
  the default, because it is the format that opens correctly on a Windows admin's machine whatever
  their list separator; the CSV and TSV writers carry a UTF-8 BOM and CRLF rows for the same reason.
  The `.xlsx` file has a *Comparison* sheet with a frozen bold header, typed numeric columns with
  per-kind formats, and a second *Provenance* sheet carrying the fields above and one row per set
  notice. Machine formats (XLSX, CSV, TSV, JSON) carry raw values; human formats (Markdown, HTML,
  PNG, WebP) carry the text exactly as the on-screen table prints it, the same formatters serving
  both so the screen and the file cannot drift. CSV and TSV prefix a text cell beginning with `=`,
  `+`, `-`, `@`, tab or CR with an apostrophe (OWASP formula injection); a typed XLSX string cell is
  never evaluated and needs no guard.
- **The export is the whole matching set, not the visible page.** Every entry passing the current
  column filters, in the current sort, across all pages — and the status line says so, naming the
  file, the row count and the scope.
- **Clipboard copy beside every download.** The table offers **Copy as Markdown**; each figure card
  offers an icon-only **Copy figure** that writes the composed image — caption, notices and all — to
  the clipboard. Copies are always PNG, because browsers reject `image/webp` in a `ClipboardItem`.
  Every clipboard path feature-detects `navigator.clipboard` and `ClipboardItem`, reports *copied*,
  *unsupported* or *refused* inline, and never throws. There is deliberately no *Copy all figures*:
  an operating-system clipboard holds one image, so a batch would silently keep only the last.
- **The condition badge opens a dialog, not a tooltip.** The info button beside a source's
  *Condition X* badge in step 1 used to show a hint popover holding every differing key's full
  serialised configuration as one unbroken string — about 1,200 characters on run 46.
  `#conditionDetailDialog` now lays the same information out one row per differing key: the key's
  label and machine name, its kind as a text badge (*Fundamental*, *Candidate*, *Instrument*,
  *Speed and cost* — text plus a hue, never hue alone), the one line saying what a difference on it
  costs a comparison, and this source's value beside the reference condition's. A
  `key=value;key=value` configuration is split into its fields with the changed ones marked; a
  digest is abbreviated with the full value on its copy control; anything longer than about 600
  characters collapses behind an *Expand*. A source whose own runs disagree gets the
  self-inconsistent explanation and its keys instead. The whole thing copies as Markdown.
  The button is offered only where the source actually differs from the reference condition.
- **The *Model profiles* figure draws again.** `app.config.ts` registered `ScatterController`,
  `BarController`, `LineElement` and `PointElement` but **not `LineController`**, while
  `buildProfilePlot` builds a `type: 'line'` chart. Chart.js keys controllers by type id, and
  `ScatterController` being a `LineController` subclass does not register `'line'` — so the
  directive threw *"line" is not a registered controller* and the canvas stayed blank, on screen and
  in the offscreen export path alike. The registrable list now lives in one module,
  `app/chart-registrables.ts` (`APP_CHART_REGISTRABLES`, provided by `AdminComponent` through
  `provideCharts`), imported by the component spec as well so the two cannot drift apart again, and a spec asserts the profile card renders three line
  datasets rather than asserting a configuration object.

`write-excel-file` is the one new client dependency. It is reached through a dynamic import inside
the XLSX encoder alone, so it builds into its own lazy chunk and neither the initial bundle nor the
admin chunk carries it until someone exports a spreadsheet.

### Harness Version 28 Updates

Prompted by benchmark runs 47 and 48 (2026-09-12; GPT-5.6 Luna @ `max` and Gemini 3.7 Flash @
`medium`, a Tier A pair on one roster). `ScoringMethodVersion` stays **10** — nothing here changes
what a quality score is — and `CandidateSystemPromptSha256` does not move. `ToolGuidesSha256` does
not move either, which is precisely why the harness stamp matters this round: the tool-data change
below is carried by a file no fingerprint covers.

- **`AD_SAMU` is described by what the attack steals.** `Overseer/Data/flag_descriptions.json` read
  *"hits, may steal Amulet (Wizard)"*, and every candidate that called `get_monster_stats` for Master
  Kaen framed his theft attack around the Amulet of Yendor. `stealamulet` (`src/steal.c:655-701`)
  takes the hero's **quest artifact** first and reaches the Amulet branch only for a monster carrying
  `M3_WANTSAMUL`; Kaen carries `M3_WANTSARTI`. The entry now reads *"hits, steals the hero's quest
  artifact (monsters that want it); steals the Amulet of Yendor only for a monster that wants the
  Amulet, such as the Wizard"*. The file is loaded at startup by
  `SourceCodeService.LoadFlagDescriptions` from the published `Data/` directory and is **not** part
  of `ToolGuidesSha256`, so `HarnessVersion` 27 → 28 is the only record that the tool's output
  changed. This is a production tool result, so the fix reaches the chat assistant and the benchmark
  candidate identically.
- **The claim verifier checks a magnitude where the property is applied.** Instruction **3b** follows
  3a in `BenchmarkClaimVerificationPrompt`: a claim about the magnitude or tier of a resistance or
  property is checked against the code that applies the property — the enlightenment strings in
  `src/cmd.c` and the resistance rolls in `src/zap.c` — not against the code that grants it, because
  how an intrinsic is acquired says nothing about how much it protects. Run 48's Q13 refutation of a
  50 % fire-resistance claim was wrong in exactly that way (verifier-caution instance 11). The
  verdict was advisory and entered no index; the clause is the response, and deleting it is the
  rollback.
- **The Speed Index is recalibrated: `SpeedTargetMs` 15,000 → 2,000, `SpeedDecayK` 20 → 12**
  (`SpeedDifficultyScaling` stays 1.0). The old pair saturated — run 48 sat at the ceiling on 18 of
  18 answers, and three consecutive rounds read the median model time instead of the index because
  the index had run out of resolution at the top. The floor stays unreachable inside every band's
  timeout, which is invariant 1 of `BenchmarkScoringConstants`:

  | Band | Lowest difficulty | Target(q) | Floor at | Timeout | Margin |
  |---|---|---|---|---|---|
  | Simple | 1 | 2,020 ms | ~615 s | 420 s | ~195 s |
  | Intermediate | 36 | 2,720 ms | ~828 s | 600 s | ~228 s |
  | Advanced | 71 | 3,420 ms | ~1,041 s | 720 s | ~321 s |

  The floor ratio is $2^{99/12} \approx 304.4$. Invariant 2 still binds at the top: a 3.4 s answer at
  difficulty 61 scores 99, not 100. Under the new constants run 48 recomputes to ≈ 86 with none at
  the ceiling, run 47 to ≈ 53, and a 15 s median run to ≈ 70.
- **The speed constants left the quality comparability signature.** The three of them are no longer
  in `BenchmarkScoringProfileService.CanonicalSignature`, which the `ScoringProfile` **Instrument**
  key hashes; they are rendered by a new `SpeedCalibrationSignature` and reach the ladder through a
  new `SpeedCalibration` key of kind **SpeedAndCost**, `DegradesSpeed` true and `DegradesCost` false.
  Two runs on opposite sides of the recalibration are therefore **QualityComparable**, with the speed
  aggregates flagged degraded — rather than NotComparable on every quality dimension for a reason no
  quality score can read. The key is also in `BenchmarkCrossModelComparability.DegradingKeys`, which
  is enumerated rather than derived from the kind: a speed-and-cost key left out of that list is
  treated as must-match and would exclude every point across the boundary from every chart.
  Consequences for existing data: stored **group analyses** hash the old key set and should be
  re-analysed from the Multi-Run tab (the standing caution on the scoring-profile key already says
  so); runs at or below 48 keep their old-scale Speed Index until an administrator uses the per-run
  **Rescore** action, which recomputes quality from stored levels under identical weights and so
  leaves the Intelligence Index untouched by construction; and a run with no profile snapshot reads
  `(none)` on the new key exactly as it does on the profile key.
- **Data-only migration `RecalibrateBenchmarkSpeedIndex`.** The columns already exist, so the C#
  defaults alone would leave every stored profile on the old scale. `Up` moves profiles still holding
  exactly 15,000 / 20.0 to 2,000 / 12.0; `Down` reverses it under the mirrored guard. A profile an
  administrator has tuned is left alone in both directions.
- **The model-comparison speed axis is the candidate's own model time.** `SpeedMeasure` gains
  `meanModelTime` (the default) and `totalModelTime` beside `ttftP50` and `speedIndex`; both speed
  scatters and the profile figure read the selected measure, and the comparison table and every
  export format carry *Model time / question* and *Suite total*. The server side of it is
  `BenchmarkGroupSpeedStatistics.ModelTimeMeanMs`, `TotalModelTimePerRunMeanMs`,
  `PerRunTotalModelTimeMs` and `TotalModelTimeStandardDeviationMs`, computed over the same pooled
  answers and item-set restriction as the existing TTFT figures, and surfaced on
  `BenchmarkModelComparisonSpeedDto` and in the group report. TTFT stays available and stays the
  perceived-latency figure; model time is the turn duration less tool I/O, which is what the two
  runs actually differ on.
- **A run or a series that finishes plays a sound.** The Run Benchmark tab carries a persisted
  *completion sound* setting, on by default, with a *Test sound* button that also satisfies the
  browsers that require one user gesture before programmatic playback. A single run chimes once; a
  series chimes once at the end and never per member; a run opened from history already terminal
  never chimes. When the sound is enabled the run and series polls keep going in a hidden tab at a
  15-second cadence instead of pausing — browsers throttle background timers to roughly once a minute
  after five minutes, so the chime can lag by up to a minute — and the document title carries a
  "✓ " prefix until the tab is revisited. Blocked playback is reported in the dialog rather than
  swallowed. From harness 32 the sound is armed on Start, an optional desktop notification sits beside
  it, and the tab holds a Web Lock while it watches live work; see *Harness Version 32 Updates* below.

### Cross-Model Comparison UI Polish (2026-09-13) — No Version Bump

*Prompted by the wizard's own use on runs 46–48.* Nothing here grades anything:
`BenchmarkAssessmentPrompt.HarnessVersion` stays at **28**, `ScoringMethodVersion` at **10**, and
`CandidateSystemPromptSha256` and `ToolGuidesSha256` do not move. Six presentation changes to the
*Cross-model comparison* wizard and, for the cost rule, to the admin benchmark views around it.

- **The condition-detail dialog is full screen.** `#conditionDetailDialog` carries
  `.gh-dialog-fullscreen` rather than sizing itself, which is what the wizard and the Suite Health
  dialog already use, so the key table's *meaning* column widens from 40ch to 52ch and a source that
  differs on many keys needs less scrolling. Light dismiss goes with it: a full-screen dialog's
  backdrop shows only as an 8px ring, which is too thin to be an honest click target, so `closedby`
  is absent and Escape and the dialog's own controls are the ways out.
- **The dialog saves as well as copies.** *Download as Markdown* sits beside *Copy as Markdown* and
  writes the same text to `comparability_<source>_<yyyyMMdd_HHmmss>.md`, for a reader who wants the
  comparability record in the same folder as the exported table and figures rather than on a
  clipboard that the next copy overwrites.
- **The condition badge and its info button are one flex unit.** `.csp-condition-cell` centres them
  on each other on one line and, where the column is too narrow for both, gives the wrapped button a
  vertical gap instead of the horizontal offset the old `margin-left` left behind.
- **Costs print four decimals everywhere in the admin benchmark area** — run cards, the cost panel,
  multi-run cost statistics, the comparison table, the figures' axis ticks and their end labels. The
  three formatters that split at a dollar (`formatCostAmount`, `formatAmount`, `formatCost`) now pass
  a fixed `'1.4-4'`, and `formatUsd`/`formatUsdText` a fixed `toFixed(4)`. Zero prints `$0.0000`;
  thousands separators stay where a `DecimalPipe` already produced them. A sub-cent candidate and a
  multi-dollar one line up on the decimal point, which is the comparison the whole area exists for.
  In the comparison figures four is now only the default: *Style › Number format* sets the decimals
  of bar value labels, scatter value plates, tooltips and the profile's range labels, and the chart
  module no longer has a `formatUsd` of its own. Run cards, axis ticks and the comparison table and
  its exports keep the formatting described here (see *Comparison Figure Number Format and Axis
  Titles (2026-09-24)*).
- **The cost panel's bars carry value labels.** Only the cost panel: the label is drawn past the SD
  whisker by a scriptable `offset` that measures the whisker in pixels from the value scale, and the
  scale takes `grace: '12%'` so the tallest bar's label is not clipped. `grace` is ignored where a
  scale has an explicit `max`, which the quality and speed panels do have — they keep
  `datalabels.display: false`. `renderPlotOffscreen` forwards the same plugins and shallow-copies the
  options, so an exported figure carries the labels the screen does.
- **Every axis title is two lines**: what the axis measures, then *lower is better*, *higher is
  better*, or — on the profile figure — *up is better on every axis*. Chart.js draws one line per
  element of a `string[]` title, so the direction is no longer an em-dash suffix that a narrow figure
  truncates first. The direction line appears only while the figure's Better badge is hidden, and a
  bar value-axis title can also move its final parenthetical to a line of its own (see *Comparison
  Figure Number Format and Axis Titles (2026-09-24)*), so a title is one to three lines.
- **WebP exports choose a quality.** The format option reads exactly *WebP*, and a quality select
  (75, 80, 85, 90, 95 or 100, default **100**) appears beside it only while WebP is chosen. The
  figures and the table hold the setting separately, as they already hold their formats separately.
  `canvas.toBlob` has no lossless flag; 100 passes `1.0`, which Chromium encodes losslessly and other
  engines encode at their highest lossy quality, so the label claims neither. The repository's
  quality-85 convention governs **shipped image assets**, not an admin's one-off export of a figure
  they are about to paste into a report.
- **Download table asks which columns to write.** A native `<dialog>` lists all 26 columns with every
  column that holds no value on any exported row pre-unticked and marked *empty* — for a fully
  comparable, unscheduled set that is *Scheduled price change*, *Differs on*, *Speed degraded by* and
  *Cost degraded by*. *All columns* and *Only columns with values* set the whole grid; the Download
  button refuses an empty selection; the choice is remembered for the wizard's lifetime. The file
  keeps `COMPARISON_TABLE_COLUMNS` order whatever order the boxes were ticked in, and the status line
  ends `…, N of 26 columns.` The chooser stops `cancel` and `close` from propagating, or the wizard
  dialog containing it would close too.
- **The comparison table stops wrapping mid-value.** Eight columns rather than ten: *Model · R ·
  State · Intelligence Index · Speed Index · Timings · Candidate $ / question · Notes*, where
  *Timings* is one `<dl>` stacking model time per question, the suite total and TTFT P50/P90. Every
  multi-part cell is a flex column, so a badge that wraps below its value gets a 4px gap and no left
  offset; numbers carry `nowrap`; the interval basis is clipped to one line with its full text in the
  tooltip and, unchanged, in the export. Sorting on screen by suite total and by TTFT P50 is gone
  with their columns — sorting by *Timings* sorts on model time per question. **The exported table
  still carries all 26 columns**, so nothing is lost from the artefact, only from the screen.

### Model Comparison Question Count (2026-09-23) — No Version Bump

*Prompted by a figure preview whose badge read "16 questions" for an 18-question suite.* Nothing
here grades anything: `HarnessVersion`, `ScoringMethodVersion`, `CandidateSystemPromptSha256` and
`ToolGuidesSha256` do not move. The comparison is computed on request from stored data.

- **The questions badge counts scored questions against the suite.** It reads `18 questions` when
  every charted entry scored every suite question, `16 of 18 questions` when fewer are scored, and
  `15–16 of 18 questions` when the entries differ; the accessible label spells it out as *16 of the
  suite's 18 questions scored*. The scored count is the Intelligence Index's real denominator: an
  answer counts only when it is `Ok` (or a model-produced empty answer), graded, and graded against
  the question's **current** rubric revision. Before, the badge showed the first charted entry's
  scored count as though it were the suite size. The *Number of questions* style toggle still hides
  it.
- **Three new fields on `BenchmarkModelComparisonQualityDto`.** `SuiteItemCount` is the suite's
  question count now; `RevisedItemCount` counts questions whose every otherwise-scored answer was
  graded under an older rubric revision (a rubric edit or rubric-repair import after the run);
  `UnscoredItemCount` counts questions with no scored answer at all — failed, skipped, canceled,
  ungraded or never asked. `ItemCount + RevisedItemCount + UnscoredItemCount == SuiteItemCount`
  always, because both new counts are taken over questions missing from the statistics.
  `BenchmarkGroupStatistics` and Multi-Run Analysis are unchanged.
- **Coverage notes on every figure.** When questions are left out, the set-level notes — shown above
  the figures, in the preview dialog and in every export — say why: one *info* note for revised
  rubrics (*2 of the suite's 18 questions are left out: their rubrics were revised after these
  runs…*), and one *warning* per plotted entry with unscored questions, naming it, since two indices
  over different item sets are not strictly the same exam.
  Beside it, a *warning* per entry whose quality lists `WithheldRunIds` (the entry's runs whose own
  Intelligence Index is withheld, ascending): *{label}: run #12 has its own index withheld because a
  question failed at the provider; this figure is over its scored answers.*, or for several *{label}:
  runs #12, #15 have their own index withheld because a question failed at the provider; this figure is
  over their scored answers.* The unscored-questions note cannot stand in for it: a question that failed
  in the withheld run but was scored in another run of the same group or series leaves no unscored
  question, so without this note the entry would carry no warning at all. A battery entry never lists
  any: a battery's members exclude withheld runs (`BenchmarkBatteryPlanner.UnusableReason`), as the
  report-pack fact sheet already does (`ai-benchmark-report-pack.md`, *quality.withheldRuns*).
- **The whole-suite cost is each entry's own mean run cost** (`cost.candidateCostPerRunUsd`), not
  `$ / question` multiplied by the first entry's count. It no longer depends on any item count, so
  entries with different scored counts are no longer rescaled by the wrong one. Where the counts
  agree the values are unchanged.
- **The cost axis title** reads *Candidate cost of one suite run (USD)*, without a question count:
  the run paid for every question it asked, not only for the scored ones.

### Cost per Question Denominator (2026-09-23) — No Version Bump

*Prompted by the Model Comparison question-count fix, which found that `$ / question` divided by
scored items.* Nothing here grades anything: `HarnessVersion`, `ScoringMethodVersion`,
`CandidateSystemPromptSha256` and `ToolGuidesSha256` do not move. Both views compute on request
from stored data.

- **The defect.** `BenchmarkGroupStatistics.ComputeCost` divided the mean cost per run by the number
  of items with at least one scored answer. The numerator is a different population: run token
  totals are summed over **every** answer row, whatever its status, so the spend on a
  `ProviderError`, a `Canceled` or an ungraded answer, and on an answer graded under an older rubric
  revision, was in the numerator while its question was out of the denominator. 18 asked and 16
  scored overstated `$ / question` by 18/16 = 12.5 %. It reached the Model Comparison table, detail
  row, scatters and table exports, the Multi-Run *Per question* stat, and the Multi-Run report's
  *Cost per question* line.
- **The denominator is questions asked.** `CostPerQuestion = MeanCostPerRun / QuestionsAskedPerRun`,
  where `QuestionsAskedPerRun` is the answer rows of the costed runs (the runs with a
  `BenchmarkGroupRunCost` row, whose spend is the numerator) divided by their number. A run has one
  row per question it asked: a failed-question re-run overwrites its row in place, `Skipped` is
  never assigned, a deleted question's rows keep their tokens with a null question id, and a run
  cancelled part-way has rows only for the questions it reached. The ratio of totals, rather than a
  mean of per-run ratios, keeps `CostPerQuestion × QuestionsAskedPerRun == MeanCostPerRun` exact.
  The value is null when a cost row names no member run, or when the costed runs have no rows.
  Rejected: the suite's question count (wrong for a cancelled run and for a suite that changed after
  its runs), and answers that count toward the index (today's defect over answers instead of items).
  A separate *cost per usable answer* would be a new metric, and is out of scope.
- **New fields.** `BenchmarkGroupCostStatistics.QuestionsAskedPerRun` and
  `BenchmarkModelComparisonCostDto.QuestionsAskedPerRun`; the latter is null whenever pricing did not
  resolve, as the other cost fields are.
- **Labels.** The report line reads *Cost per question: $0.0183 — $0.3300 mean per run over 18
  questions asked per run.* The Multi-Run *Per question* stat adds *over 18 questions asked per
  run*; the Model Comparison single-entry cost tile adds *— over 18 questions asked per run*. P1's
  cost axis reads *Candidate cost of one suite run (USD, 18 questions asked)* when every charted
  entry asked the same number of questions, and *(USD)* otherwise.
- **Stored analyses keep their old figure and say so.** A Multi-Run analysis stored before this
  change has no `QuestionsAskedPerRun`, so its `CostPerQuestion` is still over scored items. The
  report says *divided by items with a scored answer, not by questions asked. Recompute the analysis
  for the per-question-asked figure.* and the view says *over scored items; recompute for per
  question asked*. Stored blobs are not rewritten: they are a record of what was computed, and
  recomputing is one click.
- **What moves.** `$ / question` drops wherever answers were lost or rubrics revised, by the ratio of
  scored to asked. Whole-suite cost does not change: it is each entry's own mean run cost.

### Runs Are Independent of Later Suite Changes (2026-09-24) — No Version Bump

*Prompted by a Model Comparison of two old runs whose step 4 left questions out because their
rubrics had been edited since.* A finished run is a closed record: editing, adding, deleting or
reordering questions or rubrics, replacing or editing the board, and renaming or deleting the suite
change nothing an old run shows, how it is re-graded, or how it compares. No suite operation is
refused because old runs exist. `HarnessVersion` and `ScoringMethodVersion` do not move: a new run's
grading input is byte-identical — the same rubric and board, now read from the run's own copy.

- **The exam record** (migration `AddBenchmarkRunExamRecord`). Each answer stores the rubric it is
  graded against (`ExpectedPointsUsed`, with `ExpectedPointsRecorded` separating "no rubric" from
  "not known"), written when the answer row is created. Each run points at the board it was asked
  and graded with (`BoardSnapshotId`) in the new append-only, content-addressed
  `BenchmarkRunBoardSnapshots` table, written at launch beside the `GameSnapshot*Used` fields, and
  records `DefaultSuiteVersionUsed`. See § 5 for the fields.
- **The backfill, and its limits.** The migration records an answer's rubric only where its question
  still exists at the revision the answer was made against — every text, band or rubric write bumps
  `ItemRevision`, so an equal revision means an equal rubric — and links every run to a board record
  where a live board still has the hash the run recorded; a `THROW` self-check fails the migration
  if a run whose board still exists is left unlinked. What it cannot recover:
  - an answer whose question was edited or deleted before this change has no recoverable rubric;
  - an answer from before `AddBenchmarkQuestionIdentity` (2026-09-03) has no `ItemRevisionUsed`, so
    its rubric is not provable and stays unrecorded even when the question is unchanged;
  - a run whose board was replaced or edited before this change has no recoverable board;
  - a backfilled board carries today's digest, which matters only to final synthesis;
  - `DefaultSuiteVersionUsed` stays null for old runs, and the report prints the key alone, as it
    effectively did before.
- **Statistics read the runs, not the suite.** `BenchmarkRunExam.Build(runs)` builds detached
  questions from the answer rows (§ 4, *Stable item identity*). `ItemRevision` is the highest graded
  revision among a question's counted answers, `AssessedDifficulty` the rounded mean of the answers'
  weights, and text, order and rubric come from the newest run. Group statistics, Multi-Run analysis
  and Model Comparison compute over it; a group whose suite was deleted now analyses rather than
  refusing, and a comparison entry of a deleted suite is measured rather than excluded. Mixed
  revisions across runs already differ on the Fundamental key `SuiteItemRevisions`, so such a set is
  *not comparable* and never pooled.
- **Re-grading an old run reads its record.** `BenchmarkRunExamRecord.Rubric(answer)` and
  `.Board(run)` replace every live-suite lookup on the grading paths — re-run failed questions,
  re-run one answer, re-assess (applied and trial), retry failed assessments, retry claim
  verification, rerun synthesis, the outlier sweep, the sample top-up and assessor calibration — and
  `BenchmarkBoardGuard` checks the run's board record. Where the record is missing, the operation
  refuses the whole run before anything changes: the controller returns `400` with a message starting
  *Refused:* that names the questions by stored order (the *Action Error* box shows it), and the service
  guards again, restoring the run's terminal status with the message in `ErrorMessage`. Assessor
  calibration instead skips answers without a recorded rubric and logs the count. Today these
  re-grades would have used the wrong rubric or none, silently.
- **DTO changes.** `BenchmarkModelComparisonQualityDto.SuiteItemCount` is renamed `ExamItemCount` (the
  questions these runs were asked) and `RevisedItemCount` is removed: nothing is left out for a later
  rubric edit any more, so the revised-rubric coverage note is gone and the questions badge reads
  *18 questions* for a fully scored 18-question exam, whatever the suite holds now.
  `ItemCount + UnscoredItemCount == ExamItemCount`. The run detail DTO gains `GameSnapshotSha256Used`
  and `HasBoardRecord`, and `GET api/admin/benchmark/runs/{id}/board` returns the run's board record
  (`404` without a board, `409` when it is unknown). *View Game Snapshot* on the run detail opens that
  board read-only.
- **The `Compare` guard.** `BenchmarkGroupStatistics.Compare` pairs an item only when both sides'
  `ItemRevision` agree; the rest go to the new `BenchmarkGroupComparison.RevisionMismatchedItemCount`,
  and the report and Multi-Run note say so. `UnpairedItemCount` keeps meaning "present on one side
  only".
- **Names.** Group DTOs, group report file names and the comparability index show the name the runs
  recorded (`SuiteName`), not the live suite's.
- **Suite-operation hygiene.** `ReorderQuestions` returns `400` unless its list is a permutation of
  the suite's question ids, and a refused *Delete Suite* (a run of it in progress) now shows its
  message instead of failing silently.
- **Stored Multi-Run analyses keep their figures until recomputed.** Sets graded under since-edited
  rubrics move when recomputed: their questions are no longer left out.
- **Model Comparison, step 3.** *Download table* and *Copy as Markdown* are icon-only `.action-btn`s
  (file-with-arrow and copy glyphs) with `interestfor` tooltips and `aria-disabled` when there is
  nothing to export, vertically centred beside the format select with a 12 px gap. The download
  button's name follows the selected format (*Download the table as Excel (.xlsx)…*).

#### The single-answer re-run keeps the run's provenance

**The defect.** Re-running one answer called `PopulateInstrumentFingerprint`, overwriting the run's
`CandidateSystemPromptSha256`, `CandidateSystemPromptText`, `ToolGuidesSha256` and the three corpus
heads with the values current at re-run time, and cleared `CompletedAtUtc`, so the run's end moved to
the re-run's end and its elapsed wall time absorbed the whole gap (a re-run that threw left no end
time at all). Those fingerprints are what the comparability keys and the report's reproduction line
read, so one re-run under a changed prompt relabelled every untouched answer and could move the run
into or out of a comparison group; and the report's *Re-run under a different instrument* warning could
never fire for it.

**The fix.** Both re-run paths start through `BenchmarkService.BeginRerun`, which records the
re-run's own prompt hash, ToolGuides hash and harness version in the `Rerun*` columns and opens its
span; the single-answer re-run keeps `CompletedAtUtc`, closes `RerunCompletedAtUtc` on success,
error and cancellation, and finalizes with `preserveCompletedAt: true`. Its endpoint sets
`RerunStartedAtUtc` and clears `ErrorMessage` when it flips the run to Running, as the failed-question
endpoint does. The `Rerun*` columns now describe the most recent re-run of either kind; the report's
block reads *Repaired by a re-run*, or *Re-run under a different instrument* when the prompt or
guides moved.

**Known limit.** A run already re-run this way keeps the overwritten values: the originals were not
kept anywhere.

### Comparison Figure Number Format and Axis Titles (2026-09-24) — No Version Bump

*Prompted by a cost panel whose value-axis title, `Candidate cost of one suite run (USD, 18 questions
asked)`, was longer than its axis.* Display only: nothing here grades anything, and
`HarnessVersion`, `ScoringMethodVersion`, `CandidateSystemPromptSha256` and `ToolGuidesSha256` do
not move. Both settings live in step 4's sidebar, **Style** tab, and are stored with the rest of the
figure style in the browser (`overseer.modelComparison.figureStyle`, still `version: 1`); a style
stored before them reads both at their defaults.

- **Axis title line break** (Bar panels › *Values and axes*): *Automatic* (default), *Always* or
  *Never*. A title that ends in a parenthetical after a nonempty head can move that parenthetical to
  a second line, `Candidate cost of one suite run` over `(USD, 18 questions asked)`; nothing else is
  split, and `Model` never is. The *lower/higher is better* line, shown only while the Better badge
  is hidden, stays last. The tooltip keeps the one-line title. *Automatic* decides at every layout,
  in the value scale's `afterFit`: it measures the unbroken lines in the title's resolved font against
  the fitted axis length less 8 px, and where they do not fit it breaks the title and refits the
  scale once. The page, the preview and every export therefore decide independently, by their own
  axis length; pixel density alone does not change the decision, and a longer axis restores the
  unbroken title. The decision is written into each chart's own merged options, never into the
  figure spec, so two charts built from one spec can decide differently. Only bar value axes break;
  scatter titles are unchanged.
- **The limit.** One break is all there is. Where the head or the parenthetical alone is longer than
  the axis, or the title font is very large, the title still does not fit; it is drawn whole, with no
  ellipsis, no smaller font and no further wrapping. A longer axis (a taller preview, a wider
  container) or a smaller *Axis titles* size is the remedy.
- **Two Chart.js layout facts the break works around or lives with.** A second `fit()` recomputes
  the scale's tick-label padding from pixel state the first fit has already moved, and the layout
  sizes the axis from that padding, so the refit keeps the first fit's `paddingLeft/Right/Top/
  Bottom`. And in horizontal bars Chart.js fits the category axis at the full plot height, fits the
  value axis beside it, then refits only the category axis at the shorter final height: where that
  refit autoskips ticks the category axis narrows and the value axis ends up wider than the width
  its title was decided on. That can leave a break the final width did not need (seen with eight
  models and large axis text on a short plot); it never leaves a one-line title too long for its
  axis. Correcting it would take a second layout pass, which the break deliberately never starts.
- **Number format** — a section in every family (after bar *Values and axes*, trade-off *Labels and
  legend* and profile *Heading and badges*) with one select per measure the family shows: Intelligence
  Index, the selected speed measure, and the selected cost (the trade-offs always show *Cost per
  question*). Each option reads its decimal count and the family's first plotted value written with
  it, `1 (22.5 s)`, or a fixed example where nothing is plotted. Defaults: Intelligence Index **0**,
  Speed Index **0**, mean time per question **1**, total time for the suite **1**, TTFT P50 **2**, and
  **4** for every cost. The setting is per measure and shared by every family that shows it; switching
  the speed or cost measure shows that measure's own setting.
- **What it formats.** Bar value labels and bar tooltips, scatter value plates and scatter tooltips,
  the profile's tooltip and its real-value range labels. Values are written fixed-point with their
  trailing zeros; a value that rounds to zero never keeps a minus sign. **Not** axis ticks, which
  follow their own step; not run cards; not the comparison table or its CSV/XLSX exports. No value,
  domain, sort order, frontier or normalized coordinate is rounded.
- **Units.** Time decimals count in seconds. A millisecond display shows `decimals − 3` of them and
  never fewer than whole milliseconds, so settings 0–3 read alike there and can keep more precision
  than the seconds display would. Each family keeps its own unit rule — bars the largest plotted
  speed, scatters the resolved axis domain, the profile the largest plotted time — so the value text
  always agrees with its axis title, and a sub-second model on a seconds axis reads `0.9 s` rather
  than the `870 ms` it used to.
- **Resets.** The section's reset (*Reset visible number formats to defaults*) resets only the three
  measures on show; a hidden measure keeps its setting. The family resets (*Reset bar style* and the
  others) leave every number format alone.
- **Visible defaults changed.** The scatter and profile indices lose the fractional digit they used to
  print, mean and total times show one decimal instead of two, and every time value follows its
  figure's unit.

### Model Comparison: Three Steps, Theme and Fonts, View-Aware Sidebar (2026-09-25) — No Version Bump

*Prompted by exporting the comparison into slide decks and web pages, where a dark-only figure and a
content-sized table image rarely fit.* Display only: nothing here grades anything, and
`HarnessVersion`, `ScoringMethodVersion`, `CandidateSystemPromptSha256` and `ToolGuidesSha256` do
not move. With no stored settings the charts and the table image look exactly as before.

**Steps.** The wizard has three steps instead of four; the separate *Table* step is gone and its
table is a view of the last step.

| Step | Title | Holds |
|------|-------|-------|
| 1 | Sources | The runs and analysis groups to compare |
| 2 | Comparability & filters | *Scope* (pricing basis, comparability) and *Entries in the charts* |
| 3 | Charts & table | Every chart and the comparison table, with their settings and exports |

Step 3 is reachable as soon as a comparison exists. When nothing in the set can be charted, the two
chart views are `aria-disabled` with the reason shown, and the step opens on the table.

**Views.** Step 3 has four view tabs: **All charts** (grid), **Single chart** (eye), **Interactive
table** (table) and **Table preview** (image). The Interactive table is today's sortable, filterable
table in the application's own dark UI; the Table preview shows the table image on the Single chart
stage — same zoom, fit, pan and keys, with its own view state opening at Fit to screen — and always
previews the image export, with a note when another Table format is chosen. Leaving a chart view
releases the chart bitmaps; leaving the Table preview releases its bitmap.

**The sidebar follows the view.** Chart views show **Data · Theme · Charts · Download**; both table
views show **Data · Theme · Table · Download**. A tab shared by both sets stays selected across a view
change; only *Charts* and *Table* swap. A stored tab from before is migrated: `emphasis` → `data`,
`style` → `charts`, `export` → `download`.

| Setting | Charts | Table image | Tab |
|---------|:------:|:-----------:|-----|
| Speed measure, cost measure | ✓ | — | Data → Measures |
| Model order (incl. *Custom*), direction | ✓ | ✓ (rows) | Data → Model order |
| Emphasised models | ✓ | — | Data → Emphasis |
| Pricing basis, comparability, entries in the charts | ✓ | pricing basis only | step 2 |
| Theme, background, preview backdrop, font, weights, text colours, border | ✓ | ✓ | Theme |
| Per-family chart settings, axis title weight, plot frame | ✓ | — | Charts |
| Columns | — | ✓ (every output) | Table → Columns |
| Alternate-row shading, lines between rows | — | ✓ | Table → Row style |
| Image format and WebP quality | ✓ | ✓ | Download (shared) |
| Chart size | ✓ | — | Download → Chart size |
| Table format, table image size | — | ✓ | Download (table views) |

*Speed measure*, *Cost measure*, *Model order* and *Order direction* moved from step 2 to the Data
tab as radio groups, beside the charts they change; step 2 keeps what decides *which* entries can be
compared, and its note says where the others went. In the table views the Data tab shows only
*Model order*.

**Model order.** *Order by* offers Intelligence Index, Speed, Cost, Name and **Custom**. Custom shows
every entry in a list that is rearranged by dragging its handle, or with the handle's Move menu
(*Move to top*, *Move up*, *Move down*, *Move to bottom*), which is the keyboard and single-pointer
path, announcing each move. The list is seeded from the
order in effect, marks where the charts stop plotting (an entry dragged above the line enters the
charts), tags entries that are never charted *table only*, and *Reset custom order* returns it to
Intelligence Index, descending. *Direction* is disabled while Custom is chosen. The custom order lives
for the wizard session and is not stored. **One model order drives the charts and the table**: the
Interactive table, the Table preview and every table export follow it — so the table's default row
order is now the model order, and *State* is one header click away — until a column header is
clicked; *Use model order* (above the table and in the Data tab), and any change to the model order,
return to it. The charts and the table share one comparator, so they cannot disagree.

**Columns.** The Table tab's *Columns* section lists all 28 display columns — the eight on-screen
columns, some of which combine several values (*Model*, *R*, *State*, *Intelligence Index*, *Speed
Index*, *Timings*, *Candidate $ / question*, *Notes*), and the other twenty single values as columns
of their own — to show or hide with a checkbox and to reorder by drag and drop or with a row handle's
Move menu.
*Model* is always shown but can move. Quick actions: *Default columns* (today's eight, in today's
order), *Only columns with values*, *All columns*. One configuration drives the Interactive table,
the Table preview and every download and copy, and is stored per browser
(`overseer.modelComparison.tableColumns`). Reading formats (the on-screen table, the image, Markdown,
HTML) keep a combined column combined, worded as on screen; data formats (Excel, CSV, TSV, JSON)
write its parts as typed columns in its place. **No value is written twice**: a part shown as its own
column is left out of its combined cell, and in a data format a part already written is skipped.
Hiding a column that has an active filter clears that filter, with a status line. **The default
download columns changed**: a download used to write every populated column of the 26; it now writes
the eight on-screen columns (split into their parts in data formats). *All columns* restores the full
set in one click.

**Row style.** The Table tab's *Row style* section sets the table image's alternate-row shading
(*None*, *Light*, *Medium*, *Strong*, made from the text color at 5, 10 and 16 % opacity; *Medium* by
default, and a stored *Row bands* setting becomes *Medium* when it was on and *None* when it was off)
and its *Lines between rows*. It applies to the Table preview, the PNG and WebP downloads and Copy as
image; the Interactive table is not affected.

**Table export.** The step's separate table export controls and the download-time column dialog are
gone. The Download tab in the table views holds the **Table format** (Excel, CSV, TSV, Markdown,
JSON, HTML, or *Image (PNG or WebP)*), the **Table image size** and the shared **Image format**, a
scope line, and *Download table* / *Copy table*, which the view bar repeats. *Copy table* follows the
format: Image copies a PNG (also when WebP is chosen), Excel copies cells with an HTML fallback, HTML
copies a formatted table with a plain-text fallback, and Markdown, CSV, TSV and JSON copy their text
without the byte-order mark the files carry. Format, image format and WebP quality are stored per
browser (`overseer.modelComparison.download`); the charts' and the table's WebP quality are one
setting.

**Table image size.** Separate from the chart size, because a table and a chart are very different
shapes, and stored on its own (`overseer.modelComparison.tableImageSize`). Two modes:

- **Fit the table** (default): the image is as large as the table, at the chosen density — at the
  default 200 % exactly the content-sized 2× image the table was always written as.
- **A preset or a custom size**, in **plain pixels**: the table is laid out in `W / T × H / T`
  layout px for text size `T` and written at exactly `W·D × H·D` for density `D`, spanning the
  width. A size too narrow or too short is refused with the minimum named, and download and copy are
  disabled with that reason. In custom mode the section shows the *Fit the table* size at the current
  text size — `W × H px` for the shown columns and the rows passing the filters — as information,
  not a default; typed in, it fits the table with no spare space.

This deliberately differs from the charts' rule, which composes in a box of at least 960 × 540
layout px that density maps onto the bitmap, so a chart's content never changes with the resolution.
Under that rule whether a table fits would depend only on the aspect ratio and the text size, and no
pixel size could be named as "the size the table fits in". A table's content is fixed by its rows and
columns, so the useful question is how many pixels it needs, and plain pixels answer it.

**Theme and fonts.** The Theme tab reaches every chart and the table image, on the page, in the
previews and in every export, through one resolved theme:

- **Theme**: *Dark* (today's palette) or *Light* (measured on white, PowerPoint's default slide,
  with its own validated series hues `#2a78d6`, `#eb6834`, `#18a070`).
- **Background**: the theme's, **transparent**, or a custom colour. A transparent export carries
  alpha in PNG, WebP and the clipboard PNG. On the page a transparent figure is shown over a
  checkerboard or a chosen **preview backdrop** colour, which is never exported.
- **Font**: *Overseer default* or one of six self-hosted families (Inter, Roboto, Geist, IBM Plex
  Sans, Source Sans 3, Open Sans; see the data privacy framework § 3.2), loaded before anything is
  measured, with a status line when loading fails. Heading and label weights, 400–700.
- **Text colour**: heading and text colours, each following the theme unless set; warnings name
  headings below 3:1, text below 4.5:1 and series below 3:1 against the background, the backdrop
  colour, or the theme's own ground under the checkerboard. Warning notes, pricing badges, the accent
  and the series hues stay theme-owned.
- **Borders**: an optional figure border with width, corner radius (which also rounds the
  background, leaving transparent corners) and colour.
- **GnollBench logo**: on by default, in the top right corner of every chart and of the table image:
  the wide logo with the name or the square emblem, 16–96 px high (48 by default), in layout px so it
  scales with the text size. Drawn from 3248 × 850 and 843 × 843 sources so high-density exports stay
  sharp. The heading text narrows to leave room for it, and it takes at most 40 % of the image's width.

The Charts tab adds *Axis title weight* and *Frame the plot area* to the bar and trade-off panels.
All of it is stored with the figure style (`overseer.modelComparison.figureStyle`, still
`version: 1`, with new `appearance` and `table` records); a style stored before reads them at their
defaults.

### Model Comparison: Total Run Cost Measure and Column (2026-09-25) — No Version Bump

*Prompted by run cards and cost estimates, which need what one benchmark run of a model costs.*
Display only: nothing here grades anything, and `HarnessVersion`, `ScoringMethodVersion`,
`CandidateSystemPromptSha256` and `ToolGuidesSha256` do not move. No database change.

**What the total is.** The mean cost of one run behind an entry with every role included —
candidate, assessor, second opinion, claim verifier and final synthesis — and its sample SD across
the entry's runs (null at R = 1). Each run is costed by `ModelPricingService.ComputeRunRoleCosts`,
the function the run report's `### Harness Cost` prints, so on the *As-run* basis an R = 1 entry's
total equals that report's total. The endpoint carries it on the cost object as
`totalRunCostPerRunUsd`, `totalRunCostSdUsd` and `totalRunCostUnavailableReason`. It is computed on
its own path: grading roles never enter the per-run costs handed to `BenchmarkGroupStatistics`,
which sums every role it is given and would otherwise turn every candidate figure into a total.

**When there is none.** The total is null, with a one-sentence reason, when any run behind the
entry:

- **predates harness 15** (`BenchmarkModelComparison.PerRoleCostTrackingHarnessVersion`), which
  first recorded second opinion and final synthesis tokens as roles of their own. An older run's
  total would be understated rather than unknown, so it is refused;
- has no resolvable candidate price card; or
- has a grading role that spent tokens and has no price card (`BenchmarkRoleCosts.Incomplete`).

An excluded entry carries no cost object at all, so no total either.

**Pricing bases.** *As-run* reads each run's stored `PricingSnapshotJson` for every role, as the run
report does. *Current* prices every role from today's catalog for that role's stored provider and
model id, the same rule it already applies to the candidate; custom per-configuration overrides are
not consulted for any role on this basis, which keeps the grader and candidate figures consistent with each
other.

**The cost measure.** Step 3 → Data → Measures → *Cost measure* offers *Total run cost including
grading roles* beside the default *Candidate cost for the whole suite*. Candidate cost stays the
default, because it is what a model would cost as the chat assistant; grading spend is most of a
run and none of it transfers. The option is enabled only when at least two entries can be charted
and **every** one of them carries a total — an axis missing some bars would rank models on a figure
that is absent for some of them. Otherwise it is shown disabled, labelled *— not available*, and
the hint names the first entry without a total and why. A comparison that arrives without totals
while the total is selected falls back to candidate cost.

**The table column.** The step 3 table has a new default column, **Total $ / run, with grading**,
directly after *Candidate $ / question*. It prints the total, with `± SD` at R ≥ 2, and an
*Unavailable* badge whose tooltip carries the reason when the total is null. Like the other
combined columns it has three parts, each also offered as a column of its own in the Columns picker
(hidden by default): *Total $/run incl. grading* and *Total $/run SD* (money) and *Total $/run
unavailable because* (text). The data formats (XLSX, CSV, TSV, JSON) write the three parts as typed
columns; the reading formats (Markdown, HTML, the image) write the combined text, such as
`$1.2345 ± $0.0567`, or `— · <reason>`. The table now has 29 parts and 31 display columns, of which
9 are shown by default.

**Saved layouts.** The column layout in `overseer.modelComparison.tableColumns` is now written as
`version: 2`. A version-1 layout (or one with no version) is migrated once on load: the new column
is inserted right after *Candidate $ / question*, and shown when that column is shown. A version-2
layout is never migrated again, so an admin who hides the column keeps it hidden. Without the
migration the general repair rule would have appended the new column hidden, and it would have
looked missing to exactly the admins using the table.

### Model Comparison: Two Steps, Models and Prices in the Data Tab, About Dialog (2026-09-26)

*The separate Comparability & filters step was mostly a stopover: its explanation repeated the
wizard header, and its controls belonged beside the charts they change.* Display only: nothing here grades anything, and
`HarnessVersion`, `ScoringMethodVersion`, `CandidateSystemPromptSha256` and `ToolGuidesSha256` do
not move.

**Steps.** The wizard has two steps instead of three.

| Step | Title | Holds |
|------|-------|-------|
| 1 | Sources | The runs and analysis groups to compare |
| 2 | Charts & table | Every chart and the comparison table, with their settings and exports |

Step 2 is reachable as soon as a comparison exists, even one no chart can draw — it opens on the
table views in that case, as before. The footer button on step 2 is *Close*.

**Data tab groups.** The separate Comparability & filters step is gone; what it held now lives in
the Data tab, in this order:

| Group | Chart views | Table views | What it holds |
|-------|:------:|:-----------:|----------------|
| Models | ✓ | ✓ | One row per model with a **Show** checkbox (plot this model, up to the chart cap) and a **Highlight** checkbox (chart views only: draw it in gold and grey the rest) |
| Measures | ✓ | — | Speed measure, cost measure |
| Prices | ✓ | ✓ | Pricing basis |
| Model order | ✓ | ✓ | Order by, direction, custom order |

**Models.** The old step-2 *Entries in the charts* checklist and the Data tab's old *Emphasis* list
are one table now. Every model in the comparison gets one row with Show and Highlight checkboxes;
the Highlight column is shown only in the chart views, since a table view has no gold series to
draw. "Emphasise" is renamed *Highlight* in the UI only — the internal names (`emphasisKeys`,
`toggleEmphasis`, `isEmphasised`, `clearEmphasis`) are unchanged. Unticking Show takes a model out of
the charts only; it stays in the table. A model the server excluded has its Show box disabled and
an information tip with the reason.

**Strictness is gone.** The Comparability strictness filter (*Comparable and degraded* /
*Comparable only*) is removed; it duplicated Show, which already excludes a model from every
figure with the same effect, one row at a time and visibly. The *Strict comparability is on*
figure note that used to appear in exports can no longer appear, since there is no longer a
setting for it to report.

**Prices.** The pricing basis select — *Today's prices — fair across dates* (Current) and *Prices
at run time — what was spent* (AsRun) — moved from the removed step to its own Data tab group,
shown in both view groups since the table reads it too. Changing it recomputes the comparison
server-side, the same round trip *Recompute* makes.

**Recompute.** The view bar's *Recompute* control is now icon-only: a `.action-btn` with the
rotate glyph, `aria-label="Recompute the comparison"` and the tooltip *Recompute this comparison*.

**About.** The view bar also gains an *About* button (`#mc-about-trigger`, a `.btn-ghost` with the
help-circle glyph the source picker's *About conditions* button already uses, with visible text
*About*), carrying a count badge equal to the number of caveat notes while any exist. It opens an
**About this comparison** dialog (`#aboutDialog`) holding: a one-line summary; *Read these first*
(thinking levels differ across candidates; every model here has only one run); *Not in the
charts* (the entries that cannot be charted with the rest: a model measured differently, with the
keys it differs on behind a Details disclosure, or an entry refused for what it is, below) — this
is where the removed *Entries excluded from every figure* section's content now lives; *How to
read the charts*; and *Not shown as charts* (the server's refused measures, each with its
summary, an *Instead: …* line and a *Why* disclosure). The dialog's body renders only while it is
open, and it stops propagation of its own close and cancel events so they never reach, and close,
the wizard's own dialog.

*Not in the charts* also holds an entry refused for what it is rather than for a setup key: a
**run group with a `Running`, `Failed` or `Canceled` member** is excluded, naming the lowest-id such
member — *Excluded: member run #{id} of "{group}" is still in progress, so the group's figures are
not settled.* or *Excluded: member run #{id} of "{group}" ended {Status}, so the group cannot be one
point.* (`BenchmarkModelComparisonService.RefuseGroup`; a group whose members all ended `Completed`,
`CompletedWithLimits` or `CompletedWithErrors` pools as before). The panel's hint reads *These cannot
be charted with the rest. They are still in the table.*; an entry with differing keys is listed as
before, and an entry without them shows its label and its explanation, never *its measurement
setup*. The dialog's summary ends *1 is in the table only.* or *2 are in the table only.*, and the
report step's blocked reason reads *No model in this comparison can be charted, so none of them can
be the subject of a report.*

**Refetch and selection.** A refetch that returns the same set of entry keys — from changing
Prices or from Recompute — keeps the admin's Show and Highlight choices exactly as set. A refetch
whose entries differ reseeds both from scratch.

**Unavailable charts, by reason.** The chart views' unavailable line now names why, per shape:

- No models in the comparison: *"There are no models in this comparison."*
- Fewer than two models were measured the same way (nothing chartable, but the table still has
  everything): *"Fewer than two models were measured the same way, so there is nothing to chart.
  The table lists every model and why."*
- The admin unticked models under Show, down to fewer than two: *"Charts need at least two models.
  Tick more under Data → Models."*

### Model Comparison: Resizable Sidebar and Compact Toolbars (2026-09-26)

*Every view's actions now sit on that view's own toolbar row, and the view bar is reduced to the
sidebar toggle and the view tabs.* Display only: nothing here grades anything, and
`HarnessVersion`, `ScoringMethodVersion`, `CandidateSystemPromptSha256` and `ToolGuidesSha256` do
not move.

**About and Recompute** moved from the view bar to the right end of the step tab row
(*1. Sources · 2. Charts & table*), and show on step 2 only. Both are otherwise unchanged.

**Resizable sidebar.** The settings sidebar opens 26 rem wide, enough for its four tabs, and a
handle between the sidebar and the views resizes it between 18 rem and 40 rem (never more than half the
workspace). The handle is a WAI-ARIA window splitter (`app-pane-resizer`): drag it; or focus it
and use ArrowLeft / ArrowRight (16 px), Shift with them (64 px), Home and End; double-click resets
it. The width is remembered per browser as `sidebarWidth` in
`overseer.modelComparison.figureSidebar`. The handle disappears while the sidebar is collapsed, and
where the sidebar stacks above the views on a narrow window.

**One toolbar row per view**, each ending in a right-aligned group of icon-only buttons with
tooltips:

| View | Row |
|------|-----|
| All charts | Zoom · **Download all charts** |
| Single chart | Figure picker · zoom · **Copy** · **Download** |
| Table preview | *Comparison table* · zoom · **Copy table** · **Download table** |
| Interactive table | *Comparison table* (i) · **Copy table** · **Download table** |

- **Download all charts** is only on the All charts row. Its glyph is two download arrows into one
  tray — the one-chart Download glyph doubled — and its tooltip names the archive's size, density
  and format.
- **Single chart's Download** is icon-only; its tooltip reads *Download this chart — <size ·
  density · format>*, or why it will not.
- **Download table** is icon-only, named and tooltipped after the chosen format (*Download the
  table as Excel (.xlsx)*), beside Copy table.
- The rows stay on one line until the panel is under 44 rem wide; the zoom slider shrinks first.
  The Single chart's Previous, figure picker and Next form one group that never shrinks or wraps
  (`.mc-preview-figure-group`), the zoom group is the only group that shrinks, and its read-out is as
  wide as its text. Under 44 rem the row wraps with the figure group on its own line and zoom and
  export together on the next (2026-09-27; before then *Next* could wrap under the picker).

**All-charts tiles** each carry Copy, Download and Open in Single view in their top-right corner,
shown while the tile is hovered or holds keyboard focus, and always on touch screens. Copy and
Download are tab stops and do not open the chart in Single; Open stays out of the tab order,
because Enter on the tile already opens it.

**The sidebar's Download tab holds settings only.** Its *Download all charts*, *Download table*
and *Copy table* buttons are gone; the chart views' tab says where the chart downloads are, and the
table views' tab keeps its scope line.

**A compact Interactive table header.** The heading, two paragraphs, the *Computed* line and the
order line became one row and one line: *Comparison table* with an information tip (*Every entry
is listed here, charted or not. Point at a State badge to see why.*, also the table's
description) and the table's Copy and Download at the row's end, sticky while the table scrolls;
then *Computed … · Rows follow the model order: …*, with a link-style *Use model order* once a
header sorts the table. The paragraph on what a download holds was removed: the Download tab's
scope line says it, with the actual counts.

**Number format and weights.** In the Charts tab, each decimal-places choice is a compact select
of the digits 0–6 with the example value shown beside it rather than inside every option; in
Chromium browsers the open list is styled in the dark theme. Font weight choices read
*Regular (400)*, *Medium (500)*, *Semibold (600)* and *Bold (700)*.

### Model Comparison: Provider Colors, a Dotted Frontier and Profile Small Multiples (2026-09-27)

Part of the harness-41 round; nothing a run records changes, so this moves no key.

**Color means provider.** Every chart, the key and the table glyphs color a model by its provider,
using the existing validated three-hue palette: Google blue, Anthropic orange, OpenAI green (dark
`#3987e5` / `#d95926` / `#199e70`, light `#2a78d6` / `#eb6834` / `#18a070`); any other provider is the
neutral gray. `figure-theme.ts` `providerHue` maps them. Model names are carried by direct labels, and
the key lists the providers present. Scatter marks are circles; the table's glyph is a circle in the
provider's color (`.mc-glyph-provider-*`). The Highlight emphasis still overrides color. The P1 bar
panels, which colored by measure, color by provider too. The palette passes the dataviz validator on
all pairs in both themes (worst colorblind ΔE 9.4 dark, 8.7 light); four- and five-hue sets failed, so
per-model hues are not used on scatters.

**Trade-off charts (S1–S3).**

- **The Pareto frontier** is a dotted line (`borderDash [0, 6]` with round caps, `inkSecondary`, drawn
  over the marks) through the frontier models' own points, least to most favorable x — straight
  segments, with no staircase corners and no extension to the plot edges. A one-member frontier draws
  no line, and the highlight reads *"{model} is best on both axes"*.
- **Dominated models are faded**: drawn at 35 % opacity (fill, ring and whiskers) with their labels in
  muted ink; the key reads *Faded: another model is better on both axes*. The shaded dominated region
  and its style option (`dominatedShading`) are gone — a straight frontier would put non-dominated
  area under the shading — and a stored style carrying the option loads without it.
- **Labels are model names** by default (`scatterDirectLabels` on, `inlineValues` off), drawn as text
  with a 3 px surface halo and a 2 px provider-hue rule; values stay in the tooltip and the table.
- The accessible name adds *Pareto frontier: …* and *Faded: …*.

Artificial Analysis's shaded "most attractive quadrant" was considered and rejected: its thresholds
would be an arbitrary cut of five to eight plotted models, and the frontier already carries the
message.

**Model profiles (P2) are small multiples.** One tile per plotted model (up to 8), in entry order, in
`n ≤ 3 ? n : n ≤ 4 ? 2 : n ≤ 6 ? 3 : 4` columns. Each tile plots Intelligence, Speed and Cost on
shared scales where up is better: intelligence linear over the union of the plotted 95 % intervals (at
least 20 points wide, inside 0–100), speed and cost on inverted log scales over [best / 1.25,
worst × 1.25]. The tile's model is drawn in its provider's hue (2.5 px, markers with a surface ring,
its three values printed on the points, its intelligence interval as a whisker); every other model is
a thin gray context line; a dotted *Ideal* line marks the best value on every axis. The highlight reads
*No model is best on every axis.* when that is true. The notes say the speed and cost axes are log
scales and give each axis's real range, and the tile descriptions (`.mc-axis-ends`) give one line per
model ending in its weakest axis. Highlight emphasis outlines the selected models' tiles in gold.
`figure-export.ts` `renderTiledPlotOffscreen` renders each tile and stitches them into one plot, which
the All tiles, the Single stage, Download, Copy and the zip all use. The rejected alternative — one
overlay chart with provider colors and end labels — would have drawn four crossing green lines for a set
of four OpenAI models.

**P1 extras.** The cost panel's axis title is two lines, *Candidate cost per suite run* / *(USD, N
questions)*, so the export no longer clips it; the Intelligence bars keep their 95 % whiskers.

### Report Packs, the Download Center and the Run Report Dialog (2026-09-28) — No Version Bump

*Documents about one model for readers outside the benchmark, written from computed figures, and one
place to download everything a run or a pack produced.* Nothing here grades anything: no grading prompt,
score, index or comparability key changes, `HarnessVersion` stays **41** and `ScoringMethodVersion`
stays **12**, and `CandidateSystemPromptSha256` and `ToolGuidesSha256` do not move. One EF Core migration,
`AddBenchmarkReportDocuments`, adds the `BenchmarkReportDocuments` and `BenchmarkReportDocumentRuns`
tables. The full description is [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md).

**Report Packs.** Model Comparison's **Reports** button opens a full-screen Report Pack dialog. For one
entry that is not Excluded (the *subject*), a separately chosen **report writer** writes up to three
documents in the context of the other entries, lettered A, B, C… in quality-rank order: an **Executive
Summary**, a **Technical Report** and an **Internal Improvement Brief** (Full disclosure only, internal).
*The Technical Report and the Internal Improvement Brief were retired on 2026-10-15, replaced by the
Root Cause Analysis; see `ai-benchmark-report-pack.md` § 17.* The writer references figures as `{{key}}` tokens into a computed fact sheet and never writes a digit
except in a question reference; a validator with eleven rules gives it one repair turn and drops what
still fails, storing the document as *CompletedWithWarnings*. The subject's own model is refused as
writer, a same-provider writer needs an acknowledgment, and the call is recorded under
`SystemAiUsageLog.RoleContext = 8`. The recommended writer is in § 3 *Choosing grader models and effort*.

**Deterministic rendering.** Each document is an immutable row holding the fact sheet, the verbatim
content taken from the subject's answer rows, and the validated writer output. Every download renders it
with a pure static renderer at the chosen disclosure (*Summary*, *Detailed*, *Full*) and peer naming
(*Named*, *Anonymized*), with no model call, no clock and invariant culture; golden files pin the output,
and any output change bumps `ReportFormatVersion` in the same commit. A per-run scoring fingerprint flags
a document whose run was re-scored or re-run afterwards.

**Download Center.** One dialog, reached from the run report and from the Report Pack dialog, with
*Internal*, *Provider* and *Custom* packages. Internal-only files carry an `_INTERNAL` suffix; several files
download as one ZIP with a `MANIFEST.md`; HTML is built client-side, self-contained and printable.

**The run report dialog** is full screen: a sticky header with Run #N, the status and a *Run actions*
group — **Downloads**, a **Re-run** popover (*Re-score run*, *Re-run final synthesis*, *Retry failed
assessments*, *Retry claim verification*, *Re-run failed questions*, each disabled one with its reason),
**View game snapshot**, **Copy diagnostics** and **Close** — then a key-figures strip and a body of two
columns from 60rem (findings and questions left; notices, run configuration, band agreement, tool usage
with the tool routing table, cost and assessor calibration right), one column below. There is no footer.
Escape and Close both close it, and closing stops detail polling. Question cards have button headers,
filter toggles (*Critical errors*, *Disputed*, *Members disagree*, *Below 70*, *Flagged*) and Expand all /
Collapse all. The Re-run popover is the first use of the global action popover (`.gh-action-popover`); the
`frontend_ui_controls` skill § 4f describes the pattern.

**The Markdown run report** gains an unnumbered `## At a Glance` section above `## 1. Run Manifest`. The
numbered sections keep their numbers.

### Key Figures, GnollBench Branding and PDF Downloads (2026-09-28) — No Version Bump

*The run report's key figures as shareable images, and every downloadable document as a typeset PDF.*
Nothing here grades anything: no grading prompt, score, index or comparability key changes;
`HarnessVersion`, `ScoringMethodVersion` and `ReportFormatVersion` do not move, and the Markdown every
existing download produces is byte-identical. No database change.

**Key figures.** The run report dialog's key-figures strip sits under a **Key figures** bar, a disclosure
button (`aria-expanded`, `aria-controls`) that collapses the strip to a one-line summary — *Intelligence
Index … · Median model time … · Estimated cost …* — and remembers the choice in
`localStorage['overseer.benchmark.runReport.figuresCollapsed']`. The bar's **Copy** and **Download** buttons
export the whole strip as a PNG, and every card carries its own pair, shown while the card is hovered or
holds focus. The images are read from the rendered cards, so they say what the dialog says, and carry the
GnollBench logo, the run, suite, model under test, assessors, prompt, start time and status, footnotes for
degraded figures and an export line. They are composed **square**, or landscape as near square as the
content allows, never portrait: the strip's column count and card width are chosen for the ratio nearest
1 : 1, and a single card widens from 640 × 640 up to 4 : 3 only for long notes.

**Download options (harness-49 round).** *Choose key figures* (see *Key Figures: Mean Time and the
Figure Chooser* below) has an *Image file* column beside *What to show*. **Image format**: PNG, or WebP
with a quality from the Model Comparison wizard's list (85 by default); **Copy** always places a PNG on
the clipboard, because browsers do not accept WebP there, and a browser that cannot write WebP saves a
PNG and says so. **Image size**: *Fit the figures*, the default, draws the layouts above at the chosen
pixel density — at 200 % exactly today's images — while a preset or a *Custom* width and height lays the
figures out for that aspect ratio, pads them to it and scales them to fill it, at the chosen density
(*Full HD — 1920 × 1080* at 200 % is a 3840 × 2160 image); there is no text-size control, and an
oversized bitmap is refused rather than cut. The footer says what Download writes (*Downloads a WebP,
3840 × 2160 px.*; *about* in fit mode, which is measured before drawing). The file extension follows the
encoded format, and the Download buttons' names and tooltips name it. The settings are stored **once for
both report dialogs** in `localStorage['overseer.benchmark.keyFigures.export']` (`{ "version": 1,
"format", "webpQuality", "size" }`) and the two sections' open states in
`localStorage['overseer.benchmark.keyFigures.exportSections']`; each dialog reads them on every open,
copy and download, so a change made in one applies in the other.

**GnollBench branding.** The GnollBench wordmark heads the AI Benchmark tab; the square emblem stands
before *Run #N* in the run report and before the Download Center's and Report Pack dialog's titles, and
both logos are in every PDF.

**PDF downloads.** Every document in the Download Center — the three pack documents, the run report, the
tool-call log and the run diagnostics — downloads as a PDF rendered server-side by a static QuestPDF and
Markdig renderer: PDF/UA-1 and PDF/A-3A, embedded Source Sans 3 and Source Code Pro fonts, a title block
with a classification banner, a running header, *Page X of Y*, bookmarks, a table of contents for the long
documents and an *INTERNAL* watermark on internal ones. The **Provider package** now defaults to PDF only
and the **Internal package** to PDF and Markdown (PDF and Text for the diagnostics); a paper-size choice,
A4 or US Letter, is remembered per browser. The Download Center's stored settings move to version 2, so
every admin meets the new defaults once. The dialog is wider and taller, and its explanations moved behind
click-mode info buttons. The layout, endpoints and limits are in
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 8–9.

**Word downloads.** Every document in the Download Center also downloads as **Word** (`.docx`), for
editing. A static Open XML SDK renderer beside the PDF renderer walks the same Markdig tree and writes a
document the way Word itself builds one: named built-in styles (*Title*, *Heading 1–6*, *Quote*, *List
Paragraph*) plus a few GnollBench ones (*Code Block*, *GnollBench Table*), real numbered and bulleted
lists, real tables with repeating header rows, a table of contents field, *Page X of Y* footer fields,
Word's own *INTERNAL* watermark on internal documents, and embedded Source Sans 3 and Source Code Pro
fonts. Its logos are PNG, because WebP pictures do not open in Word 2019, Word 2021 or LibreOffice. The
four endpoints are the PDF ones with `/docx` in place of `/pdf`. The **Internal package** now defaults to
PDF, Word and Markdown (PDF, Word and Text for the diagnostics); the Provider package stays PDF only. The
stored settings move to version 3, migrated from version 2 with only the Internal package's remembered
formats dropped. While a package is prepared, an overlay shows a spinner, the current step and a progress
bar. Details are in [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 8.

### Benchmark UI Polish and Better Badge Position (2026-09-28) — No Version Bump

*Layout and naming fixes in the AI Benchmark tab, and a placement option for the comparison figures'
Better badge.* Nothing here grades anything: no grading prompt, score, index or comparability key
changes; `HarnessVersion`, `ScoringMethodVersion` and `ReportFormatVersion` do not move. No database
change, and nothing a run records changes.

**The tab's top.** The AI Benchmark tab starts with its sub-tab row; there is no wordmark above it. The
square emblem before *Run #N* in the run report and before the Download Center's and Report Pack dialog's
titles, and both logos in every PDF and Word file, stay.

**Run History.** Run History is no longer a table. Since 2026-09-30 it is a card list, one full-width
card per run, with a search, **Sort by**, facets (the Suite facet replacing the server-side *Filter by
Suite* select), removable chips and **Load more** over the newest 200 runs; see *Run History Cards and a
Compact Run Report Header (2026-09-30)* below.

**Download Center.** The packages are **Internal**, **External** and **Custom**, each card with a one-line
tagline under its name. The summary line, the ZIP's `MANIFEST.md` and its file name say *Internal
package*, *External package* and *Custom*. The stored package id of External is still `provider`, so
remembered settings carry over. The sidebar is a panel whose *Package* and *Paper size* headings share the
Documents column's section-heading style, and A4 and US Letter are two option cards.

**Better badge position.** In the comparison figures the Better badge sits under the logo, right-aligned
with it. A new figure-style option, **Better badge position** in *Heading and badges* (bar and trade-off
charts, set separately), chooses between *Under the logo where it fits* (the default), which keeps the
heading's height and otherwise ends the badge row, and *Always under the logo*, which lets the heading grow
to make room. Without the logo, or with a logo narrower than the badge, it ends the badge row under either
option. The figure style stays `version: 1`, and a style stored before the option existed reads the
default.

### Run Report Tabs and AI-Written Reports (2026-09-28) — No Version Bump

*The run report dialog as one tab row and one panel, and a simpler AI-written reports section.* Nothing
here grades anything: no grading prompt, score, index or comparability key changes; `HarnessVersion`,
`ScoringMethodVersion` and `ReportFormatVersion` do not move. No database change, no server change.

**Tabs.** Under the header sits one `.gh-tabs-secondary` row, *Run report sections*, of ten tabs without
icons: **Summary** (the key figures, the *Run did not complete cleanly* alert with **Re-run Failed
Questions**, *Index Divergence* and the aborted-run notice), **Integrity** (the *Run Integrity Notice* and
*Instrument Measurements*), **Synthesis**, **Questions (N)**, **Difficulty** (*Band Agreement*), **Tools**
(*Tool Usage Profile* with *Tool Routing*), **Cost**, **Configuration**, **AI Reports** and
**Calibration**. The two columns, the collapsible cards and the key-figures bar are gone. While the
integrity notice has a clause, the Integrity tab carries a *Notice* tag, so a reader on another tab sees
there is something to read. Only the transient *Action Error* alert and the *Retry in progress* strip sit
above the panels, on every tab. Every panel is rendered and the unchosen ones are `hidden`, so the
key-figures images, which are read from the Summary panel's cards, export from any tab. Arrow keys, Home
and End move between tabs; the chosen tab is remembered in `localStorage['overseer.benchmark.runReport.tab']`
and restored each time the dialog opens, while a re-score reload keeps the tab shown. Header and tab row
stay put and the panel scrolls. The key figures' **Copy** and **Download** sit beside the *Key figures*
heading; the old collapsed-state key `overseer.benchmark.runReport.figuresCollapsed` is no longer read.

**AI Reports.** The tab lists both run-completion documents, *Executive Summary* and *Report for AI
Researchers and Developers* (since 2026-10-15 the Executive Summary and the *Root Cause Analysis*),
whether written or not: a written one with *Written* or *Written with
warnings*, its writer and date, the *Run changed since this document was written* tag when flagged, and
**View**; a missing one with *Not written*. The status line above says only the job state (waiting,
writing, failed, skipped, or not written yet during a run). The section's own **Downloads** button is
gone; the header's **Downloads** is the one entry to the Download Center. While a document is missing, the
report writer picker and **Write Reports** follow the rows, and the picker starts on the run's own writer
if it still qualifies, else on the launcher's *Report Writer* if the server would accept it for this run's
candidate, else empty, with **Write Reports** disabled and no *Choose a report writer.* hint. *The tab was
rebuilt the next day, with document choice, a progress dialog, an in-app PDF viewer and Delete: see* AI
Reports Tab: Writing Progress, PDF Viewer and Rewrites (2026-09-29) *below.*

**Download Center.** Opening it focuses the *Downloads* title rather than the header's Close button, so
the *Close downloads* tooltip no longer opens by itself. Its GnollBench emblem is 64 px, 40 px under
600 px of viewport, as tall as the title and subtitle beside it and the size of the run report's; the
Report Pack dialog keeps the 28 px emblem beside its one-line title.

### AI Reports Tab: Writing Progress, PDF Viewer and Rewrites (2026-09-29) — No Version Bump

*A run's AI-written reports can be chosen, followed, canceled, viewed in the page, deleted and written
again, a writer from the model under test's provider is allowed after a warning, and the documents
themselves read better.* Nothing here grades anything: no grading prompt, score, index or comparability
key changes; `HarnessVersion` stays **42** and `ScoringMethodVersion` **12**. `ReportFormatVersion` moves
to **3** and the PDF layout to **2**; documents stored under format 2 keep rendering. No migration: the new
run status `BenchmarkRunReportDocumentsStatus.Canceled = 7` fits the existing `int` column. The full
description is [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 4, 7–9 and 11.

**The AI Reports tab** is its own component, `app-run-ai-reports`. Each written document has **View**, a
**Delete** icon button (with a confirmation; unavailable while a job is writing) and a meta line with its
writer, date, duration, cost and *same provider, acknowledged* where that applies. A *Downloads* notice
opens the Download Center on the run. While a document is missing, the write panel offers a checkbox per
missing document (**Write Report** or **Write Reports**), the report writer picker with an info tip of
per-document advice, and a live cost estimate from the new estimate endpoint, which makes no model call.
Refusals show in red; a same-provider writer shows an amber warning and asks for a *Same-Provider Report
Writer* confirmation (**Write Anyway**) on each write. Each document can have its own writer: two
documents with two writers are two rounds.

**Writing progress.** Writing opens a progress dialog, `app-run-report-writing-dialog`: the phase (queued,
with the jobs ahead and the job holding the slot; preparing; writing each document; finished), a stage
rail, the elapsed time on the server's clock, the writer, model calls, tokens and cost against the
estimate, a documents table with **View** once finished, and a *Diagnostics* disclosure to copy or
download. **Run in Background** keeps the job running; the tab offers **Show Progress** while the run's
documents are Pending or Writing, including an automatic job's. **Cancel Writing** works while the job is
queued (it leaves the queue) and while it writes (the documents already written are kept; tokens already
used are still charged), and the run's status becomes **Canceled**, never Failed. The server keeps each
run's job in memory and remembers a finished one for 6 hours; after a restart only the stored status and
documents remain. New endpoints under `runs/{runId}/report-documents`: `GET job`, `POST cancel`, `POST
estimate` and `DELETE {documentId}`; the write endpoint takes `audiences` and `acknowledgeSameProvider`
(§ 6).

**PDF viewer.** **View** no longer opens a `blob:` URL in a new tab (whose download was named by a GUID).
It opens `app-pdf-viewer-dialog`, a shared, full-screen in-app viewer built on pdf.js, with the document's
allowed disclosures as *Summary* / *Detailed* / *Full* tabs, page navigation, zoom, selectable text,
**Download PDF** under the server's file name, and **Open in new tab**, a same-origin URL with the render
endpoint's new `inline=true`. The pages are canvases and the worker is a same-origin file, so the CSP is
unchanged.

**Delete and rewrite.** Deleting a run's run-completion document, from the tab or through either delete
endpoint, returns the run's status to *NotRequested* when no job is in progress, so the tab offers **Write
Reports** again; the run keeps its report writer, and the tab clears the picker when it held the model that
wrote the deleted document. The documents of a single-run subject are named from the run first,
`run-<id>_…`, in PDF, Word and Download Center names alike.

**The report writer and the model under test's provider.** A run-completion writer from the candidate's
provider was refused; it is now **allowed after a warning and an explicit confirmation**, as the Report Pack
already allowed. The launcher's *Report Writer* field shows the model-under-test refusal in red and holds
Start back, and shows the same-provider case as an amber advisory that does not. On Start the server answers
409 with a warning of role `reportWriter`, after the assessor's own same-provider check, and the launcher's
same-provider dialog, now role-aware, reads *Same-Provider Report Writer* with the model under test, the
report writer and the provider family; **Acknowledge & Start Run** re-sends the start with
`acknowledgeSameProviderReportWriter`, keeping any assessor acknowledgment already given. Neither flag is
remembered. The acknowledgment is stored on each document as `SameProviderAcknowledged`.

**Report quality (format version 3).** A review of the two documents written for run 73 found the
evidence repeated under every item, raw fact keys printed as labels, the index given as *±* a half-width,
refuted grader statements read as errors of the answer, the rubric's source notes and cut-off answer
tables reaching the writer, and slots that restated their lists. Now: one compact evidence line per item in
the Report for AI Researchers and Developers (retired 2026-10-15) and none in the Executive Summary, which
prints plain support labels; a human label for every fact key; *Why it scored this way* and *What worked well* explain patterns
(at most 300 and 150 words) above their *Weaknesses* and *Strengths* lists; a *Speed and cost* table; the
index as *77 / 100 (interval 73–82)* under *How reliable this result is*; claim rulings that say what was
checked and who was right, and a *Refuted answer sentences* column that counts only the answer's own
sentences; audience-aware classification stamps; and PDF and Word covers that carry the front matter, with
table rows that never split across pages. The writer prompt uses one grader vocabulary, leaves out
Conflicting rows about different things, adds a same-provider caveat to the reliability slot and makes the
abstract name every refuted error. Two findings of the same review — a claim-verifier verdict that
contradicted its rationale on one question, and a synthesis that merged unrelated items into one
Conflicting row — are grading-side and left for a later benchmark round.

### AI-Written Report Documents: Provider Wording, Complete Answers and Native Framing (2026-09-29) — No Harness Version Bump

*The AI-written report documents describe a grader's or writer's relation to the model under test by
provider, print complete answers at Full, and no longer repeat their cover in PDF and Word.* Nothing here
grades anything: no grading prompt, score, index or comparability key changes; `HarnessVersion` and
`ScoringMethodVersion` do not move, and neither do the PDF and Word layout versions. `ReportFormatVersion`
moves from **4** to **5**. No migration: the new `answerText` is an optional property inside the
`ContentJson` `nvarchar(max)` column. Stored documents keep rendering; a re-rendered format 2–4 document
gains the provider wording and, where it applies, the writer-independence caveat. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 2, 3, 6, 7 and 8.

- **Provider, not family**, in the AI-written documents only: *One grader — different provider* and *One
  grader — same provider as the model*, and the grader lines and threats to validity. Stored labels of
  earlier formats are normalized when read. "Family" for a grader's provider stays in the run report, the
  run-detail grader list, the launcher, the grader guide and the writer warnings.
- **Writer independence**: a writer from the subject's provider gets a code-rendered caveat in the
  Executive Summary and the technical report (retired 2026-10-15).
- **Interval span**: the new fact `quality.intervalSpan`, a code-rendered span sentence in the Executive
  Summary, a confidence-slot instruction that names the interval and span tokens, and validator rule 13,
  which asks for a repair when the slot calls the interval narrow, wide, tight or broad, and keeps the
  text with a note if the repair does not fix it.
- **Disclosure**: the technical report's evidence lines at Detailed and Full only (the report was retired
  on 2026-10-15); complete answers at Full for every cut excerpt, with a note on older documents that kept
  only the excerpt.
- **Tool use**: a note at every level that a recorded success or failure describes execution only, and at
  Full a pointer to the runs' Tool-call logs when they recorded per-call rows.
- **Native framing**: PDF and Word leave out the Markdown footer; their cover prints *Generated format*,
  the writer with its provider and model id, and a *Provenance* row. The Markdown footer names both format
  versions when they differ and lists the automatic checks, which do not verify the prose's
  interpretations.

The Admin **API Keys** dialog's content (System Configs → **API Keys**) is centered in one column of at most 48rem.

### Report Packs: a Comparison's Own Documents, a Comparison Reports Library and Format 7 (2026-09-29) — No Harness Version Bump

*The Report Pack dialog lists the documents of the comparison that is open, reads them in the PDF viewer,
and the comparison documents say how the model compares with its peers.* Nothing here grades anything:
no grading prompt, score, index or comparability key changes, and `HarnessVersion` and
`ScoringMethodVersion` do not move. `ReportFormatVersion` moves from **6** to **7**. One EF Core migration,
`ReportDocumentComparisonKey`, adds `BenchmarkReportDocuments.ComparisonKey` (with an index on
`ComparisonKey, Origin, CreatedAtUtc`) and `BenchmarkReportDocumentRuns.IsPeer`; a startup backfill keys
the rows stored before it. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 1, 2, 3, 5, 7, 8, 9 and 12.

- **A comparison's identity**: a document belongs to a comparison when the comparison has the same set of
  runs and groups; the pricing basis is not part of it. The same key numbers the comparison (see
  *Numbered Comparisons, Comparison-Wide Documents and Document Charts in Points* below). The document list takes `comparison=<entry keys>`
  and `origin=`, and its `runId` filter matches the subject's runs only.
- **Peer fingerprints**: each peer run's scoring fingerprint is stored with the document, and a later
  re-score, re-run or deletion of a peer marks the document *Comparison changed*. Documents written before
  this change have none and are never so marked.
- **The Report Pack dialog**: the form sits in a resizable sidebar, and the main area lists this
  comparison's documents in a shared library — sort, filter, select, **View** in the PDF viewer with a
  *Peer names* row, **Download** through the Download Center, **Delete**. It gains the AI Reports tab's
  writer advice (with an Internal Brief entry, a Root Cause Analysis entry since 2026-10-15), *Estimated cost* panel, same-provider confirmation
  (**Write Anyway**, asked on every write, replacing the acknowledgment checkbox), job stage rail and
  *Downloads* notice. The Markdown preview is gone.
- **The Model Comparison launcher** leads with **Open Comparison Wizard**; *How the comparison works* is a
  disclosure; **Comparison reports** below lists every Report Pack document.
- **Format 7**: per-peer facts and a paired difference against each peer (a 95 % paired-bootstrap
  estimate, not adjusted for comparing several models and not a significance test); the Executive
  Summary's *Rank* line and *How it compares*; the researcher report's *Compared models*, *Paired
  difference* column and writer-authored *Limitations*; word caps for the Internal Brief; readability
  rules in every writer prompt; validator rules 15–17 (a note for every question needing one, overlap
  wording in comparative sentences, no hype words), all warnings. (The researcher report and the Internal
  Brief, and rule 15 with them, were retired on 2026-10-15.)

### Model Comparison: Four Steps, Charts in PDF and Word, and the Download Center Table (2026-09-30) — No Harness Version Bump

*The Report Pack dialog became two steps of the wizard, the comparison's charts go into the documents'
PDF and Word copies, and the Download Center gained a real documents table.* Nothing here grades
anything: no grading prompt, score, index or comparability key changes, and `HarnessVersion` and
`ScoringMethodVersion` do not move — the report writer is not part of the graded instrument, and no
comparability code reads its prompt hash or the format and layout versions. `ReportFormatVersion` moves
from **7** to **8**, the PDF layout from **2** to **3** and the Word layout from **1** to **2**. No
migration: chart images are files on disk, under the new setting
`Benchmark:ReportPack:ChartsDataLocation`. Stored documents re-render on their next download; the writer
prompt's changes reach only documents written from now on. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 1–3, 7–9, 12 and 13.

**The wizard's four steps.**

| Step | Title | Holds |
|------|-------|-------|
| 1 | Sources | The runs and analysis groups to compare |
| 2 | Charts & table | Every chart and the comparison table, with their settings and exports |
| 3 | Reports | *Write AI reports on one model of this comparison*: the former Report Pack dialog's form, estimate, same-provider confirmation, job progress and diagnostics |
| 4 | Documents | *View, chart, download and delete this comparison's documents*: the Download Center panel on this comparison's documents |

Steps 3 and 4 are reachable once a comparison exists; step 3 also needs an entry that is not Excluded,
and otherwise is `aria-disabled` with a visually hidden reason and skipped by **Next**. Next runs 2 → 3 →
4, and on step 4 it closes the wizard. Step 2's **Reports** button and the dialog it opened are gone;
**About** and **Recompute** stay on step 2. Steps 3 and 4 are created on their first visit and then
hidden rather than destroyed, so a running job, its polling, the form and the documents table's page,
filters and selection survive a trip back to step 2. The steps serve one loop: set the charts on step 2,
generate on step 3, view on step 4, go back to step 2 to change the charts, **Update charts…** on step
4, view again. While charts are being drawn and uploaded, the wizard's close controls are disabled and
Escape is refused, as during an export, even a repeated Escape, which the browser would otherwise let
through. The launcher's *How the comparison works* names the four steps.

**Step 3, Reports.** The form sits in the resizable sidebar as before, with a new fieldset, *Charts in
PDF and Word*, between *Documents* and *Report writer*. The main area follows the job: one row per
document with its status, a live duration on the server's clock, its model calls and its charts
(*Charts: attaching…*, *Charts: 3*, which counts figures, not the images drawn for them in both namings,
*Charts failed — retry*, *Charts: none*); the stat strip, which stays
with the cost and the estimate after the job finishes; a summary with **See the documents** (to step 4)
and **Dismiss**; and *Log and diagnostics*, with icon-only **Copy diagnostics** and **Download
diagnostics** (`report-pack_<subject>_diagnostics_<yyyyMMdd-HHmmss>.txt`).

**The chart picker and its defaults (D9).** A segmented tab row of the three document types, each
showing how many charts it carries, over the selected document's seven figures — Intelligence, Speed,
Cost, Model profiles, Intelligence against speed, Intelligence against cost, Speed against cost — one
checkbox each with the section the chart lands in, and **All** / **None**. A document type not being
written stays selectable but inert; a figure the comparison cannot draw is listed but unavailable, with
its reason. The defaults are Intelligence and Intelligence
against cost for the Executive Summary, all seven for the Report for AI Researchers and Developers, and
Intelligence, Speed and Cost for the Internal Improvement Brief; the last selection is remembered per
browser. (Since 2026-10-15 the picker offers the Executive Summary and the Root Cause Analysis; see
`ai-benchmark-report-pack.md` § 13.)

**Step 2's settings are used as is (D10).** A document chart is composed off-screen from step 2's active
settings — theme, background, font, weights, colors, border, logo, per-family styles, Show, Highlight,
order and measures — at a fixed print size (1800 px wide, text at 175 %, PNG). Documents are printed on
white paper, so when step 2 uses the dark theme, or a transparent background with light text, an
on-screen advisory beside the picker (and in the Update charts dialog) says the charts would print badly
and where to change it. Nothing is changed for the operator. Each document also gets an anonymized
variant of every figure, with the peers lettered as in that document.

**When charts are attached.** While the wizard is open, each document of a step-3 job is charted as soon
as it is written, with step 3's selection. A document written while the wizard was closed, or before
this change, shows *None* on step 4 until **Update charts…** adds its charts.

**Update charts.** On step 4, the Download Center shows a *Charts* column — *None*, *3 · current*, or
*3 · differs from step 2* when step 2's settings changed since the charts were drawn — a toolbar
**Update charts…** that opens a picker for the selected documents' types, prefilled from the charts they
already have, and a per-row **More actions** popover with *Update charts* and *Remove charts*. The charts
are redrawn in the browser from the comparison on screen, with no AI call. A document without peers,
written on another pricing basis or for another comparison is skipped with its reason; when chart storage
is not configured, a visible warning says so.

**The Download Center's documents table.** The Download Center's list of documents, in every place it
opens, is now the shared data table: columns *Include*, *Created*, *Subject*, *Document*, *Sharing*,
*Disclosure*, *Names*, *Formats*, *Charts* (in the wizard only) and *Actions*; sorting by *Created* and
*Document*; filters on *Subject*, *Document* and *Suite* with *Clear filters*; pagers above and below at
10 rows; a selection line with **Show selected only**, **Clear selection** and **Select the N shown**, and
no select-all in the header. Each row has icon-only **View** (the PDF viewer: a report document at its
highest allowed disclosure, with a *Peer names* row when it has peers, or the run report's PDF) and, for
a Report Pack document, **Delete** after a confirmation. Below 64rem of the panel's width the rows become
cards. The dialog is now a thin wrapper around the panel that step 4 places directly.

**Opening the Download Center (D5).** The Model Comparison launcher's *Comparison reports* is now a
summary line — how many documents, from how many comparisons, the latest, and how many changed since they
were written — and one **Open Download Center** button. Opened from there, the Download Center lists
every Report Pack document with **nothing preselected**, and offers no chart actions. Opened as the
wizard's step 4, it lists this comparison's documents with **all of them preselected**, so a download or
an **Update charts…** applies to the whole comparison at once. The run report's **Downloads** opens it on
the run, without chart actions, as before. Every place shows the charts a document already has.

**Charts in PDF and Word.** The renderer writes a figure marker at each chart's place, and the PDF and
Word renderers draw the chart there: a tagged figure with the chart's alternative text and a caption
*Figure N. Title — caption* in the PDF (PDF/UA), an inline picture with the same description and caption
in Word. The Markdown and HTML copies carry no chart. The source hash on the cover covers the drawn
charts too.

**Storage.** `Benchmark:ReportPack:ChartsDataLocation` (an absolute folder, `C:\hmp\overseer_data\charts`
in `Overseer/appsettings.json`) holds one folder per document: a manifest and the PNGs, replaced as a
whole set through a staging folder. Without the setting, uploads are refused, documents render without
charts and a configuration warning alert appears. **The folder is not in the database backup**: losing it
loses only images, and **Update charts…** redraws them with no AI call. The Admin Database tab shows the
folder as *Report Chart Files* and has a **Clear Report Chart Files** maintenance action
(`chat-data-retention.md`).

**Format 8.** The comparison documents read more exactly and less repetitively: the no-significance
statement is one sentence in the document's own words, printed once; Named copies name the peers in the
overlap figure and the judge-dependent pairs; every printed difference is the difference of the printed
whole numbers; evidence lines list at most six questions; the PDF and Word cover says how many models the
subject is compared with, under which prices, and file names gain `vs-<N>-models_`; the Internal
Improvement Brief's PDF and Word copies point to the Markdown copy for the fact sheet; the Executive
Summary's *How it compares* adds critical errors and a dimensions table and drops the separate *Rank*
line; and a peer whose paired interval excludes zero gets its own sentence. The writer learns each
question's peer spread and is told to separate the model's misses from misses every model shared,
to keep model-developer recommendations to the model (validator rule 18, a warning), to state a paired
result where one excludes zero, to mention unavailable figures only where leaving them out would mislead,
and to state a value shared by several peers once.

### Download Center: Document Cards, Filters and Sorting (2026-09-30) — No Harness Version Bump

The Download Center's documents table became a list of full-width document cards, in the Download Center
dialog and on the Model Comparison wizard's step 4 alike: each card shows its type, sharing and change
tags, title, date, subject, suite and writer, its View, Delete and More actions, and its download options
with visible labels. A filter bar adds a search, filters with live counts (*Document*, *Subject*,
*Suite*, *Written by*, *Changes*, *Charts* in the wizard, *Created*), removable chips and a remembered
**Sort by**, and the list shows 10 cards at a time with **Show N more** and **Show all** in place of
page numbers. No download, disclosure, naming, chart or grading behavior changed. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 8.

### Harness Version 29 Updates

Prompted by the analysis of runs 50 and 51, the first two runs of a game-snapshot suite, which showed that
`BenchmarkCandidatePromptOptions` had been recording the prompt the harness *built*, never the request
body a provider actually *sent* — so the defect below could hide behind a `HasGameSnapshot: true` line in
the report. `ScoringMethodVersion` stays **10**, `CandidateSystemPromptSha256` does not move, and
`ToolGuidesSha256` does not move either — no guide file and no prompt text changed; only what reached the
wire.

- **The board silently dropped out for two of three providers, and the system prompt for the third.**
  `BenchmarkService.BuildCandidateSeedHistory(run, systemPrompt, questionText)` now emits, in order, a
  `{role="system", content=systemPrompt}` message, then the board message
  (`ChatService.GameSnapshotPrefix + "\n" + board.SanitizedText`) when the suite carries one, then the
  user message. Before this round the board **was** the first system message — and the first system
  message is exactly what `GoogleProvider.OrderSystemParts` and `AnthropicProvider.BuildChatRequestBody`
  replace with the prompt's own segments, so a Google or Anthropic candidate on a snapshot suite received
  **no board at all**. `OpenAiResponsesProvider` builds `instructions` from the history's system messages
  and never from `SegmentedPrompt`, so it took that same first system message — the board — as its only
  system text, and an OpenAI candidate received **no system prompt at all**.

  | Provider | What actually reached the wire | What was silently missing |
  |---|---|---|
  | Google (`GoogleProvider.OrderSystemParts`) | The system prompt's own segments | The board |
  | Anthropic (`AnthropicProvider.BuildChatRequestBody`) | The system prompt's own segments | The board |
  | OpenAI (`OpenAiResponsesProvider`, builds `instructions`) | The board, as the entire system text | The system prompt |

  `OpenAiResponsesProvider.BuildChatRequestBody` now falls back to `segmentedPrompt.FullPrompt` for
  `instructions` when the history carries no system message; `ChatService` always supplies one on the live
  chat path, so that path is unaffected. **Affected runs: 36, 37, 38, 42, 46, 47, 51** — prompt-less on
  OpenAI since 2026-09-10. Runs **50 and 51** are the snapshot runs that exposed the defect; neither is
  usable for model selection.

- **The wire check.** New `Overseer/Services/Benchmarking/BenchmarkCandidateRequestProbe.cs`:
  `Verify(IAiProvider provider, List<object> seedHistory, SegmentedPrompt? segmentedPrompt, string
  systemPrompt, string? boardText, int? questionNumber = null)` runs the same `provider.PrepareMessageHistory`
  → `BuildChatRequestBody(modelId: "probe", …)` → `JsonSerializer.Serialize` pipeline a real candidate call
  would use, and requires the serialised body to contain the first 120 characters of each thing that must
  be there, escaped through the same serializer. With a segmented prompt it checks each non-empty segment
  separately, because the providers emit the segments as separate JSON strings — separate Gemini parts,
  separate Anthropic system blocks — and a needle spanning a segment boundary would be found nowhere
  although every character of the prompt is present; it falls back to the flat prompt when the segments do
  not concatenate to it. No network call, no tokens spent. It runs at two levels:
  - **Per run, fail closed** — once, immediately after the instrument fingerprint is populated, on all
    three candidate entry points (`RunAsync`, `RunFailedQuestionsAsync`, the single-answer re-run), seeded
    from the run's first question. A throw reaches the existing terminal handler: the run row is marked
    `Failed` with the message, no answers are created and nothing is spent.
  - **Per question, fail the answer** — the first statement inside the `try` that wraps
    `_agentLoopRunner.RunAsync`, in both `ExecuteSingleQuestionAsync` and `ReExecuteSingleAnswerAsync`. The
    message reads *"Harness delivery check failed: the {provider} request for question {n} did not contain
    the {board | system prompt}."* (both parts missing reads "the system prompt and the board"). It lands
    in the existing `catch (Exception ex)`, becomes `terminalError`, and since
    `BenchmarkProviderErrorClassifier` does not classify an `InvalidOperationException` with that text as a
    provider error, the answer is stored `BenchmarkAnswerStatus.Failed`: cleared text, that error message,
    no assessor call, counted under Transport Defects, out of the Intelligence Index, and repeatable with
    re-run failed questions. A test pins the message to `Failed` rather than `ProviderError`. No new flag,
    status or column.

- **The claim verifier now sees the board too.** `BenchmarkClaimVerificationPrompt.BuildPrompt` takes
  `boardName` / `boardText`. When there is a board it emits, after the rubric block, a
  `--- GAME BOARD (the snapshot the question is about; authoritative for the hero's current state) ---` …
  `--- END GAME BOARD ---` block, adds instruction **3c** — a claim about the hero's current state is
  checked against the GAME BOARD, not against the rubric's BOARD FACTS, which quote only part of it, cited
  as `board: "<the quoted line>"`, with absence from the rubric not meaning absence from the board — and
  extends instruction 5's citation examples with the `board:` form. `BenchmarkService` passes
  `run.BenchmarkSuite?.GameSnapshot?.Name` / `?.SanitizedText`, and `RetryFailedClaimVerificationAsync`
  gained the `Include(r => r.BenchmarkSuite).ThenInclude(s => s!.GameSnapshot)` it was missing.
  `BenchmarkClaimVerificationParser` needed no change: it validates only that a citation is non-blank,
  never its shape. Cost: roughly 3,000 input tokens per verification conversation on a snapshot suite,
  cached within it.

- **The report says what was sent, not just what was built.** *Chat Prompt Under Test* gains
  `· **Game snapshot:** yes|no` from `promptOpts.HasGameSnapshot`, and a `- **Delivery:**` line: for
  `HarnessVersion` ≥ 29, *"prompt and board delivery verified against the provider request body before the
  first question."*; for an older run with a snapshot, *"not verified — before harness 29 a Google or
  Anthropic candidate did not receive the board and an OpenAI candidate did not receive this prompt."*; for
  an older OpenAI run with no snapshot, *"not verified — before harness 29 an OpenAI candidate did not
  receive this prompt."*; and no line at all for a pre-29 run on another provider with no board, where
  nothing was wrong. The Angular diagnostics `options:` line gained `snapshot=<bool>` and the run-detail
  prompt summary gained `· snapshot`.

- **T1–T3, the tool contracts.** `MarkdownSectionExtractor.Extract`: a `section` containing `›` is tried on
  the full string first (unchanged), then on the trimmed text after the **last** `›`, through the same
  three-pass helper, so the ambiguity refusal still holds. `NetHackWikiViewTool`: an article miss now
  returns a payload opening `No NetHack wiki article matched '` that lists up to four candidate titles (the
  resolver's own, else the top titles of one wiki-search-style query, exceptions swallowed) and ends with
  `Try nethack_wiki_search.`, capped at 600 characters, `Success = true`, with a `catch` that returns the
  old bare sentence. `SourceCodeService.GetItemStats`: a miss lists up to five distinct near names from
  `_itemResolver.FindItemNames` — called with the whole name and then with each word of ≥ 4 characters — as
  *"Did you mean: …"*, keeps the existing `item_lookup` / `wiki_search` pointer, and always appends *"A
  name that is an unidentified appearance — 'hooded cloak', 'orange potion', 'red mushroom' — has no entry:
  appearances are randomized per game; see the snapshot's Discoveries section."*, capped at 600 characters.

`BenchmarkAssessmentPrompt.HarnessVersion` is now **"29"**, with a v29 paragraph in its version history. A
run stamped 29 differs from one stamped 28 on `HarnessVersion` alone, but the candidate receives materially
different input on a snapshot suite or on OpenAI, so it is a **Fundamental** comparability break against
every earlier run of either kind, not Tier C.

### Harness Version 30 Updates

Prompted by the analysis of run 52, the first harness-29 run of a snapshot suite. It confirmed that the
candidate, the primary assessor, the second reader and the claim verifier all receive the board, and found
three secondary grading paths that still graded a snapshot suite without it. It also found a report line
asserting a verification nothing recorded, a grader calling tool-grounded facts "fabricated", and a
`wiki_search` snippet rule that hid an article's stat block. `ScoringMethodVersion` stays **10** and
`CandidateSystemPromptSha256` does not move; `ToolGuidesSha256` **moves**, because `wiki_search.md` gained
one sentence.

- **Every grading path loads the board, and none grades without it (H1).** `ReassessSingleQuestionAsync`,
  `RetryFailedAssessmentsAsync` and `RunAssessorCalibrationAsync` loaded the suite's questions but not its
  `GameSnapshot`; lazy loading is off, so `run.BenchmarkSuite?.GameSnapshot?.SanitizedText` was `null` and
  the assessor prompt was built rubric-only, silently. Their loads are now the internal query builders
  `BenchmarkService.ReassessmentAnswerQuery`, `RetryAssessmentsRunQuery` and `CalibrationRunQuery`, each
  including the board. New `BenchmarkBoardGuard.RequireBoardLoaded(run)` throws when the suite references
  a snapshot that was not loaded, and runs before every board read. What a refusal does depends on the
  path. On the primary assessment the answer is stored `AssessmentStatus = Failed` with the message, and
  can be re-run. On the second opinion it becomes `SecondOpinionError`. On the claim verifier it becomes
  `ClaimVerificationError`, which *retry failed claim verification* picks up. Calibration skips the answer,
  and a trial re-assessment fails the trial.

- **Delivery is recorded, per role (H2).** `BenchmarkRun.CandidateDeliveryVerifiedAtUtc` is stamped when
  the pre-run probe (`VerifyCandidateDeliveryBeforeRun`) passes. `BenchmarkRunAnswer.AssessorBoardChars`,
  `SecondOpinionBoardChars` and `VerifierBoardChars` record the board characters each role's prompt
  carried: the length of `SanitizedText`, or `0` when the suite has a board that did not reach the
  prompt, or `null` when the suite has no board. A trial re-assessment writes `SecondOpinionBoardChars`,
  because its verdict is stored in the second-opinion columns. From harness 30 the report's
  `- **Delivery:**` sentence reads *"verified … before the first question (<time> UTC)"* only when the
  stamp exists; otherwise it reads *"not recorded"*. A run stamped 29 keeps the sentence it always had.
  On a board suite the Delivery line is followed by
  `Board delivered — assessor N of M graded, second opinion N of M, claim verifier N of M; synthesis: yes; difficulty assessment: digest (no map).`
  A role with any answer at `0` gets a `- **Board Not Delivered (<role>):**` line under Run Integrity.
  The run-detail DTO carries `CandidateDeliveryVerifiedAtUtc` and `BoardDelivery`, and the Angular run
  detail and diagnostics text print the same figures.

- **Evidence-informed re-grade (H3), advisory.** The assessor never sees tool results, and on run 52 it
  called several tool-grounded facts invented. After an answer's claim verification is persisted, the
  answer qualifies for a re-grade when it carries `ContestedAccuracyDeduction` or
  `ContestedCriticalError`, or is a verification-cleared Accuracy deduction
  (`BenchmarkService.IsVerificationClearedAccuracyDeduction`, the predicate the report's figure of that
  name also uses). A qualifying answer is re-graded once by the run's **primary** assessor, whose prompt
  is `BenchmarkAssessmentPrompt.BuildEvidenceInformedBody`. That prompt is the unchanged per-question
  body, then a `--- VERIFIER FINDINGS ---` block (claim, verdict, citation and basis, with the
  critical-error quote and the out-of-rubric basis labelled as the assessor's own statements), then
  `EvidenceInformedInstruction` and a `withdrawn` list in the schema. The first verdict's levels, score
  and comment are withheld, as they are from the blind second opinion. The result is stored in
  `EvidenceInformedQualityScore`, `EvidenceInformedCriticalError` and `EvidenceInformedJson` (the
  `SecondOpinionJson` shape plus `withdrawn`). **No stored level, score, cap, flag or index changes, and
  the second-opinion columns are untouched.** A new primary verdict clears the three columns. Cost is
  pooled into the answer's `Assessment*` fields and recorded under role context 4. The call is bounded by
  `Benchmark:SecondOpinion:TimeoutSeconds`, the only grading-call timeout the harness has. A failure is
  logged and leaves the columns null. `Benchmark:EvidenceInformedRegrade:Enabled` (default `true`, also
  written into `appsettings.json`) switches the stage off. The report prints
  `- **Evidence-informed Sensitivity:** N / 100` beside the other sensitivity figures and in § 7,
  computed the way *Contested-Verdict Sensitivity* is. It prints a per-question
  `Evidence-informed re-grade (<assessor>): S / 100, critical error yes|no — withdrew: …` line, and the
  synthesis prompt gets one line per re-graded answer.

- **The synthesis and the rubric gap author see the board (H4).** `BuildFinalSynthesisPrompt` takes
  `boardName` / `boardDigest` and prints the digest (≤ 6,000 characters, no map) under a
  `GAME CONTEXT BOARD (DIGEST …)` block. `ExecuteFinalSynthesisAsync` queries it directly, because
  `RerunFinalSynthesisAsync` loads no suite. `BenchmarkRubricGapAuthorPrompt.BuildPrompt` takes the
  suite's `BenchmarkGameSnapshot` and prints `SanitizedText` whole, in the untrusted-data delimiter form
  the Suite Wizard uses, with rule 8: a point about the hero's situation must be quotable from the board.

- **A critical-error quote is verified in its context (H6).**
  `BenchmarkClaimVerificationPrompt.CriticalErrorQuoteContext(answerText, quote)` returns the nearest
  preceding heading or non-list line, stripped of heading and bold markup, when the quote is a list item
  or a fragment (no sentence-ending punctuation, under 80 characters). The prompt shows it as a
  `Context (not part of the claim): Under "<line>":` line inside claim 0's block, and adds the
  instruction to judge the text as placed under that heading. The claim text itself stays the verbatim
  quote. `BenchmarkClaimVerificationParser` stores the submitted text and every reader matches the
  critical-error quote against it verbatim, so folding the context into the claim would break that
  matching. Run 52's Q5 (`Safe to Eat (Vegan)` over a mushroom line) is the case this fixes.

- **H7, H8.** On a board suite the Grounding note reads *"answered from the board with one tool call or
  fewer — … Expected on a snapshot suite when the board settles the question."* and no longer says the
  items may not test source retrieval. A failed-question re-run or a single-answer re-run of a run whose
  `CandidatePromptOptionsJson` is blank is now refused with a message naming the missing record. It used
  to build default options, silently resetting `VerboseMode`. The refusal comes before any status flip
  or verdict clearing.

- **`wiki_search` lead block (T1, tool layer).** `WikiSnippetExtractor.BuildSnippet`, when some section
  scores above zero, returns the whole article (footer `— complete`) if it formats to
  ≤ `perResultChars / 2`. Otherwise it always keeps the article's first section with a body when that
  section formats to ≤ `LeadBlockMaxChars` (600), ahead of the ranked sections. The first ranked section
  is still always kept. On run 52, `Spells/Cure petrification.md` came back as its one-line *Description*
  because the level / mana / components block scored 0.

`BenchmarkAssessmentPrompt.HarnessVersion` moved to **"30"**, with a v30 paragraph in its version history.
A run stamped 30 differs from one stamped 29 on `HarnessVersion` and `ToolGuidesSha256`, which is below
Tier B. Migration: `AddBoardDeliveryAndEvidenceInformedVerdict` (seven nullable columns, none backfilled;
null means not recorded).

### Harness Version 31 & Scoring Method Version 11 Updates

Prompted by the analysis of run 53 (Gemini 3.7 Flash @ `medium`, snapshot suite 8, harness 30, method
10). No grader sees what the candidate's tools returned, so the assessor called true, tool-grounded facts
"fabricated" on seven of 18 answers and the harness caught four. The harness-30 re-grade withdrew
deductions that no verifier finding bore on, on two answers. And the Accuracy anchors for levels 4–6
rewarded source-level depth that the production concise prompt tells the candidate not to produce.
`HarnessVersion` moves to **"31"** and `ScoringMethodVersion` to **11**, together. `ToolGuidesSha256`
**moves** (`wiki_search.md`, `get_artifact_stats.md`). `CandidateSystemPromptSha256` does not move
because of this round: per-tool guides are not inlined into the candidate prompt. No EF Core migration:
everything new is stored inside existing JSON columns.

- **Grading operations are refused on a run graded under another scoring method (H0).**
  `BenchmarkService.IsCurrentScoringMethod(run)` is true only when the run's stored
  `ScoringMethodVersion` equals the constant. When it is not, these are refused with
  `ScoringMethodRefusal(run)` — *"Refused: run N was graded under scoring method S, and this build grades
  under C. … Start a new run instead."*:
  - re-assess, including a trial;
  - calibrate, which also gains the aborted-run check it lacked;
  - re-run one answer;
  - re-run failed questions;
  - retry failed assessments;
  - retry claim verification.

  The controller refuses synchronously, right after the aborted-run check. That comes before the row is
  set to `Running`, before any timestamp, run-manager registration, background scheduling or billing.
  The service repeats the test at the top of each operation, for a direct or background entry. It
  restores the terminal status and records the refusal in `ErrorMessage`; a trial restores the captured
  status instead. The harness version is deliberately not part of the test, because a re-run under a
  newer harness is a recorded case (`RerunHarnessVersion`).

  **Series resume** is refused, with outcome `Invalid`, when any member run of the series carries
  another scoring method. Unlike a moved instrument hash this cannot be overridden: a member launched
  now would be graded under this build's method. **Still available on every historical run:** reports,
  exports, the tool-call log, diagnostics, comparisons, group analysis, cancel, Rescore and re-running
  the final synthesis. The synthesis grades nothing: `BuildFinalSynthesisPrompt` does not build on
  `BuildPerQuestionPreamble` and carries no anchor text. The accepted cost is that a historical run
  with a failed assessment can no longer be repaired in place; start a new run.

- **Rescore never stamps a method onto levels it did not grade.** `RescoreRunAsync` remaps stored
  levels to points and recomputes the indices; it cannot apply new anchors, because it grades nothing.
  It stamps `LastMethodRescoreCanApply` (**10**) when the stored value is 10 or lower, and leaves 11 or
  higher untouched. Methods up to 10 changed how stored levels become scores, which a rescore applies.
  Method 11 changed only the anchors, which it cannot apply. The documented use — moving a
  pre-recalibration run onto the current Speed Index scale — keeps working for runs 11–53.

- **The sentences the assessor charged as false are checked (H1).**
  `BenchmarkService.ExtractAccusedQuotes(answerText, accuracyEvidence)` takes each span between paired
  double quotes, straight or typographic, in the stored accuracy evidence. A span must be 15–400
  characters and occur in the answer once Markdown emphasis markers and whitespace runs are ignored,
  the normalisation the parser applies to a critical-error quote. The **answer's** own span is kept,
  not the assessor's copy. A span that is not in the answer is a rubric or board quotation and is
  dropped. At most three are kept per answer, longest first, ties in evidence order.

  An answer is eligible at Accuracy ≤ 5 or when it carries `ContestedVerdict`, whatever its
  unverified-claim count. `Benchmark:ClaimVerification:AccusedQuotesEnabled` (default `true`) switches
  the feature off. Each accused sentence carries a context excerpt: its list heading when it is a list
  item or fragment, and the text immediately before it. A literally true fragment under a heading that
  makes it false advice is judged in that context. This is a bounded heuristic: it finds only the
  accusations the assessor quoted.

  From harness 46 the extractor also recognizes backtick quotes, treats every clause of an evidence
  sentence that names the *rubric* or what is *required* as **rubric-charged** (a short span of 4–14
  characters, or a table row the clause names by its first-cell label, then counts as an accusation),
  keeps up to five items, rubric-charged first, and records the rubric text the assessor relied on. A span
  that occurs on more than one line of the answer is placed by the charge's own words or dropped, never put
  at its first occurrence. A rubric-charged item the verifier supports with a citation raises the advisory
  `RubricContradictedBySource`. The rules are in *Harness Version 46 Updates*. From harness 47 an
  occurrence on a Markdown table header row never anchors a span, and the flag is displayed as
  *Rubric-charged deduction contradicted by source* (*Harness Version 47 Updates*).

- **Roles are server-owned (H1).** Every item submitted to the verifier comes from one ordered
  manifest (`BuildClaimManifest`), and each item has a set of roles: `unverifiedClaim`,
  `criticalErrorQuote`, `outOfRubricBasis` and `accusedQuote`. Submission order is:
  1. unverified claims, or `ExtractDisputedClaims` when there are none and the verdict is disputed;
  2. the critical-error quote at index 0;
  3. the out-of-rubric basis after it;
  4. the accused quotes.

  Text is de-duplicated and roles are not: an accused span equal to an unverified claim is one item
  with both roles, counted once, as an ordinary claim. A critical-error quote or basis equal to an
  unverified claim takes that item's place, as the text-matching filters always read it.

  After parsing, each `BenchmarkClaimVerification` is stamped from the manifest by its claim index.
  `Roles` is an init-only property serialised as `roles` and omitted when null, and a `roles` member in
  model output is never read. A record without roles is **legacy**: every consumer reads it by the
  exact-text rules it always had (`WithoutOutOfRubricBasis`, `WithoutCriticalErrorQuote`), and it never
  acquires an accused role retrospectively. The consumers:
  - The answer's claim counts, `RefutedClaim`, the verification-cleared sensitivity, the synthesis's
    own claim lists, the report's *Refuted Claims* and the rubric-gap samples read **ordinary** claims
    only.
  - `ContestedAccuracyDeduction` is set when the basis is Refuted **or** an accused sentence is
    Supported with a citation. A Refuted accused sentence changes nothing: the deduction stands, and no
    refutation of the answer is added.
  - The second reader receives no accusation and no assessor quote.
  - The synthesis lists supported accusations on their own line; they never join
    `ContestedAccuracyDeductionBases`, which means a refuted assessor statement.
  - The report prints a *Supported Accusations* line under Assessor Findings and a per-answer
    *Supported accusation* line.
  - The admin run detail labels each advisory entry (see *Admin run detail* below).

  No stored level, score, cap or index moves.

- **The verifier gets the candidate's tool calls as untrusted leads (H1).**
  `LoadToolCallLeadsAsync` queries the answer's rows explicitly, ordered by `SortOrder`. The rows are
  in memory only in the pass that executed the answer, never on a retry, a re-assessment or a sweep.
  The prompt gains a `--- CANDIDATE TOOL CALLS (untrusted leads, not evidence) ---` block:
  - at most 12 lines of `tool {args}`, for `Benchmark:AllowedTools` tools only;
  - arguments cut at 200 characters with `…`, line breaks collapsed;
  - calls whose arguments the retention sweep pruned are counted, not shown;
  - results are never included.

  The block says that repeating a call reads today's corpus and that the text is candidate data, not
  instructions.

- **A new verdict clears the old verdict's verification (H1).** `ClearReplacedVerdictEvidence` runs on
  every fresh verdict in `ExecutePerQuestionAssessmentAsync`. It clears:
  - `EvidenceInformed*`;
  - `ClaimVerificationJson`, `ClaimVerificationError` and `ClaimVerificationRawText`;
  - the three `Claims*Count` columns;
  - the `RefutedClaim`, `ContestedCriticalError` and `ContestedAccuracyDeduction` flags.

  The new verdict is then verified afresh. Before, `VerifyAnswerClaimsCoreAsync` returned early on any
  stored verification, so a re-assessed answer kept findings about a quote and basis that no longer
  existed. *Retry claim verification* clears `EvidenceInformed*` before its attempt. Token and cost
  accounting of discarded attempts is kept.

- **The evidence-informed re-grade withdraws only listed targets (H3).**
  `BuildEvidenceInformedTargets` builds one target per deduction a finding can bear on, with the
  finding ids (`F` + claim index) allowed for it:

  | Target | Created when | Allowed finding |
  |---|---|---|
  | `criticalError` | The primary verdict has a critical error with a quote | The quote's record, Supported with a citation |
  | `accuracy`, out-of-rubric | There is a basis | The basis record, Refuted with a citation |
  | `accuracy`, accused | Once per accused sentence | That sentence's record, Supported with a citation |

  An ordinary Supported claim creates no target, and with no target the re-grade is not run.

  The prompt lists the findings with their ids, the first verdict's four levels and critical-error
  state, and the targets. It asks for
  `"withdrawn": [ { "targetId": "T1", "findingIds": ["F2"], "reason": "…" } ]`, and the instruction adds:
  *"Withdraw only a listed target, and only on the strength of the findings listed for it … a true
  sentence beside bad advice does not clear it."*

  `ValidateEvidenceInformed` is separate from `ReadWithdrawn`, which still reads historical string
  arrays. It rejects:
  - a missing or non-array list, or a bare-string element;
  - an unknown or duplicate `targetId`, an empty `reason`, or no `findingIds`;
  - a finding outside the target's allow-list;
  - a lower Accuracy than the primary's, or an added critical error;
  - a critical error removed, or Accuracy raised, without a valid withdrawal of that kind.

  `[]` is valid only when Accuracy and the critical-error state equal the primary's.

  The advisory quality score takes the re-grade's Accuracy and critical-error state with the primary's
  other three levels, under constants from the run's `ScoringProfileSnapshotJson`, not the live
  profile. `EvidenceInformedJson` keeps its fields and gains `validationVersion: 1`, `targets`,
  `accepted`, `withdrawnDropped`, `validationErrors` and `eligibleForSensitivity`; `withdrawn` holds
  the accepted items.

- **One eligibility predicate (H3).** `IsEligibleEvidenceInformedRegrade(run, answer)` decides the
  eligible count, the substitution in both printed sensitivity figures, and the synthesis input:
  - A validated record counts when it passed.
  - A record with no validation provenance on a run stamped 31 or later is ineligible, even if its
    JSON parses.
  - On an earlier run the existing calculation is kept exactly, over the graded answers, labelled
    *legacy, unvalidated*. No old record is restamped.

  From harness 31 the figure (*Evidence-informed Sensitivity (validated re-grades only)*) is taken over
  the Intelligence Index's own item set. An excluded answer keeps its primary score in the figure, and
  the excluded count is printed even when every re-grade is excluded. The per-answer re-grade line
  prints the four stored levels, the accepted withdrawals, the dropped ones with reasons, and its
  status: validated, rejected, legacy, or no provenance. A person reads every accepted critical-error
  withdrawal against the rubric clause before the advisory figure is used; the scored critical error
  never moves.

- **Detectors (H2, H4), advisory.** `BenchmarkVerdictConsistency.IsPrecisionGroundedAccuracyDeduction`
  sets `UnevidencedDeduction`, at any unverified-claim count, when Accuracy is below 6 and the
  evidence withholds the level for missing precision, nuance or depth with no undenied falsehood.
  Examples: *held at 4 rather than*, *lacks the source-level precision*, *does not reach source-level
  precision*. That was run 53's Q9 and Q14 shape. The report prints an *Accuracy Withheld for
  Precision* count on its own.

  `FactualErrorsAdmittedRegex` accepts *not factually clean*, *cannot be characterised / described as
  factually clean*, and *not confined to omissions*, which must have omissions as its object.
  `DefectDenialRegex` accepts *no false claims (identified / found)*. `NamesNoDefect` strips only the
  denial clause, sentence by sentence (`HasUndeniedFalsehood`), before testing for an affirmative
  falsehood. `DefectRegex` is unchanged. These are heuristics, not proof that a deduction is invalid.

- **Tool-result diagnostics (H6).** `BenchmarkToolResultClassifier.Classify(row)` returns independent
  facets: outcome, payload available or unavailable, not-found, model-visible cut, record cut, partial
  result, content error. A `null` `Result` beside a non-zero `ResultLengthChars` is the retention sweep:
  it is neither a hit nor a miss. Misses are matched at the start of the result against each tool's
  own openings. A `get_knowledge_article` miss is a failed call and is reported apart. Near-miss
  openings (`Several wiki articles are titled '`, `[No function|macro|struct named '`, `[Note: …`) are
  not misses.

  The Tool Usage Profile gains *Not-found results: N of K inspectable successful payloads (…); U
  payloads unavailable* and *Cut before the model saw it: N by the per-tool cap; batch budget and
  turn limit not recorded. Cut in the stored record only: M*. `AgentLoopRunner` stores a result
  before the batch budget and the turn limit apply, so those two cuts never reach a stored row, and
  the report says *not recorded* rather than print a zero. The report's per-question tool table and the
  tool-call log gain a `Note` column with a fixed vocabulary: `miss`, `cut`, `record cut`, `partial`,
  `content error`, `unavailable`. (Harness 41 adds `section miss`, for a `wiki_view` or
  `nethack_wiki_view` result that opens with the section-miss marker, and a *Section not found* line.)

- **Grading prompt (H3b, H5).** Beside the critical-error quote rule: *"Quote the sentence that commits
  the error the clause names. When the clause is about advice or an implication, quote the advice, not
  a true statement beside it."* After the Readability anchors: valid Markdown and LaTeX math
  (`$…$`, `$$…$$`, `\(…\)`, `\[…\]`) is judged as the player sees it typeset.

- **Admin run detail.** Each claim-verification entry carrying an advisory role shows a label:
  *critical-error quote*, *out-of-rubric basis*, or *sentence the assessor charged as false*. One note
  says these were sent to check the assessor and are not claims the answer was marked down for. A
  legacy record shows no label.

- **Tool layer (T1–T4).**
  - **`source_code_search`:** a filtered literal miss runs one bounded unfiltered probe of the whole
    query and says where it matches (*"(top 3 files shown)"* when three are named) or that it matches
    nowhere unfiltered. It never claims corpus-wide absence. The probe is skipped for `is_regex` and
    `whole_word`. The enriched miss is kept to 600 characters: the query echo is cut at 80 with `…`,
    and the near-neighbour hints come last, in whole sentences. An unfiltered miss is byte-identical
    to before.
  - **`wiki_search` ranking:** `WikiService.GetRelevantSnippets` ranks articles matching more of the
    query's distinct analyzed terms first, then by the original BM25 order. It falls back to the
    legacy order for under 2 or over 16 terms, or an uppercase `AND` / `OR` / `NOT`. `totalHits` — the
    `M` of `Showing N of M` — is unchanged. Three callers get the new order: `wiki_search`, its miss
    probe, and the `wiki_view` miss probe.
  - **Flag fields:** `SourceCodeService.ParseFlagField` unwraps a balanced outer parenthesis before
    splitting, so a flag union such as The Holy Grail's `aflags` no longer comes back as
    `["(AF_RESTR", "AF_NAME_KNOWN_WHEN_INVOKED)"]`. An expression that still contains a parenthesis is
    returned verbatim.
  - **`get_artifact_stats.md`:** the guide says where a base item's effect is found: `get_item_stats`
    under its exact name.

- **Rollback keys.** `Benchmark:ClaimVerification:AccusedQuotesEnabled` turns accused-sentence
  checking off. `Benchmark:EvidenceInformedRegrade:Enabled` turns the re-grade off. The anchors have no
  switch: a follow-up wording change is a **new** method version, never a silent edit of method 11.

#### Scoring Method 11: the Accuracy anchors

Levels 0–3, Completeness, Conciseness, Readability, the critical-error definition, the weights and the
level-to-points mapping are unchanged. Levels 4–6:

| Level | Method 10 | Method 11 |
|---|---|---|
| 4 | Fully accurate; all factual claims align with GnollHack mechanics with no meaningful errors. | Accurate in substance, with minor imprecisions that are not errors a player would act on: a loosely stated figure, an imprecise term, a rule stated without a condition that does not apply here. |
| 5 | Highly accurate and precise; demonstrates nuanced understanding of mechanics and interactions. | Accurate, with a single trivial imprecision and nothing a player could act on wrongly. |
| 6 | Flawless, authoritative precision matching C core source code implementation details exactly. | No false or imprecise statement: every claim the answer makes that you can adjudicate is correct as stated. |

Scoring method 14 (harness 49) rewrites levels 4 and 5 again and adds the rule that a true statement is
never an imprecision; the current text is in *Harness Version 49 & Scoring Method Version 14 Updates*.

Directly beneath them, a scope rule: *"ACCURACY grades only what the answer states. Depth, length,
source-level detail and how many mechanics are covered are not ACCURACY criteria. A two-sentence answer
in which you find no false or imprecise statement is level 6; what it leaves out is graded under
COMPLETENESS. … A claim you cannot adjudicate goes to `unverifiedClaims` (instruction 8): it does not
lower the level, and level 6 does not certify it. Every level below 6 must name a statement the answer
makes and say what is wrong or imprecise about it."*

Instruction 8's last sentence became *"Award an ACCURACY level below 6 only for a named statement in the
answer that is wrong or imprecise."* The evidence rule became *"An accuracy deduction must name
something the answer **states** that is wrong or imprecise."*

**Why.** The method-10 anchors for 5 and 6 rewarded source-level depth, and the production chat
prompt's concise mode tells the candidate not to produce it. On run 53, short answers containing no
false statement were held at 4 or 5 "rather than 6" for lacking source-level precision. Accuracy
measured compliance with the chat prompt instead of truthfulness. Completeness anchors 5 and 6 also
reward breadth that concise mode limits. That is a recorded product trade-off (run 12 tested and
refuted verbose mode) and is not changed. An empty, failed, cancelled or provider-error answer never
reaches the grader, so it cannot receive a vacuous level 6.

**Comparability.** Scores are not comparable with method 10 on Accuracy, and therefore on the quality
score and every index. The break is not confined to answers graded 4 or 5, because the index is a
weighted mean over all of them. On the default profile the largest single-answer lift, Accuracy 4 → 6,
is 28 points × 0.55 = 15.4 quality points before caps and rounding. Scores rise, and a rise across this
boundary is not evidence of anything. The comparison view refuses to rank a method-10 run against a
method-11 run because `HarnessVersion` and `ScoringMethodVersion` are both `Instrument` keys and both
move here: two differing instrument keys are `NotComparable`. A later round that bumped only one of
them would produce Tier C instead.

### Harness Version 32 Updates

Prompted by the analysis of run 54 (Gemini 3.7 Flash @ `medium`, snapshot suite 8, harness 31, method
11). The suite's board had been replaced with a newer export, and two rubrics still quoted lines the new
board no longer carried. The contested-deduction flag named only one of its two causes. The
accused-sentence extractor missed single-quoted sentences, took quotations the assessor approved of as
accusations, and printed no outcome for the sentences it did send. Half the evidence-informed
re-grades were rejected on form. The verifier cited unreachable code once and supported a false number
from a wiki page once. And every grading call paid full price for the board, because it sat after the
question. `HarnessVersion` moves to **"32"**; `ScoringMethodVersion` stays **11**, and
`FirstValidatedRegradeHarness` stays **31**. No tool guide moves, so `ToolGuidesSha256` and
`CandidateSystemPromptSha256` do not move because of this round. One EF Core migration
(`AddBenchmarkRunBoardFactsCheck`) adds the nullable `BenchmarkRuns.BoardFactsCheckJson`.

**A 31-stamped snapshot-suite run is not grade-comparable with a 32-stamped one.** The graders read the
same board text in a different place (A6), a different set of accused sentences reaches the verifier
(A3), and the verifier works under two more instructions (A5). `HarnessVersion` is an `Instrument` key,
so the comparison view already refuses to pool across the boundary.

- **Rubric board quotes are checked against the board (A1).** `BenchmarkBoardFactsChecker` reads every
  `**BOARD FACTS**` section of a suite's rubrics — from the line that is exactly that heading to the
  next line starting with `**` — and every bullet in it (a line starting `- `, with any following
  non-empty line that is neither a bullet nor a heading). Inside a bullet, straight double quotes pair
  sequentially (first with second, third with fourth; an unpaired last quote is ignored) and typographic
  `“…”` pairs are read the same way. Each non-empty span is looked up in the stored board
  (`BenchmarkGameSnapshot.SanitizedText`, the text every grader receives) ordinally, after converting
  CRLF and lone CR to LF, with no other normalisation: the authoring contract is verbatim. Sequential
  pairing is what makes a quoted board line containing quote characters safe, because the fragments on
  either side are each still substrings of the board.

  The result (`BoardFactsCheckDto`) counts bullets, checked literals and bullets with **no** quoted
  literal, and lists the **missing literals** — the only issues. A bullet with no quoted literal is a
  count, never a warning: an absence fact such as *"The status line shows no hunger state."* cannot be
  quoted, and the harness's own rubric generator writes unquoted prose. Reporting those as issues would
  warn on every write of every generated suite. The count is there so that "none missing" is not read
  as "every fact was checked".

  The check is shown after uploading or replacing a suite's board (`POST suites/{id}/snapshot`),
  after saving the board text in the snapshot viewer (`PUT snapshots/{id}/text`, which now returns
  `{ snapshot, boardFactsCheck }`; the check is null when no suite owns the snapshot), and after
  importing questions. The question import panel also calls the new
  `GET suites/{id}/board-facts-check` after a whole-suite import, because that is the path the offline
  authoring skill feeds. The upload dialog stays open when a literal is missing, so the list can be
  read before it closes. `CreateQuestion`, `UpdateQuestion`, `AcceptRubricAddition`, question
  generation, default-suite import and suite duplication are not instrumented; the on-demand endpoint
  and the launch-time stamp cover them. `RunAsync` stamps the check into
  `BenchmarkRun.BoardFactsCheckJson` beside the other board fields (null for a suite with no board), so
  a run records what applied when it started and is never recomputed against later edits. The report
  manifest prints, under *Game Snapshot*, *"Rubric board quotes: N checked, none missing."* or the
  missing count by question — *"these rubrics quote text this board does not contain; grades on them
  rest on stale facts"* — followed by the unquoted count when it is not zero. The run detail shows a
  notice only when something is missing. **Everything here is advisory**: no write, question or launch
  is ever refused.

- **The board is a Fundamental comparability key (A1).** `GameSnapshot`, valued from
  `GameSnapshotSha256Used`, joins the `Fundamental` keys: two runs of one snapshot suite on different
  boards sat different exams and are not pooled or ranked. Runs 53 and 54 read different boards, and no
  key recorded it. A suite with no board has no value for this key, and that is **not** an absent
  identity: `BenchmarkComparabilityKey.IsAbsentIdentity` exempts it, so two non-board runs still match on
  it and are not excluded from the comparison view. `ComputeKeyHash` hashes every `Name=Value`, so
  **every run's key hash changes**, and every stored `BenchmarkRunGroup.ComparabilityKeyHash` is stale.
  Nothing compares that column for equality; re-analyse a stored group analysis to refresh it, as
  already advised for the narrowed scoring-profile key. From comparability key definition version 2
  (2026-09-24) the version that produced a stored hash is recorded beside it
  (`BenchmarkRunGroup.ComparabilityKeyVersion`), and a hash of another version is flagged stale in the
  multi-run view; see **Model Configuration Snapshots**.

- **`ContestedAccuracyDeduction` names its cause (A2).** The flag is raised when the verifier refutes
  the own-knowledge basis of an out-of-rubric Accuracy deduction, **or** supports a sentence the
  assessor quoted as false. The report now splits the run-level list by cause, read from each answer's
  stored verification items by role — *"own-knowledge basis refuted: …; a sentence the assessor quoted
  as false was supported: …"* — and lists a legacy record without roles under *"cause not recorded"*.
  The per-answer line names its cause, and the run detail notice and tooltip describe both. The Advisory
  Flags parenthetical is unchanged.

- **Accused-sentence extraction reads single quotes and approval (A3).** `ExtractAccusedQuotes` also
  takes straight and typographic single-quoted spans. For those only, the opening quote must follow the
  start of the text, whitespace, `(` or an em dash, and the closing one must precede the end of the
  text, whitespace or punctuation; the existing guard that the span occurs in the answer is what keeps
  contractions from pairing. A span is then skipped when its clause approves of it and nothing in the
  clause charges it. The clause runs back to the previous `.`, `;` or `:` followed by a space and
  forward to the next. An enclosing parenthesis decides on its own only when it holds a marker of
  either kind. Otherwise the clause around it decides, which is what keeps *Correct on the core
  mechanic ("…")* approved. The approval and charge vocabularies are
  `BenchmarkVerdictConsistency.AccusationApprovalRegex` and `AccusationChargeRegex`; a charge wins
  when both occur. The report prints, per answer, *"Accused sentences checked: N — supported a, refuted
  b, indeterminate c"* with the refuted and indeterminate ones listed; at run level the same totals
  under Assessor Findings; and the Claim Verification Yield line states the two populations apart
  (*"X unverified claim(s) + Y accused sentence(s) checked"*). All of it is computed at render time from
  `ClaimVerificationJson` by role. The run-level `Claims*Count` columns keep counting ordinary claims
  only, and no column is added.

- **An evidence-informed re-grade gets one repair turn (A4).** The re-grade body's schema block now
  carries `withdrawn` itself, with *"`withdrawn` is required; use `[]` when you withdraw nothing."*;
  the trailing prose that mentioned it is gone. Each withdrawable target lists only the verifier
  findings that bear on it, and the rest are printed once as context that must never be cited. When the
  first reply parses but fails only because `withdrawn` is missing or not an array, the harness sends
  one repair turn, gated by `Benchmark:EvidenceInformedRegrade:ParseRetryEnabled` (default `true`). It
  reuses the same request and budget and appends the first reply and a repair message quoting the
  error. Tokens and duration are summed over both turns, and `EvidenceInformedJson` records
  `repairTurns` and the repair's outcome. Nothing else is retried — no provider error, timeout,
  unparseable reply, unknown id or dropped withdrawal — and the all-or-nothing eligibility guard is
  unchanged. Calibration and trial reassessment, which share the assessor call, are unaffected. The
  primary, second-opinion, calibration and trial bodies are byte-identical apart from A6's board line.

- **Verifier instructions 3d and 3e (A5).** 3d: before citing a function as the code that implements
  something, confirm it has a live call site — GnollHack keeps superseded NetHack code, and a function
  whose only callers are commented out decides nothing (run 54 Q12, `priest_talk`). 3e: a wiki page
  alone does not settle a claim about a number while the source is searchable; the code that applies
  it decides, and without it the verdict is Indeterminate (run 54 Q11). They follow 3a–3c, and 3c is
  still emitted only on a board suite.

- **The board sits ahead of the question for every grading role, and the wire is checked (A6).**
  `BuildGradingPrompt` returns a history of the grading system prompt, **a second system message with
  the delimited board** (same heading and delimiters as before), then the per-question user message.
  The per-question body prints *"The game snapshot for this suite is given above, before this
  question."* where the board used to be. A second system message is the one form all three providers
  carry: Anthropic emits it as the second cached system block, Google as the next `systemInstruction`
  part, and OpenAI joins every history system message into `instructions` (a session segment would not
  reach an OpenAI grader at all). This covers the primary assessment, second opinion, re-grade and its
  repair turn, calibration and trial. The final synthesis passes no board; it reads the digest. The
  verifier keeps its one-sentence system prompt and single user message, reordered to instructions,
  board, question, rubric, evidence, harness context, tool-call leads, claims. Instructions and board
  are therefore a byte-identical prefix across a run's verifier calls. The Anthropic assessor's cache
  should cover preamble plus board on repeated calls; read the real cache telemetry before claiming a
  saving.

  `BenchmarkGradingRequestProbe` runs before every grading call. It builds the body through the real
  provider's `PrepareMessageHistory` and `BuildChatRequestBody`, serialises it and makes no network
  call. It checks 120-character needles, JSON-encoded the way the body is, for the instructions, the
  head of the board block (required **exactly once**), the head of the board text, and the question
  marker. They must appear in that order, read the way the model reads the request: system text first,
  then conversation, since the OpenAI body serialises `input` before `instructions`. The board text
  itself is not required once, because BOARD FACTS quote board lines. A failure sends nothing. It
  fails a primary assessment, sets the second opinion's or verifier's error, and leaves a re-grade or
  calibration without a verdict. **`AssessorBoardChars`, `SecondOpinionBoardChars` and
  `VerifierBoardChars` are stamped only after that call's probe passed**: `BenchmarkBoardGuard.BoardCharsSent`
  reads the loaded entity, so without this the *Board delivered* line would stay green with no board
  on the wire, which is the harness-29 failure.

- **Report § 2 order (A7).** The Critical Errors line and the four sensitivity lines (Contested-Verdict,
  Evidence-informed, Verification-cleared Accuracy, FORM-cleared Readability) sit directly after the
  Intelligence Index block, before the Speed Index or Median Model Time heading, as § 7 already
  prints them. In § 2 the Verification-cleared line refers to *"answer(s) listed under Assessor
  Findings"*, which follow it; § 7 keeps *"answer(s) above"*, where they precede it.

- **Completion signals in a background tab (no version effect).** A run watched from another tab could
  chime only when the operator returned. The likely cause, not reproduced: the one `HTMLAudioElement`
  was created lazily on the first `play()`, at completion, in a hidden tab, and Chromium defers loading
  such an element until the tab is shown. The run diagnostics now record enough to confirm or refute
  this on the first real run.
  - **Arming on Start.** `BenchmarkCompletionSoundService.arm()` is called synchronously from the click
    handlers that start or resume watched work: Start (which also covers series launch), Resume series,
    both failed-question re-run entry points, *Test sound*, the series dialog's *Continue series*, and
    the battery progress dialog's and the Battery Run Report's *Continue* and *Re-run under current
    instrument* (through `BenchmarkActiveRunMonitor.armCompletionSignalsFromGesture()`).
    Before its first `await` it creates an `AudioContext`, calls `resume()` and starts a one-sample
    silent buffer, so the gesture's activation is not spent waiting on the network. It then creates and
    loads the fallback element, and fetches and decodes the Opus chime (the M4A on a failed fetch,
    non-OK response or failed decode). Concurrent calls share one attempt; a failed arm may retry.
  - **Playback.** The path order follows visibility. In a **visible** tab the element plays first, since
    it opens a fresh output stream on every play, and the buffer is the fallback when the element is
    blocked or unsupported. In a **hidden** tab, where an element's `play()` can be deferred, a decoded
    buffer plays first through the `AudioContext` at gain 0.6 and the element is the fallback. *Test
    sound* follows the same order. On the buffer path `resume()` is raced against 1,000 ms, and a
    timeout falls through to the element. After `start(0)` the context clock must advance within 250 ms;
    if it does not, the stalled source is stopped, the context is closed and rebuilt once with the same
    decoded buffer, and a second stall stops that source and falls through to the element. A stalled
    source is always stopped before another path plays, so one completion never chimes twice.
    `'played'` means the browser accepted the playback, not that anyone heard it. A new outcome, **`'deferred'`**,
    means the element's `play()` had not settled 2 seconds into a hidden tab. The status then reads
    *"The browser held the sound until this tab was shown."* A late fulfilment still marks the key
    played, so a retry cannot chime twice.
  - **A visible tab's element play is bounded too.** In a visible tab the element's `play()` is raced
    against `VISIBLE_PLAY_TIMEOUT_MS` (3,000 ms). One that has not settled by then is paused, so a late
    start cannot sound after the fallback, and the outcome is **`'timeout'`**: the armed buffer then
    plays, recorded as path `buffer`, and with no armed buffer the attempt is recorded as `timeout`.
    A late fulfilment after the timeout marks nothing and records nothing. Battery run 3 showed the
    unbounded wait: an element idle 26 minutes since arming never settled, no attempt was recorded,
    and no chime played although the armed `AudioContext` was `running`. A `play()` that rejects in
    `signalCompletion` records the outcome `error` (the diagnostics print *last outcome error*), and
    the desktop notification still fires.
  - **Desktop notification.** A second checkbox, *Show a desktop notification*, is independent of the
    sound: either, both or neither may be on. Permission is requested when the box is ticked, while
    the operator is at the screen. It is requested again under the Start gesture (and the other
    arming actions) only when the box is ticked and this browser has not decided yet — a setting
    restored in another browser or profile, or after site data was cleared — so the run does not end
    in a notification that silently never fires. It is never requested on page load, and never again
    once the browser has decided. A refused, dismissed or unsupported result unticks the box and says
    why in a status line under the two checkboxes; that line is always in the DOM for screen readers,
    and taken out of the layout while it is empty. A ticked box raises a notification whatever the
    focus — with the tab in front too — once per run or series, and clicking it focuses the tab.
    Whether it makes a sound is up to the browser and the operating system, so it is not a guaranteed
    audio fallback. A platform whose `Notification` constructor requires a service worker gets none;
    the application has no service worker and does not gain one for this.
  - **Hidden-tab polling** continues at the 15-second cadence when **either** signal is on; with both
    off a hidden tab pauses as before. The run and series pollers take their tick from a dedicated
    worker (`public/workers/benchmark-poll-ticker.js`, one worker per poller), whose timers are not
    subject to the main-thread throttling that slows a hidden, occluded or minimized window's
    `setInterval` to once a minute. Where a worker cannot be created — no `Worker`, a construction
    failure, an `onerror` — the poller falls back to `setInterval` and the signal can arrive up to a
    minute late. The worker is a same-origin file, which the CSP's `default-src 'self'` admits; a
    `blob:` worker would be refused.
  - **Poll errors.** A poller stops only after **5 consecutive** failed polls, and every successful poll
    resets the count: 10 seconds of outage at the visible cadence, over a minute at the hidden one, so a
    development server restart is survived and a dead server still stops the poller. The error text is
    shown from the first failure.
  - **Web Lock.** While a run or series poller is live the tab holds a Web Lock named
    `overseer-benchmark-live:run:<id>` or `…:series:<id>` (unique per operation, so two tabs on
    different runs never queue), acquired when polling starts and released when it stops — terminal
    status, poll error, cancellation, leaving the page — including a run already live when the page
    loads and a series resumed from the dialog. While a series is watched, the series owns the lock
    across all its members; the run poller that follows each member neither takes nor releases it. Chrome lists a held Web Lock among the conditions that
    exempt a tab from Energy Saver freezing, but Web Locks are a coordination API: this is **no
    guarantee** against throttling, suspension, discard or operating-system sleep, on any browser.
  - **A series resumed from the series dialog now chimes.** The dialog's *Continue series* arms the
    signals and emits `seriesResumed`, and the page restarts its series poll, which had stopped at
    *Stopped*.
  - **A cancelled run or series signals nothing.** An operator cancellation plays no chime, raises no
    notification and leaves the tab title alone: a series that ends `Cancelled`, a run that ends
    `Canceled`, a member of a cancelled series, and a run this page asked to cancel — even when the
    server returns a cancelled retry of a complete run to `Completed`. `Failed`, `Stopped` and every
    `Completed…` end still signal. Client-only; no harness bump.
  - Both choices are remembered in the run-settings blob, which is written whenever a launcher setting
    changes and again at Start; a declined notification permission is stored as off.
  - The run diagnostics' *Completion sound* line adds arming and armed state, the `AudioContext` state,
    the path taken and its outcome, visibility and focus at capture time, the milliseconds a deferred
    play took to settle, notification support, permission and outcome, and the lock state. Beneath it an
    `attempts:` list prints the last 10 play and test attempts, each with its time, key, visibility and
    focus **at the attempt**, path, context state before and after, whether the clock advanced, whether
    the context was rebuilt, and the outcome; a `context states:` line lists the context's recorded
    state changes. The *Completion notification* line names the last notification error, if any, and
    is followed by the last 10 notification attempts (time, key, visibility, focus, outcome: `shown`,
    `duplicate`, `not-granted`, `unsupported` or `error`). The
    *Run poll* line names the ticker mode (`worker` or `timer`), and the *Last poll error* line the count
    of consecutive failed polls.
  - No CSP change: the fetch is same-origin (`connect-src 'self'`), and `Permissions-Policy` restricts
    neither autoplay nor notifications. References: [Web Audio best practices](https://developer.mozilla.org/en-US/docs/Web/API/Web_Audio_API/Best_practices),
    [Notification.requestPermission](https://developer.mozilla.org/docs/Web/API/Notification/requestPermission_static),
    [Web Locks API](https://developer.mozilla.org/en-US/docs/Web/API/Web_Locks_API),
    [Chrome Energy Saver freezing](https://developer.chrome.com/blog/freezing-on-energy-saver).

### Harness Version 33 & Scoring Method Version 12 Updates

Prompted by the analysis of run 55 (Gemini 3.7 Flash @ `medium`, snapshot suite 8, harness 32, method
11). Three problems with the instrument explained most of that run's shortfall:

- The claim verifier's verdicts on the assessor's own sentences were booked against the candidate.
- Accused quotes were checked as bare fragments.
- The assessor's own-knowledge Accuracy deductions were wrong on 6 of 8 answers, and the docked level
  was what scored.

The run also exposed four record-keeping gaps. A re-run erased what it repaired. A re-run overwrote
the delivery-probe stamp. A replaced board kept stale metadata. And missing board quotes were counted
but never named. `HarnessVersion` moves to **"33"** and `ScoringMethodVersion` to **12**. No tool guide
moves, so `ToolGuidesSha256` and `CandidateSystemPromptSha256` do not move because of this round. One
EF Core migration, `AddBenchmarkRerunAndBoardProvenance`, adds seven nullable columns:

- `BenchmarkRuns.RerunCandidateDeliveryVerifiedAtUtc` and `GameSnapshotFormatVersionUsed`;
- `BenchmarkRunAnswers.RerunAtUtc`, `RerunOfStatus` and `RerunOfErrorMessage` (512);
- `BenchmarkGameSnapshots.SnapshotFormatVersion` and `BoardHeaderTimestamp` (32).

**Method 12 is a Fundamental break on every suite, not only on suite 8.** No method-12 Accuracy,
quality score or index is comparable with a method-11 one, and scores will generally rise across the
boundary, which is not evidence of anything about a candidate. `HarnessVersion` and
`ScoringMethodVersion` are both comparability keys, so the comparison view already refuses to rank
across the boundary. The H0 guard from harness 31 still refuses re-assess, re-grade and
evidence-informed re-grade on a method-11 run. **Rescore** stays allowed and never stamps 12 onto
levels it did not grade (`LastMethodRescoreCanApply` stays 10).

- **Own-knowledge deductions no longer lower Accuracy (scoring method 12).** The ACCURACY anchors and
  § 6 of the assessor preamble now say that **ACCURACY is graded against the rubric and the GAME BOARD
  only.** A statement the assessor believes false from its own knowledge, which neither settles, does
  not lower the level. The assessor reports it instead as an `unverifiedClaims` entry:
  `Suspected false: <the sentence, verbatim from the answer> — <reason>`. The sentence *"If a
  deduction does not come from the rubric, the evidence sentence MUST begin with `Not in rubric:`"* is
  replaced by *"A deduction that does not come from the rubric or the GAME BOARD is not made."*
  - **Parsing.** `BenchmarkSuspectedFalseClaim` recognises the prefix and splits the entry into the
    answer's sentence and the reason. The split takes the longest head that occurs in the answer, so a
    dash inside the sentence is safe. `BenchmarkAssessmentParser` checks the sentence, not the whole
    entry, against the answer, and stores the entry verbatim in `UnverifiedClaimsJson`.
  - **Verification.** The verifier receives the sentence alone, as an ordinary `unverifiedClaim`, and
    the verification item carries `suspectedFalse: true`, `suspicion` and `recordedClaim` (the stored
    entry). A refutation raises `RefutedClaim` and the second opinion, as for any claim.
  - **Report.** It counts these apart, per answer and in Assessor Findings: *"Suspected false by the
    assessor: N — refuted a (the verifier sided with the assessor), supported b, indeterminate c"*
    (harness 36 wording).
  - **The old marker.** `OutOfRubricAccuracyMarker` still parses, so stored method-11 evidence renders
    unchanged. A method-12 assessor that writes it anyway beside a sub-6 level still raises
    `OutOfRubricAccuracyDeduction`. Under method 12 that flag means *the instruction was not followed*,
    and `BenchmarkVerdictConsistency.OutOfRubricAccuracyDeductionDescription` words it by method
    version.
  - **The trade.** A true out-of-rubric error no longer costs Accuracy until the verifier refutes it.
    On run 55 that gave up 1 correct deduction against 6 wrong ones removed.

- **The assessor's own sentences are checked under their own role (B1).** `ExtractDisputedClaims`
  now returns two lists: `AnswerClaims` and `AssessorStatements`.
  - **Answer claims** are the critical-error quote and up to four digit-bearing answer sentences,
    split on sentence ends only (not on a bare newline). Each needs at least four words and one run of
    three letters, which drops fragments such as `To use it:\n1.`. Only these are persisted to
    `UnverifiedClaimsJson`.
  - **Assessor statements** are sentences of the accuracy evidence, or the review comment as a last
    resort. Two kinds of sentence are skipped: one that only reports what the answer says and quotes
    it (`^(The answer|It|The response) (states|says|claims|asserts|gives|lists|tells)`), which the
    accused-quote path already covers; and a `Suspected false:` entry, which is an answer sentence.
  - **The role.** Assessor statements are submitted with the new role `assessorStatement`.
    `IsOrdinaryClaim` excludes them, so they reach no claim count, no `RefutedClaim`, no *Refuted
    Claims* entry, no second-opinion trigger and nothing in the second reader's context.
  - **Flags.** A Refuted assessor statement with a citation raises `ContestedAccuracyDeduction`, its
    third cause. It is also an evidence-informed re-grade target and a synthesis contested basis.
  - **Verifier.** It gets an *ASSESSOR STATEMENT ADJUDICATION* paragraph and a per-claim line *"Stated
    by the first assessor (not part of the answer)."*
  - **Report.** It prints *"Assessor statements checked: N — supported a, refuted b, indeterminate
    c"* per answer and at run level, lists each refuted one as the assessor's error, and adds them to
    the Claim Verification Yield as a third population.
  - **Earlier runs.** Before harness 33 these sentences were stored as `unverifiedClaim`, and they
    cannot be told apart by text.

- **An accused quote is checked as the sentence it came from (B2).** `ExtractAccusedQuotes` widens
  each quoted span to the enclosing sentence or list item. The span ends at `.`, `!` or `?` followed
  by whitespace, or at a line break, and a leading list marker is dropped.
  - **Limits.** A widening beyond `AccusedQuoteMaxLength` (400) keeps the bare span. Spans whose
    widened ranges overlap become **one** submission, so two fragments of one sentence are checked
    once: run 55 Q17 is the fixture.
  - **The charge.** The assessor's evidence sentence that holds each quotation is attached as a
    separate line, *"Charge (the assessor's words; untrusted, not part of the claim): …"*, capped at
    400 characters.
  - **The record.** The item keeps `quotedFragments` and `charge`, and the report prints the fragments
    beside the widened sentence, so the quotation itself stays visible.

- **A cited function with no live call site cannot refute or support (B3).**
  `BenchmarkCitationLivenessCheck` runs on every verification whose citation is made only of
  `src/<file>.c:<lines>` references. For each reference it finds the enclosing function, scanning up
  from the cited line to the column-0 definition the indexer recognises. It then counts that name's
  `name(` occurrences in the GnollHack source that are not the definition, not a prototype, and not
  inside a comment or string. It reads the same directories, extensions, size limit and exclusions as
  the source indexer, from disk, and caches until HEAD moves.
  - **Effect.** When every cited function has zero live call sites, the item gains `citationNote`
    (*"cited function <name> has no live call site"*). `BenchmarkClaimVerification.EffectiveVerdict`,
    which every count and flag now reads, is then Indeterminate.
  - **The record.** The stored verdict is untouched, and the report and the grading prompts print
    both.
  - **Failure.** Any exception, or indexing still in progress, writes no note.
  - **Limits.** A function reached only through a function pointer or a macro has no `name(` call site,
    which is why the note demotes to Indeterminate and never to the opposite verdict. A wrong verdict
    that cites live code (run 55 Q5) is not caught.

- **Re-run provenance (D1, D2).**
  - **Delivery stamp.** `VerifyCandidateDeliveryBeforeRun` takes the target. The run path writes
    `CandidateDeliveryVerifiedAtUtc`, and both re-run paths write
    `RerunCandidateDeliveryVerifiedAtUtc`. The report keeps *"before the first question (…)"* and adds
    *"; re-verified before the re-run (…)"*.
  - **Earlier runs.** On a run before harness 33 whose stamp is later than its re-run's start, the
    report says the stamp is the re-run's and that the pre-run stamp was overwritten.
  - **Replaced status.** `ReExecuteSingleAnswerAsync` copies the answer's `Status` and truncated
    `ErrorMessage` into `RerunOfStatus` / `RerunOfErrorMessage` and stamps `RerunAtUtc` before it
    overwrites the row.
  - **Report.** The re-run block lists *"Q15 re-executed: was ProviderError — …"* per answer, and each
    such question gets a *Re-executed* line.
  - **Limit.** The failed attempt's tool-call rows are still deleted; the report says so.

- **Board provenance (D3).** `BenchmarkSnapshotHeaderParser` reads, from the first 12 lines only, the
  `Snapshot format: N` line, the version from `… GnollHack Version 4.3.0 (Build 20) …`, and the
  `snapshot at yyyy-MM-dd HH:mm:ss` time. Any miss is null; a board is operator-supplied text.
  - **Writes.** Board creation (`BenchmarkSnapshotImporter.BuildBoardAsync`) and text replacement
    (`UpdateSnapshotText`) set `SnapshotFormatVersion` and `BoardHeaderTimestamp`. They set
    `SourceGnollHackVersion` from the header when the caller gave none or the text was replaced.
  - **Captured time.** `CapturedAtUtc` keeps its meaning, when Overseer first received the board. The
    header time has no zone and is stored as printed.
  - **Runs.** `StampBoardProvenance` records the format on the run, parsing the text when the board
    predates the column. The manifest's *Game Snapshot* line prints *"format N"* or *"format not
    stated"* from harness 33.
  - **Viewer and export.** The snapshot viewer's metadata strip shows *Format* and *Board time*. The
    YAML export writes `suite.snapshot.snapshot_format`, which an import accepts and ignores, because
    the format is derived from the text.

- **Board quotes, named (C).**
  - **Report.** Each missing literal is listed under the manifest's *Rubric board quotes* line as
    `  - Q1: "…"`, capped at 20 with *"and N more"*.
  - **Run detail.** The notice lists them the same way, and it now appears even when no other
    integrity cause does.
  - **Question numbers.** The snapshot viewer, the question-import panel and the upload dialog printed
    `orderIndex + 1` although `OrderIndex` is stored 1-based, so they named the next question; they
    print it as stored.
  - **Start.** On a suite with a board, **Start Benchmark** first fetches
    `GET suites/{id}/board-facts-check`. When quotes are missing, a modal lists them with *"These
    rubrics quote text the board does not contain; grades on them will rest on stale facts."* and
    offers *Acknowledge & Start Run*. It is advisory: a failed check starts the run as if it were clean,
    and nothing is refused.

- **Run diagnostics (no version effect).**
  - **Download.** A download button beside the copy button saves the same text as
    `<suite>_<model>_run<id>_diagnostics.txt`.
  - **Elapsed.** The capture prints `Elapsed (run):` and `Re-run elapsed:` separately, because
    `CompletedAtUtc` stays fixed across a re-run.
  - **Scope.** It prints `Failed-question re-run covered:` once the run is terminal, and `… in progress
    over:` before.
  - **Counts.** `Verified N, second-graded M` is run-wide, followed by the re-run-scoped pair.
  - **Board and re-runs.** It prints the board format, the re-verification stamp, and each re-executed
    answer's replaced status.

### Harness Version 34 Updates

Prompted by the analysis of run 56 (Gemini 3.7 Flash @ `medium`, snapshot suite 8, harness 33, method
12). It found one defect in the chat system's cost accounting, one expensive tool-use habit that a tool
result can correct, and four defects in the grading instrument. `HarnessVersion` moves to **"34"**;
`ScoringMethodVersion` stays **12**. No tool guide changes, so `ToolGuidesSha256` and
`CandidateSystemPromptSha256` do not move. One EF Core migration, `AddBenchmarkAnswerReasoningTokens`,
adds the nullable column `BenchmarkRunAnswers.ReasoningTokens`.

- **Gemini thinking tokens are output tokens (C1).** Google's `usageMetadata.candidatesTokenCount`
  excludes `thoughtsTokenCount`, and Google bills both at the output rate. `GoogleProvider` now reports
  `OutputTokens` = candidates + thoughts and `ReasoningTokens` = thoughts, which is the contract
  `TokenUsageReport` states and `OpenAiResponsesProvider` already met (`output_tokens` includes
  reasoning).
  - **Comparability.** Gemini output-token and cost figures before harness 34, in chat and in the
    benchmark alike, **exclude thinking tokens** and are not comparable on cost with later ones. Stored
    figures are not rewritten.
  - **Context occupancy.** The chat's context-occupancy figure reads the last call's output tokens, so
    for Gemini it now over-states by that call's thoughts, as it already did for OpenAI.
  - **Record.** Each candidate answer stores `ReasoningTokens` (null on answers recorded before the
    migration). The report adds `, Reasoning=N` to each question's *Tokens* line and a
    *Of Which Reasoning Tokens* line under *Total Output Tokens*, with *"(not recorded on k
    answer(s))"* when some are null.

- **A definition pointer in source tool results (T1).** `source_code_search` (on a hit, not with
  `filenames_only`) and `source_code_view` append one line when the result shows a column-0 C function
  definition in a `.c` file — a `>>>`-marked line for the search, one of the first three lines of a
  view that does not end in a column-0 `}`:
  *"[Definition: learn() at src/spell.c:398. get_function_definition {"name": "learn"} returns the
  whole body in one call; paging it with source_code_view costs one model round per page.]"*
  (From harness 47 it reads *"returns the body from its first line, in long chunks"*; see *Harness
  Version 47 Updates*.)
  - **Shape.** At most two names and 300 characters; a `nethack` result names the `repository`
    argument. A prototype (`;`), a data-table row (`,`) and a macro are no definition.
  - **Budget.** `source_code_view` holds 308 characters back from its whole-line budget and puts the
    pointer ahead of its truncation notice. A search result that would push the pointer past
    `ToolExecutor`'s cap carries it first instead of last.
  - **Scope.** The pointer reaches chat and benchmark alike. It is tool output, not a tool guide, so
    `ToolGuidesSha256` does not fingerprint it. Run 56's Q16 read `learn()` in `src/spell.c` with
    repeated `source_code_view` pages; that is what the pointer is for.

- **Citation liveness, two blind spots closed (H1).** `BenchmarkCitationLivenessCheck` accepts a
  column-0 definition line only when its parameter list closes within 40 lines and is followed by `{`,
  directly or after K&R parameter declarations; a macro row in a data table (`SCROLL("mail", …),`) is
  no function, and the scan walks on upward. A **value reference** — the whole token `name` not
  followed by `(`, outside comments and strings, on a line that is not a `#define` of it — now counts as
  live, so a function reached through a function pointer (`set_occupation(learn, "studying")`) gets no
  note. The note still only ever demotes to Indeterminate, and it now errs toward silence: a dead
  function whose name is also a variable gets none.

- **The approval scan reaches the enclosing parenthesis (H2).** `IsApprovedInEvidence` used to stop at
  the first clause boundary even when that boundary lay inside a parenthetical enclosing the span, so
  *"Core claims match the rubric (items lie on the floor, not buried; … the exact '…' message; …)"*
  accused the approved quote. When the boundary lies inside such a parenthetical the scan reads, in
  order and the first with a marker deciding: the span's own clause; each further enclosing
  parenthetical outwards; then the clause holding the outermost opener, without the parenthetical.
  The innermost parenthetical is not read whole, since its other clauses judge other statements. A
  charge marker in the span's own clause still wins.

- **A docked `Suspected false:` sentence is flagged (H3).** Under method 12 an own-knowledge suspicion
  goes to `unverifiedClaims` and must not lower Accuracy; run 56 Q18 did both, unflagged, because its
  quoted span (*"Flame Burst"*) was under `AccusedQuoteMinLength`.
  - **Detection.** `DocksSuspectedFalse` takes every quoted span of the accuracy evidence of at least
    4 characters that the evidence does not approve of, and reports true when one occurs in the
    sentence of a `Suspected false:` entry, at an Accuracy level below 6. It raises
    `OutOfRubricAccuracyDeduction`, so the answer goes to the second reader as a marked out-of-rubric
    deduction does.
  - **Contest.** Such a sentence that the verifier **supports** with a citation raises
    `ContestedAccuracyDeduction`. The report names the cause *"docked suspected-false sentence
    supported"*, and the synthesis lists the sentence among the supported accusations. Advisory: no
    score moves.

- **Claim-verification instructions 3f–3h (H4).** After 3e the verifier reads: **3f** facts, not
  advice — a recommendation is refuted only through a false mechanic it states, otherwise
  Indeterminate; **3g** before refuting a formula, a table or a number, check for the same quantity in
  another notation and recompute the claim's own worked example; **3h** read the function the cited one
  hands the effect to before concluding that an effect is absent. Verification counts are not
  comparable across 33 → 34.

### Harness Version 35 Updates

Prompted by the analysis of runs 57 (Gemini 3.7 Flash @ `medium`) and 59 (GPT-5.6 Luna @ `high`),
snapshot suite 8, harness 34, method 12. All tool calls of both runs succeeded and no corpus defect was
found; the round corrects two tool-layer habits, adds one policy sentence, and repairs the grading
instrument. `HarnessVersion` moves to **"35"**; `ScoringMethodVersion` stays **12**. Four tool guides
and `_policy.md` change, so `ToolGuidesSha256` and `CandidateSystemPromptSha256` both move. No EF Core
migration.

- **`wiki_search` category guidance (T1).** `wiki_search.md` now says that `Guides` holds only the
  articles about the Gnoll Overseer app, and that the game-mechanics articles — spell casting, saving
  throws, praying, skills in general, eating — sit at the wiki root, where any `category` excludes
  them, so a mechanics question omits it. Run 59 set `category: Guides` on game questions and about 20
  of its 45 `wiki_search` calls returned topically irrelevant articles.

- **A compiled-out note in the source readers (T2).** `get_function_definition` and
  `source_code_view` end a result that shows lines inside a literal `#if 0` region with
  *"[Not compiled: file lines A-B are inside #if 0 ... #endif. They show removed or disabled code, not
  what the game does; the live code is outside them.]"* (up to three ranges, at most 300 characters,
  ahead of any truncation notice; `source_code_view` holds 308 characters back from its whole-line
  budget for it, and `get_function_definition` puts the note first when its body already fills
  `ToolExecutor`'s cap).
  `source_code_search` names up to two `>>>` matches in such a region. `SourceCompiledOutNote` tracks
  nesting across `#if`/`#ifdef`/`#ifndef`, ends a region at its matching `#endif`, `#else` or `#elif`,
  scans from the top of the file, and never guesses at any other condition. Run 59 Q16 read
  `study_book`'s `#if 0` body (`src/spell.c:933-960`) as live and earned a critical error for it. The
  note is tool output and an ordinary success; the three guides gained one sentence saying what it
  means.

- **One `_policy.md` sentence (T3, prompt-visible).** After the rule against looking up what is
  already in context: the snapshot says what the hero has and where things are, not how an item, a
  monster or a mechanic works, and a fact the advice depends on that neither the snapshot nor an earlier
  result states is looked up first. Run 57 stated five such mechanics wrongly without a lookup, the
  third observation after runs 52 and 56. It reaches every chat user and may add tool calls; its
  criterion and rollback trigger are pre-declared in the round's analysis (unlooked-up false mechanics
  at most 2; median model time above 13,200 ms, or mean tool calls per question above 4.5 without the
  count improving, or Conciseness below 90 → remove the sentence).

- **Flag-detector vocabulary (H1).** `BenchmarkVerdictConsistency.DefectRegex` recognises
  *imprecise*, *understates*, *overstates*, *inaccurate* and *the rubric's point* as a stated defect,
  so *"everything adjudicable … is correct, but it understates the rubric's point"* no longer raises
  `UnevidencedDeduction`; `FalsehoodRegex` recognises *opposite*, *contrary*, *denies* and *inverts*,
  so a stated falsehood is not read as an omission (`OmissionAsAccuracy`); and the out-of-rubric
  vocabulary accepts *beyond the verified* beside *beyond the verifiable*. Each misfire had cost a
  wasted second opinion and a wrong *Verification-cleared* entry on runs 57 and 59.

- **A cited file that is not in the index (H2).** `BenchmarkCitationLivenessCheck` adds the note
  *"cited file <path> is not in the indexed source"* when a verdict cites a `src/<file>` the indexed
  GnollHack source does not hold, and counts the verdict as Indeterminate, as the liveness note does.
  A file over `MaxSourceFileSizeKB` is also not in the index, and the wording is true for both. Run
  57 Q1 cited `src/mattackm.c:40`, a file that does not exist.

- **Duplicate claims removed before verification (H2).** An unverified claim whose text, without a
  leading `Suspected false:` prefix and with whitespace trimmed and collapsed, equals an earlier one's
  (ordinal, ignoring case) is verified once; the prefixed form is kept, since its role carries more.
  The report's unverified-claim count uses the same list, so it agrees with the *Claim Verification
  Yield* line. Run 57 Q9 listed one sentence twice.

- **Report wording (H3, H4).** The out-of-rubric line says *"which the scoring method does not permit
  as an accuracy deduction"* instead of naming method v7. The accused-sentence summary reads
  *"refuted n (the verifier sided with the assessor), supported m (the verifier sided with the
  answer), indeterminate k"* (harness 36 wording; see below). The
  *Claim Verification Yield* line follows the *Synthesis* cost line, so the five role cost lines are
  contiguous. When the second reader disputed a critical error, *Contested critical errors* adds that it
  counts quotes the claim verifier supported, while second-reader disputes are counted on the *Critical
  Errors* line. A `ContestedCriticalError` is described as supported *"as a standalone sentence; the
  error may lie in its context, so read the verdict's basis before treating the critical error as
  overturned"* — run 59 Q11's quoted sentence was true in isolation and the error was its context. The
  client's run diagnostics print *"Answers with verified claims: n"* instead of *"Verified n"*.

- **The synthesis gets its counts as data (H5).** `BenchmarkAssessmentPrompt.BuildFinalSynthesisPrompt`
  receives, per dimension, the number of answers at each level and, per answer, the verifier's outcome
  counts, and is told that a refuted claim and a critical error contested by the second reader or the
  verifier are advisory and reported as such, and that every count it states comes from that data.
  Run 57's synthesis repeated two wrong verdicts as defects and run 59's wrote *"Two questions (Q4, Q8,
  Q10, Q14, Q16)"*. The synthesis feeds no score.

- **Client-only, no version effect.** The completion sound and desktop notification were made robust
  in a visible, hidden, unfocused or minimized tab — see *Completion signals in a background tab*
  under Harness Version 32.

- **Comparability.** With `HarnessVersion`, `ToolGuidesSha256` and `CandidateSystemPromptSha256` all
  moving, and the round's rubric repair imported, the next suite-8 run is NotComparable with runs 57
  and 59.

### Harness Version 36 Updates

Prompted by the analysis of runs 60 (Gemini 3.7 Flash @ `medium`) and 61 (GPT-5.6 Luna @ `high`),
snapshot suite 8, harness 35, method 12, both graded with Gemini 3.8 Flash @ `medium` as second reader
and claim verifier. All 115 tool calls of the two runs succeeded. The claim verifier gave seven wrong
verdicts, four of them resting on a citation that could not have been evidence, and `wiki_search`
stayed silent when a `category` hid the article the model needed. `HarnessVersion` moves to
**"36"**; `ScoringMethodVersion` stays **12**. One tool guide changes, so `ToolGuidesSha256` moves;
`CandidateSystemPromptSha256` does not. No EF Core migration.

- **Two more citation notes (H1).** `BenchmarkCitationLivenessCheck` adds, beside the liveness note
  and the not-in-the-index note:
  - *"cited file <path> without a line"* when a verdict's only source citation names a `src/` or
    `include/` `.c` or `.h` file with no line, and nothing else in the citation names a wiki page
    (`wiki:`) or a board line (`board:`). A NetHack source path (`nethack/…`) is exempt, as for the
    other notes.
  - *"cited line <path>:<line> is only the definition line of <function>"* when a single cited line
    (not a range) in an indexed file is itself a function's definition line — it matches the
    definition patterns, names no keyword, and is followed by a body. A range is never noted this
    way, even one that starts on the definition line, and a citation with any reference inside a live
    function carries no note.

  A note reads as Indeterminate for every flag and count, exactly as the liveness note does
  (`BenchmarkCitationLivenessCheck.EffectiveVerdict`); the verdict is never turned into its opposite.
  A right verdict with a bad citation therefore loses its count — the accepted cost. The note is
  written when a verdict is stored and never recomputed, so **stored runs are not re-annotated**.
  Runs 60 and 61 had three verdicts citing a bare `src/shk.c` or `src/spell.c` and one citing
  `src/spell.c:5186`, the definition line of `percent_success`; one of them, a wrong *Supported*,
  drove a validated evidence-informed re-grade (run 60 Q7).

- **Instruction 5 says what a citation is (H1).** With a board it reads:

  > 5. CITATION REQUIREMENT: Every Supported or Refuted verdict MUST include a citation: a source file
  > with the line or line range that shows it, such as 'src/weapon.c:450' or 'src/spell.c:640-646'; a
  > wiki page title such as 'wiki:Yeenoghu'; or a game board line such as 'board: "a - a blessed +1
  > quarterstaff (weapon in hands)"'. A source file without a line is not a citation, and neither is
  > the line on which a function merely begins: cite the lines inside it that decide the claim. A
  > verdict without a citation, or with only such a citation, is read by the harness as Indeterminate.

  Without a board, the same text without the board clause. The old example of a bare file name
  (`'src/mon.c'`) is gone.

- **Instruction 3i, absence needs more than one place (H1).** After 3h:

  > 3i. Absence needs more than one place. Before you refute a claim that something has an effect, or
  > support a claim that it has none, search for every place the item, monster or function is handled:
  > an effect is often applied in a function that runs earlier or later than the one you found first —
  > a pre-effect and a post-effect, a caller, a shared check at the top of the attack routine. One
  > function that lacks the effect does not show that the effect is absent; if you cannot rule the
  > other places out, the verdict is Indeterminate.

  Run 61 Q11 refuted a lizard corpse's 13 turns of resistance from the post-effect, and magic
  cancellation against a cockatrice's touch from one function of the attack path.

- **Report wording (H3).** Both *Suspected false by the assessor* lines — per answer and in Assessor
  Findings — read *"refuted n (the verifier sided with the assessor), supported m (the verifier sided
  with the answer), indeterminate k"*. The earlier *"(the assessor was right)"* stated a verifier
  verdict as fact; run 61 Q11 printed it over two wrong refutations.

- **`wiki_search` names what a category hid (T1, chat and benchmark alike).** When `category` is set,
  the result is not empty, and the single best match for the query without the category lies outside
  it and is not among the results, the result carries

  > [Without category, the best match for this query is <path>, which is outside '<category>'. Omit
  > category to see it.]

  with the path cut at 120 characters, the category at 40 and the line at 240. It sits after the
  snippets, separated by a blank line and ahead of the *Showing N of M* line, unless the result is
  within 400 characters of its 13,000-character cap, in which case it goes first. Any failure of the
  probe yields no line. The empty-result miss payload (`BuildMissContent`) is unchanged; it already
  named the unfiltered match. `wiki_search.md` gains one sentence describing the line, which moves
  `ToolGuidesSha256`; per-tool guides are not inlined into the system prompt, so
  `CandidateSystemPromptSha256` stays. Run 61 set a category on about 20 of 37 searches, and five of
  them excluded the root-level mechanics article the question needed.

- **What does not move.** `ScoringMethodVersion` (12), `CandidateSystemPromptSha256`, the chat system
  prompt and `_policy.md`, and every `BenchmarkAnswerFlags` member. The grader roster is the user's
  choice: Gemini 3.8 Flash @ `medium` as second reader and claim verifier, because it is a different
  model from the candidates.

- **Comparability.** `HarnessVersion` and `ToolGuidesSha256` move, and the round's rubric repair
  (Q7, Q11, Q16, Q18) is imported, so the next suite-8 run is NotComparable with runs 60 and 61.
  Verification counts are not comparable across 35 and 36: a verdict the new notes demote was counted
  under 35.

### Harness Version 37 Updates

Prompted by the analysis of runs 62 (Gemini 3.7 Flash @ `medium`) and 63 (GPT-5.6 Luna @ `high`),
snapshot suite 8 on the format 8 board, harness 36, method 12, graded with Gemini 3.8 Flash @ `medium`
as second reader and claim verifier. All 106 tool calls of the two runs succeeded. The harness-36
*Without category* line was followed once in seven chances and its pre-declared rollback tripped, and
`wiki_search` returned three short articles as their stat blocks alone when only their titles matched.
`HarnessVersion` moves to **"37"**; `ScoringMethodVersion` stays **12**. One tool guide changes, so
`ToolGuidesSha256` moves; `CandidateSystemPromptSha256` does not. No EF Core migration.

- **A short article comes back whole whatever scored (T4, chat and benchmark alike).**
  `WikiSnippetExtractor.BuildSnippet` tests the short-article rule first: an article whose formatted
  length, header included, is at or under `PerResultChars / 2` (1,250 characters at the default) is
  returned whole, ending *— complete*, whether or not any section shares a term with the query. The
  lead-sections fallback for a query that scores no section now applies to longer articles only, and
  the ranked selection is unchanged. Run 63 Q18 searched *"garlic sulfurous ash ginseng sporal
  powder"*, got three articles of under 600 characters as their stat blocks only, and spent its next
  round on four `wiki_view` calls.

- **The *Without category* line is removed (T5, chat and benchmark alike).** A categorised non-empty
  `wiki_search` result is again the joined snippets followed by the *Showing N of M* line, as under
  harness 35; `BuildOutsideCategoryHint` is gone. The empty-result miss payload (`BuildMissContent`)
  still names the unfiltered match. `wiki_search.md` loses the sentence that described the line, which
  moves `ToolGuidesSha256` back to `f0c53b98…`, the value harness 35 recorded, so that fingerprint
  alone does not tell a 37 run from a 35 one; `HarnessVersion` does. Per-tool guides are not inlined
  into the system prompt, so `CandidateSystemPromptSha256` stays. A *[Without category …]* line in a
  result therefore dates a run to harness 36 exactly.

- **`get_artifact_stats` is Structured Lookup (H1).** `BenchmarkChatTransfer.ClassifyTool` puts it
  beside `get_monster_stats` and `get_item_stats`, so no tool in `Benchmark:AllowedTools` falls into
  *Other*. Runs 62 and 63 counted four such calls as *Other*; re-rendering their reports moves them.

- **Synthesis Divergence reads a denial (H2).** `QuestionsNamedWithFabrication` counts a sentence only
  when it holds a fabrication word that is not denied: a match is denied when the text before it in
  the same sentence ends with *rather than*, *instead of*, *not*, *never*, *no* or *without*, followed
  by at most two words and no punctuation. *"supported rather than invented"* and *"not an invented
  item"* name no question; *"inventing an automatic regeneration"* does. `FabricationRegex` and
  `MentionsFabrication`, which other detectors use, are unchanged. Run 63 listed Q13 and Q18 from a
  sentence that praised them.

- **Every second-opinion trigger prints in words (H3).** The report's `TriggerLabel` gains
  *out-of-rubric accuracy deduction* and *dimension outlier*; the client's
  `secondOpinionTriggerLabel` gains those two and *sample top-up*.

- **Instruction 3j, passed values are settled where they are assigned (H4).** After 3i:

  > 3j. Values passed are settled where they are assigned. When the code you cite only passes
  > variables on (for example a `case` block that calls a function with `duration` or `cures_sick`),
  > read where those variables are computed, and the object's data entry they come from, before you
  > refute a number, a die roll or a cure.

  Run 63 Q6 refuted a potion's 12d6 and its cures from the `case POT_HEALING:` block, which only
  passes values computed at the top of the function.

- **Verifier spend and a failed verification's raw text in the report (H5, H6).** Each answer's
  *Claim Verification* line ends with *"— N tool call(s), X input tokens, Y s"* from
  `ClaimVerificationToolCallCount`, `ClaimVerificationInputTokens` and `ClaimVerificationDurationMs`,
  naming only the columns present. *Harness Cost* adds *Verifier spend by answer*: the three answers
  with the most verifier input tokens, the first with its count, and the mean input tokens and tool
  calls per verified answer; it prints under *Claim Verification Yield* when the verifier is priced,
  and after the cost block otherwise. A failed verification's line adds the first 600 characters of
  `ClaimVerificationRawText`, on one line and with backticks replaced by apostrophes. All of it is
  computed at render time from stored columns, so a re-rendered report of an earlier run shows it too.

- **What does not move.** `ScoringMethodVersion` (12), `CandidateSystemPromptSha256`, the chat system
  prompt and `_policy.md`, and every `BenchmarkAnswerFlags` member.

- **Comparability.** `HarnessVersion` and `ToolGuidesSha256` move, and the round's rubric repair (Q1,
  Q5, Q6, Q11, Q16, Q17) is imported, so the next suite-8 run is NotComparable with runs 62 and 63.
  `wiki_search` result sizes and `wiki_view` counts are not comparable across 36 and 37 on questions
  whose searches return short articles.

### Harness Version 38 Updates

Prompted by the analysis of runs 64 (GPT-6 Luna @ `high`) and 65 (GPT-5.6 Luna @ `high`), snapshot
suite 8 on the format 8 board, harness 37, method 12, graded with Claude 5 Opus @ `medium` and Gemini
3.8 Flash @ `medium` as second reader and claim verifier. All 103 tool calls of the two runs
succeeded. The claim verifier returned Supported on three items for a true clause beside the one the
assessor charged, and two of the four validated evidence-informed re-grades then withdrew true
charges; two true facts docked to Accuracy 5 reached no check; and the synthesis summed the claim
counts itself and got them wrong. `HarnessVersion` moves to **"38"**; `ScoringMethodVersion` stays
**12**. One tool guide changes, so `ToolGuidesSha256` moves from `cc4cf83a…`;
`CandidateSystemPromptSha256` does not. No EF Core migration.

- **The claim verifier judges the charged part (H1).** An accused item whose quoted fragments are
  shorter than its sentence prints, after its *Charge* line:

  ```text
  Charged part (the words the assessor quoted, not part of the claim): "<part>"
  ```

  with several parts joined by `"; "`. `BenchmarkService` passes each submission's existing
  `QuotedFragments` as `claimChargedParts`; no column, flag or verdict field is added. The accused
  preamble now says to *judge the charged part*: Supported means the charged part is true as the
  answer states it, Refuted that it is false, and a true clause elsewhere in the sentence does not
  make a false charged part Supported. The critical-error block adds that the assessor's evidence
  names the part of the claim it holds false, and that a true clause elsewhere does not make the
  verdict Supported. After 3j:

  > 3k. When a claim joins several statements, a verdict about it is a verdict about the statement at
  > issue: the charged part of an accused sentence, or the part the assessor's evidence names for a
  > critical-error quote. Say in your basis which statement you checked.

  Run 65 Q1 was Supported from `src/mon.c:4935-4953`, the general peaceful-anger code, while the charge
  was the dwarf rule the sentence stated; run 65 Q8 was Supported from the board's *Controlled
  teleport* line while the hero carried a wand of digging; run 64 Q11's critical quote was Supported
  on the read-ability clause beside the charged "keep a casting ready". The first two became wrong
  evidence-informed withdrawals.

- **Accused sentences are checked at Accuracy 5 (H2).** `AccusedQuoteEligibleMaxAccuracyLevel` is 5,
  so an answer at Accuracy 5 or below, or with a contested verdict, submits the sentences its accuracy
  evidence quotes. Run 64 Q7 was docked for "while you're not confused" and run 65 Q10 for "can
  identify two items", both true (`src/read.c:2762-2786`), and neither reached the verifier. The cost
  is about four to six further checked items per run, US$0.15–0.30 at US$0.04–0.05 an item; the
  rollback is the constant back to 4 above US$0.06 an item or a run above US$3.80.

- **The synthesis gets harness-counted claim totals (H3).** Directly after the LEVEL DISTRIBUTION
  block, when any answer has a verification count:

  ```text
  --- CLAIM VERIFICATION TOTALS (counted by the harness; copy these figures rather than adding up the per-question lines) ---
  Unverified claims: <U> across <A> answer(s); verified: <S> supported, <R> refuted, <I> indeterminate
  --- END CLAIM VERIFICATION TOTALS ---
  ```

  It sums the per-answer `UnverifiedClaimCount`, `ClaimsSupportedCount`, `ClaimsRefutedCount` and
  `ClaimsIndeterminateCount` (null as 0), the same columns the report's *Assessor Findings* line sums,
  and `<A>` counts the answers with at least one unverified claim. Instruction 6 already required every
  count to be copied from a data block; until now no block carried these. Run 64's synthesis wrote
  "14 checked, 13 supported" against the report's 16 and 15.

- **`item_lookup` finds artifacts (T5, a tool change that live chat shares).** `WikiService` gains
  `GetLookupContextInCategories` and `GetRelevantContextInCategories`, whose category clause is a
  `BooleanQuery` of `SHOULD` `pathlower` wildcards, one per category; the single-category methods
  delegate to them. `ItemLookupTool` searches `item` **and** `artifact`, so `Artifacts/The Holy
  Grail.md` is a category hit and its exact title wins. The miss payload now says *"Both the 'item' and
  'artifact' path filters and an unfiltered search of the whole wiki missed"*; its opening is
  unchanged, so `BenchmarkToolResultClassifier` still reads it. `item_lookup.md` says artifacts are
  covered, which moves `ToolGuidesSha256`. `monster_lookup` is unchanged. Three calls in run 65 asked
  for the Grail and got *Grail of healing*, *Holy symbol* and holy water.

- **A minified `get_item_stats` payload keeps what the model needs (T6, a tool change that live chat
  shares).** When a result exceeds `TruncationThreshold`, `GetItemStatsTool.Minify` keeps `Stats`,
  `RawDefinition` and `Error`; its `Message` opens with the unchanged *"Response truncated due to size
  limits."* and, when the Level-2 fallback named why Level 1 failed, appends the original text from
  *"Structured values were not available:"* onwards; and it keeps the definition of the macro the raw
  definition invokes (the identifier before its first `(`, such as `SPELL`) when the result still fits
  the threshold with it. Run 64 Q11 received 572 characters: a positional `SPELL(...)` call with no
  legend and no reason.

- **What does not move.** `ScoringMethodVersion` (12), `CandidateSystemPromptSha256`, the chat system
  prompt and `_policy.md`, and every `BenchmarkAnswerFlags` member. The verifier and the synthesis feed
  no score.

- **Comparability.** `HarnessVersion` and `ToolGuidesSha256` move, and the round's rubric repair (Q6,
  Q7, Q10) is imported, so the next suite-8 run is NotComparable with runs 64 and 65. `item_lookup`
  results and counts are not comparable across 37 and 38 on questions about an artifact, and
  claim-verification counts are not comparable on answers at Accuracy 5.

### Harness Version 39 Updates

Prompted by the analysis of runs 66 (GPT-6 Sol @ `medium`) and 67 (GPT-5.6 Luna @ `max`), snapshot
suite 8 on the format 8 board, harness 38, method 12, graded with Claude 5.5 Opus @ `medium` and
Gemini 3.8 Flash @ `medium` as second reader and claim verifier. All 143 tool calls of the two runs
succeeded. A game word raised a false contested verdict; the disputed-answer summaries ignored the
accused sentences; and the claim verifier produced four more wrong verdicts (instances 40–43), two
of which a validated evidence-informed re-grade then relied on. `HarnessVersion` moves to **"39"**;
`ScoringMethodVersion` stays **12**. No tool guide changes, so `ToolGuidesSha256` stays `671d4949…`;
`CandidateSystemPromptSha256` does not move. No EF Core migration.

- **A contested verdict ignores the game senses of "hallucination" (H1).**
  `BenchmarkVerdictConsistency` masks the game vocabulary that shares the fabrication stem — *potion
  of hallucination*, *hallucination gamble / risk / effect / status / resistance*, *cures / causes /
  induces / from / or / and / to hallucination*, *hallucinating hero / player / character*, *while
  hallucinating* — with spaces of equal length before matching. The contested-verdict check reads the
  assessor's **comment and accuracy evidence only**, through the denial-aware
  `MentionsUndeniedFabrication` (sentence by sentence, as the synthesis path already did); the
  completeness evidence lists omissions and is no longer read. Run 67 Q5's *"a poison or
  hallucination gamble"* in completeness evidence raised a contested verdict and a second opinion.
  `MentionsFabrication` keeps its signature for its other caller and masks the same vocabulary.

- **Disputed-answer lines count accused sentences (H2).** A *Disputed Assessments* line whose answer
  has accused sentences adds `; accused sentences: S supported, R refuted, I indeterminate` inside its
  bracket (the bracket opens `[Accused sentences: …]` when the answer has no claim counts), and the
  answer DTO carries `accusedSupportedCount`, `accusedRefutedCount` and `accusedIndeterminateCount`
  (null without a verification record), all computed at render time from `ClaimVerificationJson` by
  the report's existing `AccusedSentencesOf` / `VerdictCounts`. The Run Integrity Notice prints them
  the same way. Run 67 Q3 read "0 supported, 0 refuted, 0 indeterminate" while its two accused
  sentences came back one Supported, one Refuted.

- **A macro's definition line is not evidence (H3a).** `BenchmarkCitationLivenessCheck` notes a
  verdict whose only source evidence is a single `src/*.c` or `include/*.h` line inside a `#define`
  header — the `#define` line or one of its backslash-continued lines, through the first line that
  does not end in `\`:

  ```text
  cited line <path>:<line> is only the definition of macro <NAME>
  ```

  and counts it Indeterminate, by the same path and storage as the harness-36 function-definition
  note. A range is never noted. Run 66 Q13 was refuted citing `src/objects.c:3549`, a parameter line of
  `#define SPELL(…)`.

- **The charged part gets its own verdict (H3b).** For an accused item that prints a *Charged part*
  line, the claim-verification schema asks for `chargedPartVerdict` (`Supported` | `Refuted` |
  `Indeterminate`) and `chargedPartBasis`, and instruction 3k adds: *"For an item that names a charged
  part, chargedPartVerdict is your verdict on that part alone, with its own citation in
  chargedPartBasis; the item's verdict field is ignored for such an item."* The parser receives which
  items carried the line (`BenchmarkClaimVerificationPrompt.ChargedPartItems`, the same rule the
  prompt uses) and stores the charged-part verdict as the item's verdict, with `chargedPartBasis` as
  its citation and basis, so every existing reader and every citation note works on it; the item's
  own verdict, citation and basis are kept as `itemVerdict`, `itemCitation` and `itemBasis` for
  display, and `chargedPart` is `true`. A missing or unparseable `chargedPartVerdict` keeps the item's
  own fields and counts Indeterminate with the note *"the charged part was not judged separately"*; a
  Supported or Refuted charged-part verdict whose basis names no `src/` or `include/` file, `wiki:` or
  `board:` is demoted to Indeterminate as a missing citation. The new stored fields are omitted when
  null, so earlier stored JSON reads unchanged. Run 67 Q7 was Supported on the uncharged clause
  although harness 38 printed the charged part.

- **Instruction 3l.** *"When a GnollHack wiki page states the property a claim is about — a spell's
  casting time, an item's effect, a stat block value — and your reading of the source seems to
  contradict it, name the wiki statement in your basis and cite the code that overrides it; the
  wiki's stat blocks are printed from the same game data. Without both, the verdict is
  Indeterminate."* Run 67 Q6 was refuted from `docast` while the wiki page the candidate read said
  "Casting time: 0 rounds", generated from the same flag.

- **One cost share, one number (H4).** The cost panel's largest-remainder apportioning is the exported
  pure function `apportionWholePercentShares`, and the Model Under Test card prints the candidate's
  apportioned share among the same roles, so card and panel print the same whole percent (run 66:
  25 % on the card, 26 % in the panel, for $0.6926 of $2.7247).

- **The diagnostics capture names the verifier (H5).** The `--- MODELS ---` block gains a `Verifier:`
  line in the form of its neighbours, or `Verifier: none selected`, and prints an unset service tier
  as `default (none requested)` in that block only.

- **No *Endpoint: official* row in the run progress dialog (H6).** The Model Under Test endpoint row
  appears only for a non-official endpoint, as the three grader rows already did. The report's
  manifest keeps its `Endpoint:` line.

- **`wiki_view` names what it cuts (T2, a tool change that live chat shares).** A `wiki_view` without
  a `section` whose rendered article is longer than the result cap returns

  ```text
  [Article is N characters; the first M are shown. Headings: H1; H2; …. Call wiki_view again with section set to one of them to read the rest.]
  ```

  followed by the article's first `M` characters, where the line, its newline and the shown text
  land at exactly the cap (less the spoiler-free suffix when that mode is on); the headings are every
  heading of the whole article from `MarkdownSectionExtractor.Headings`, the list the section-miss
  marker also uses, and the line is capped at 600 characters with a trailing `…`. Such a result no
  longer carries `ToolExecutor`'s `[Truncated:` suffix, so `BenchmarkToolResultClassifier` recognises
  the line at the start of a `wiki_view` result and marks the row **`partial`** (a tool's own
  partial-result notice), not `cut`. *Sacrifice Offering* (17,840 characters) was cut blind at 10,000
  on both runs.

- **Lookup headers name the path (T1, a tool change that live chat shares).** `monster_lookup`,
  `item_lookup` and the pre-injected wiki context print `--- Items/Torch.md ---` rather than
  `--- Torch.md ---`, as `wiki_view` and `wiki_search` already did.

- **What does not move.** `ScoringMethodVersion` (12), `ToolGuidesSha256`,
  `CandidateSystemPromptSha256`, the chat system prompt and `_policy.md`, and every
  `BenchmarkAnswerFlags` member. No stored score, level or cap changes.

- **Comparability.** Only the Instrument key `HarnessVersion` moves, so a harness-39 run of an
  otherwise identical configuration is one key away from runs 66 and 67. Contested-verdict counts,
  claim-verification counts on accused items with a charged part, and citation-note counts are not
  comparable across 38 and 39; a run stamped 38 or earlier carries no charged-part verdicts, and its
  stored verdicts are unchanged. `wiki_view` result lengths are not comparable on over-cap articles.

### Harness Version 40 Updates

A two-family assessor panel. The benchmark grades OpenAI and Anthropic candidates, and a single
assessor from either family grades one of them as a same-family judge; the roster rule keeps Google
models in non-scoring roles. A run may therefore name a **co-assessor** beside the assessor, and the
two grade it as a panel. The strategy, the roster rules and the limits of what the panel can show are
in § 3, **The Two-Family Assessor Panel**. `HarnessVersion` moves to **"40"**; `ScoringMethodVersion`
stays **12**. No tool guide changes, so `ToolGuidesSha256` does not move, and neither does
`CandidateSystemPromptSha256`. EF Core migration `AddBenchmarkAssessorPanel` adds columns only, with no
data motion (§ 5).

- **Two members grade every answer.** Member A is the assessor; member B is the co-assessor
  (`CoAssessorModelConfigurationId`, its snapshot and `CoAssessorEffectiveMaxOutputTokens`, captured at
  launch like the other roles). A **panel run** is a run with a co-assessor
  (`BenchmarkRunFinalizer.IsPanelRun`). Both members grade every answer concurrently, with the
  identical prompt and blind to each other. Member A's verdict fills the primary columns as before;
  member B's fills the `Co*` columns, with its whole verdict — levels, critical error and its quote,
  quality and raw quality, comment, evidence, unverified claims and advisory flags — in
  `CoAssessmentJson`. Every answer of a panel run is created with `CoAssessmentStatus = Pending` (null
  in a single-assessor run), and every re-run resets it to `Pending`. A rescore recomputes member B
  from the levels in `CoAssessmentJson` as it recomputes member A from the primary columns.

- **The panel score is what publishes.** `PanelQualityScore` is the mean of the two members' final
  quality scores, set only when both are `Scored`, and every index, statistic, chart and item analysis
  reads it through `BenchmarkScoring.IndexQuality`. An answer without a panel score is excluded from the
  index exactly as a failed assessment is, and a member-B verdict that is pending, assessing or failed
  is unresolved work (`HasUnresolvedWork`): the run ends `CompletedWithErrors` until the assessment is
  retried, never silently indexed on member A alone. A model-produced empty answer scores 0 under both
  members, so its panel score is 0; any other empty answer, or a board-guard failure, fails both
  members. `PanelDisagreed` marks an answer whose members are more than 15 points apart
  (`SecondOpinionDisagreementPoints`) or split on `criticalError`; the run view badges it *MEMBERS
  DISAGREE*, and the published score is still the mean.

- **The second opinion becomes the reference reader.** In a panel run the second-opinion role grades
  every answer, blind, and never scores. The launcher stamps `SecondOpinionModeUsed = All` whatever mode
  was requested (an explicit *Off* still drops the role), the run reads blind whatever the scoring
  profile says, and the start dialog disables the mode selector. The reader waits for both members and
  is compared with the panel score: `SecondOpinionMeanAbsDelta` and `SecondOpinionMeanSignedDelta` are
  reader against panel, and a critical-error split counts only where both members agree and the reader
  differs. Its disagreement (`DisagreesWithPanel`) is a gap above 15 points from the panel score, or a
  flag opposite to one both members agree on; a split panel has no agreed flag to disagree with.
  The role's names, how to choose its settings and its limits as an anchor are in § 3, under
  **Names**, **Choosing second-reader and reference-reader settings** and **Limits of the reference
  reader**.

- **One claim verification over the union of both members' charges.** The verifier runs once per
  answer over every charge either member raised — unverified claims, critical-error quotes,
  out-of-rubric bases, accused sentences — and each item records in `raisedBy` (`"A"`, `"B"` or both)
  which member raised it; the field is omitted in a single-assessor run. With more than one member the
  prompt words the charges neutrally (*"An assessor…"*) and prints one evidence block per member,
  labeled `(Assessor 1)` and `(Assessor 2)`. The claim numbers of the critical-error quote and the
  out-of-rubric basis are derived from the roles the items carry rather than from fixed positions, so
  both members' quotes can be present; a single-assessor prompt is byte-identical to harness 39. Each
  member's contested flags are derived from the items it raised: member A's in `AnswerFlags`, member B's
  in `CoAssessmentJson`.

- **No evidence-informed re-grade in a panel run.** It re-grades as member A alone, which would give
  one family's judge a correction channel the other does not have. The report's sensitivity figures
  built on it — contested-verdict, evidence-informed, verification-cleared and FORM-cleared — are not
  computed for a panel run; the member-alone indices take their place.

- **Two syntheses, with structured findings.** In a panel run each member writes its own synthesis from
  its own verdicts, one after the other: member A's to the existing synthesis columns, member B's to
  `CoAssessorFinalScore`, `CoAssessorSynthesisJson`, `CoAssessorSynthesisText` and
  `CoAssessorSynthesisParseFailed`. A panel synthesis carries no reference-reader or re-grade data, and
  each member's claim lists and counts cover only the items it raised. Every synthesis, single-assessor
  runs included, gains a `findings` array in its JSON schema and instruction 7:

  > 7. List every strength and weakness you name in `findings` as well, one entry each: `kind` is
  > "strength" or "weakness"; `category` is one of accuracy, completeness, conciseness, readability,
  > critical_error, tool_use, other; `questions` lists the question numbers the finding rests on, empty
  > for a run-wide finding; `text` states it in one sentence.

  `BenchmarkAssessmentParser.ParseSynthesisFindings` never throws: an entry with a bad kind or empty
  text is skipped and an unknown category reads as `other`. `BenchmarkSynthesisConvergence` compares the
  two members' findings by `(kind, category, question)` — a multi-question finding becomes one row per
  question, a run-wide one a row with no question — and marks each row `Convergent`, `MemberAOnly` or
  `MemberBOnly` (*Both members*, *Member A only*, *Member B only* in the UI). The run view shows the two
  syntheses in tabs beside a computed *Agreement* tab.

- **Panel statistics and member-alone indices.** The finalizer stores `PanelGradedAnswerCount`,
  `PanelMeanAbsDelta`, `PanelMeanSignedDelta` (B − A), `PanelCriticalErrorSplitCount`,
  `PanelDisagreementCount` and `PanelIntraclassCorrelation` (ICC(A,1)), and each member's own
  difficulty-weighted index over the answers the panel scored, `AssessorOnlyQualityIndex` and
  `CoAssessorOnlyQualityIndex`. The member-alone indices are advisory, and are withheld with the headline
  index when a terminal failure withholds it. Formulas under **Aggregation Formulas**.

- **Judge-family diagnostics in Model Comparison.** When any charted run is a panel run, the comparison
  carries `PanelDiagnostics` (`BenchmarkPanelDiagnostics.Compute`: pure, no model call, no score
  changed), and the Markdown export appends it as a trailing block. It is not applicable unless every
  run is a panel run graded by the same member A and member B — the grader fields
  `BenchmarkComparabilityKey` signs — and by the same reference reader where one is present. It carries:
  1. **Per-entry indices** under member A alone, member B alone, the panel and the reference reader,
     pooled over the entry's runs with the finalizer's formulas. The reader's index appears only for an
     entry where it graded every answer the panel scored; a manual trial verdict is not the reader's.
  2. **Rankings** under each grader. A **judge-dependent pair** is two entries that member A and member
     B rank in opposite order (a tie is not a reversal); a **reference-dependent pair** is two entries
     the panel and the reference reader rank in opposite order.
  3. **Family gap table.** For each pair of candidate providers, questions are paired by question key
     and item revision, and `GapA`, `GapB`, `GapPanel` and `GapRef` are the means of the per-question
     differences between the families' mean quality, each with a 95 % Student t interval, withheld below
     5 paired questions. For the pair of the members' own providers, provider 1 is member A's and
     provider 2 member B's, and two contrasts are added: `InteractionContrast` = GapA − GapB, *"total
     same-family preference of both members; does not measure the bias of the panel mean"*, and
     `AsymmetryEstimate` = GapPanel − GapRef, *"estimated panel bias; valid only if the reference reader
     is neutral between these two families"*. Other pairs are ordered alphabetically.
  4. **Accusation audit.** For each member and candidate provider, the charges the member raised —
     verification items whose `raisedBy` names it and whose roles are a critical-error quote, an accused
     sentence, a suspected-false claim or an out-of-rubric basis — counted as *Overturned*, *Upheld* and
     *Indeterminate* by `EffectiveVerdict`. A charge against the answer is overturned by *Supported*;
     an out-of-rubric basis, which is the member's own statement, is overturned by *Refuted*. The
     overturn rate is Overturned / (Overturned + Upheld), indeterminate excluded. `FamilyOverturnGap` is
     a member's rate on other-family candidates minus its rate on same-family ones, withheld below 10
     ruled charges on either side.
  5. **Caveats**, a fixed list stating what each figure can and cannot show.

- **Launcher rules.** `StartBenchmarkRunRequest.coAssessorModelConfigurationId` is validated like the
  second opinion (enabled, an API key, the Benchmark role, the endpoint policy), and the run is refused
  (400) when the co-assessor is the assessor's configuration, when the two share a provider (*"A panel
  needs members from two providers…"*), or when the model under test is the same model as either member
  — provider and model id, trimmed and case-insensitive (`BenchmarkComplianceGuard.IsSameModel`; *"A
  model under test cannot grade itself…"*). A panel run skips the acknowledgeable same-provider 409 gate
  and records `SameProviderAcknowledged = false`; single-assessor runs keep the gate. The start dialog
  adds *Co-Assessor* (default *None — single assessor*), shows both refusals as
  warnings before Start, and advises — without blocking — when the reference reader or the claim
  verifier shares a provider with the model under test or a panel member. The selection is remembered
  with the other launcher settings.

- **Grader overrides are refused in a panel run.** Retry-failed-assessments, reassess, re-run synthesis
  and single-answer re-run with an override configuration return 400 (*"This is a panel run. Grader
  overrides are refused…"*): a panel graded partly by a substitute model is a mixed instrument. Without
  an override they run on the run's own members. Reassess takes `member` (`A`, `B` or `Both`). A trial
  re-assessment (*Try another assessor*) writes to the reference-reader slot and never scores; in a panel
  run it may only fill an empty slot, and replacing an existing reference verdict returns 409 whatever
  `replaceExistingSecondOpinion` says, so the UI hides that option. With the reader in `All` mode a trial
  is possible only on an answer whose reader call failed.

- **Calibration target.** An assessor calibration takes `compareAgainst` (`Assessor`, `CoAssessor` or
  `Panel`, the last two on panel runs only), stored as `BenchmarkAssessorCalibration.ComparedAgainst`.

- **Cost.** The pricing snapshot gains a `coAssessor` card beside `secondOpinion`, written only in a panel
  run, so a single-assessor run's pricing snapshot is unchanged. The cost roles `CoAssessor` and
  `CoSynthesis` are priced on that card and included in grading, and the cost is marked incomplete when
  either spent without a card; multi-run analysis names them *Co-assessor* and *Co-assessor synthesis*.
  `TotalCoAssessment*` is recomputed from the answer rows like `TotalAssessment*`; `TotalCoSynthesis*`
  is recorded at run level like `TotalSynthesis*`. Each member is its own configuration and so its own
  rate-limit bucket.

- **Report.** A panel run adds `### Co-Assessor (Panel Member B)` to the manifest, marks the assessor
  *Panel member A*, prints `### Panel Agreement`, `### Reference Reader Agreement`, the member-alone
  indices and a *Panel Disclosure* of which roles scored, gives every question block member B's verdict,
  the panel score and the reference reader, and splits § 6 into `### 6.1 Panel Member A:`,
  `### 6.2 Panel Member B:` and `### 6.3 Where the Readers Agree and Disagree (computed)`. A
  single-assessor report is unchanged except that § 6 prints the synthesis findings as **Strengths** and
  **Weaknesses** when present.

- **What does not move.** `ScoringMethodVersion` (12): the per-verdict grading rules do not change and
  single-assessor runs score exactly as before. No `BenchmarkAnswerFlags` member is added.
  `BenchmarkComparabilityKey.DefinitionVersion` stays 2: `AssessorConfiguration` appends
  `;panelMember=` and member B's grader fields only when a co-assessor graded, so every existing run's
  key value is byte-identical. `ToolGuidesSha256`, `CandidateSystemPromptSha256`, the chat system prompt
  and `_policy.md` do not move.

- **Comparability.** Only the Instrument key `HarnessVersion` moves for a single-assessor run, which
  grades as under 39 apart from the findings schema. Between a panel run and a single-assessor run at
  harness 40, `AssessorConfiguration` differs, and so does `SecondOpinionConfiguration` unless the
  single-assessor run already used the same reader in `All` mode, blind; the consequences are in § 3.
  Two panel runs under the same panel and reader differ in neither.

### Harness Version 41 Updates

The runs 68–72 round (2026-09-27), the first set graded by the two-family panel. The report, the
diagnostics, the detectors and the verifier's notes are made honest about the panel, and two tool
corrections reach the production chat. `HarnessVersion` moves to **"41"**, and `ToolGuidesSha256` moves
(five guide sentences). `ScoringMethodVersion` stays **12**; `CandidateSystemPromptSha256`, the chat
system prompt and `_policy.md` do not move. No EF Core migration: every new figure is computed at render
time from stored columns and JSON.

**Report and diagnostics (panel runs only; a single-assessor report is unchanged).**

- **Charges are attributed by member.** Every per-answer charge line — an accusation, an assessor
  statement, a suspected-false claim, a refuted claim — names *member A*, *member B* or *both members*
  from the verification item's `raisedBy`. The run totals for accused sentences, suspected-false claims
  and supported accusations print as *"A n, B m, both k"*, where A and B count items that member raised
  alone. Member A's contested-deduction causes read only the items member A raised.
- **Claim counts are the union.** *Unverified Claims* counts the union of ordinary claims in
  `ClaimVerificationJson` with its verdicts, followed by *(member A n, member B m, both k)*, instead of
  summing member A's `UnverifiedClaimCount`.
- **Per-member and panel figures.** *Dimensional Score Averages* is a table of member A, member B and the
  panel (member B's points from `CoAssessmentJson` levels through the run's level scores). The FORM-only
  and out-of-scope counts, the out-of-rubric accuracy deductions, the advisory flags and the contested
  counts print as *"A n, B m"*; run-level stored counts stay member A's. The response-style conflict note
  is read on the panel averages.
- **Reference-reader wording.** *Disputed Assessments* compares the panel score (with each member's score
  and critical-error flag) against the reference reader. *Critical Errors* counts a cap from either
  member and names the members that flagged it, and the lines that point at it print only when it
  prints. Every "second reader" phrase in a panel report reads "reference reader", and member A's block
  is headed `### Assessor (Panel Member A)`.
- **Board delivery and overlap.** The delivery line gains a `co-assessor` figure and looks every role up
  by name. *Measured overlap* sums, per answer, the slower of the two members' assessment times, plus
  the co-synthesis duration, and names both stages.
- **Agreement (§ 6.3 and the Agreement tab).** `BenchmarkSynthesisConvergence` makes **one row per
  finding**, carrying all its questions (`Questions`, printed *Q1, Q4*), instead of one row per question.
  Findings of the two members that share kind and category and whose question sets overlap (or are both
  run-wide) are one `Convergent` row. A strength of one member and a weakness of the other in the same
  category on overlapping questions, neither with a same-kind match, is **`Conflicting`** (*Members
  disagree*). The DTO field `BenchmarkSynthesisConvergenceRowDto.Question` became `Questions` (`int[]`);
  the client is its only consumer.
- **Other report lines.** *Refuted Claims* prints *Basis:* only when it differs from *Citation:*. An
  Anthropic candidate's reasoning tokens print *n/a* (thinking is counted in output tokens) and the
  per-question `, Reasoning=0` is dropped. The provider-terms line names the reference reader and the
  claim verifier after the two members. The Tool Usage Profile prints *Section not found: N* by tool.
- **Diagnostics capture (Copy diagnostics).** A panel run prints *Reference reader:* for the second model
  and `reference-read N`; `holistic: A x, B y`; a `panel:` line with both member-alone indices, mean
  |B−A|, mean B−A, ICC, disagreements and critical-error splits; `reference reader vs panel:` for the
  agreement line; member B's flag counts; the union claim count with the per-member split; per question
  `panel=`, `b=`, `bLevels=` and `boardChars=A/B/reader/verifier`; and
  `sameProviderAcknowledged=n/a (panel run)`. `score=` and `levels=` are member A's.

**Verification and detectors (all runs).**

- **Label-insensitive union manifest (H12).** `BenchmarkService.ItemKey` strips a list marker, a leading
  bold label (`**Label:**`), emphasis and code-span marks and extra whitespace, and compares ignoring
  case. The union manifest, the member-text comparisons and the contested-flag checks
  (`CriticalErrorQuoteWasSupported`, `OutOfRubricBasisWasRefuted`) use it, so a member-B copy of member
  A's item is one item raised by both and keeps member B's contested flag. The single-assessor manifest
  is unchanged.
- **Omission detector (H8).** Clauses whose subject is the rubric (*"which the rubric does not state"*,
  *"not stated in the rubric"*) are removed before matching, and *"without noting / mentioning /
  stating / listing / naming"* and *"are not stated"* count as an omission.
- **Verifier budget (H14).** The claim verifier's tool budget is `ToolCallBudget` (≤ 0 → 15) plus
  `Benchmark:ClaimVerification:ToolCallBudgetPerItem` per manifest item, capped at `ToolCallBudgetMax`
  and never below the base; its tool iterations are at least half the budget and its model calls at
  least the iterations plus four. `Overseer/appsettings.json` sets `ToolCallBudgetPerItem: 1` and
  `ToolCallBudgetMax: 30`, so the budget is 15 + 1 per item, at most 30. The figure the verifier prompt
  prints moves with it in every run. Setting `ToolCallBudgetPerItem` to 0 restores the fixed budget.
- **Citation notes (H9–H11).** The macro-definition note covers only a `#define`'s name and its
  parameter list (to the row closing it), not the macro's body. A prose line reference — *"src/x.c at
  line 156"*, *"lines 10–20"*, *"L5"* — counts as a line citation, and a free-standing *line N* is
  attributed to the one source file named when the text names exactly one and no board or wiki. A cited
  line or range whose every line is blank or a comment gets *"cited line … is blank or a comment"* (or
  *"cited lines … are blank or comments"*) and counts as Indeterminate. A function called only inside an
  `#if 0` region now has no live call site.

**Chat and benchmark alike (the production tools).**

- **`wiki_view` section miss on an over-cap article (T1).** When the requested section is not in an
  article longer than the result cap, `wiki_view` and `nethack_wiki_view` keep the marker line — the
  headings list — and end it *"Showing the first M of N characters; call wiki_view again with one of the
  headings above as section."*, followed by the start of the article, landing at exactly the cap with no
  `[Truncated:` suffix. Under the cap the result is unchanged (*"Returning full text."*). The benchmark
  classifier records the facet `SectionMiss` and the note `section miss`.
- **`[Not reachable: …]` (T2).** `get_function_definition`, `source_code_view` and `source_code_search`
  add *"[Not reachable: name() has no live call site in the indexed source, so the game never runs
  it.]"* when a result shows the column-0 definition of a GnollHack function with no live reference, at
  most once per result and never for the NetHack repository. Liveness comes from `SourceLivenessIndex`,
  a singleton shared with the citation check: a call or a value reference (a function pointer) outside
  comments, string literals and `#if 0` regions and outside the function's own definition, prototypes
  and `#define`s, searched over `src/`, `include/` and `win/win32/xpl/` and — as references only — the
  port sources under `win/` and `sys/`, so a window-procedure table or a platform `main` counts as a
  caller. The index is rebuilt when the repository's root or HEAD moves, and each name is memoized. On
  the 2026-09-27 GnollHack HEAD it flags 121 of about 6,100 column-0 definitions in `src/`; a warm lookup
  takes well under 1 ms, and a view or search result checks at most five definitions. A function reached
  only through a macro that builds its name would be flagged wrongly. (From harness 47 a `DLLEXPORT`
  function counts as live; see *Harness Version 47 Updates*.)

**Comparability.** `HarnessVersion` and `ToolGuidesSha256` both move, so a run after this round is two
Instrument keys from runs 68–72 and is NotComparable with them.

### Harness Version 42 Updates

The run-73 round (2026-09-28). Five grading and detector defects found on run 73 (GPT-6 Luna @ `max`,
panel-graded, snapshot suite 8 after its S1–S16 repair) are fixed, and a sixth in the client. None of
them moved a run-73 score. `HarnessVersion` moves to **"42"**. `ScoringMethodVersion` stays **12**:
H1 states a consequence of method 12's own rule — a claim the rubric does not settle is an
`unverifiedClaims` entry, not a deduction — rather than changing an anchor. `CandidateSystemPromptSha256`,
`ToolGuidesSha256`, the chat system prompt and `_policy.md` do not move. The same round adds the
run-completion documents (below), which need one EF Core migration, `AddBenchmarkRunReportDocuments`.

**Grading and verification.**

- **H1 — the SOURCE line is provenance, not the answer key.** On Q4 both panel members graded Accuracy 5
  with *"the only imprecision is the source citation"*, because the answer cited `use_lamp` at
  `src/apply.c:2602–2681` (what `get_function_definition` returned; `use_torch` calls `use_lamp`) while
  the rubric's SOURCE line named `src/apply.c:2435-2468`. The assessor prompt inserted the rubric verbatim
  and said nothing about SOURCE. `BenchmarkAssessmentPrompt` now adds, beside *"A claim the rubric does
  not mention is not thereby invented"*: *"The rubric's SOURCE line records where the rubric's author
  found its facts; it is not the list of correct citations."* A source location the SOURCE line does not
  name is not wrong for that reason and never lowers ACCURACY by itself; when the grader cannot tell
  whether it is right, it copies the sentence to `unverifiedClaims` for the claim verifier.
- **H2 — a definition line settles a claim about where a function is defined.** On the same Q4 the
  verifier *supported* *"use_lamp() … is defined starting at line 2604"*, and the harness-36 note
  (*"cited line src/apply.c:2604 is only the definition line of use_lamp"*) demoted the correct verdict to
  Indeterminate, because `BenchmarkCitationLivenessCheck` saw only the citation. `NoteFor(citation,
  claim)` now takes the verified item's claim, and the definition-line note is not written when the claim
  names the function as a whole identifier (`use_lamp` or `use_lamp()`) **and** holds an integer within
  `DefinitionLineClaimTolerance` = 5 of the cited line; the citation still gets the ordinary liveness
  check. `NoteFor(citation)` without a claim behaves as before. The verifier's instruction 5 (both the
  board and the no-board variant) now reads *"…and neither is the line on which a function merely begins,
  unless the claim is about where that function is defined: cite the lines inside it that decide the
  claim."*
- **H3 — a trivial imprecision is not a fabrication.** Q13's member-A evidence, *"the only imprecision is
  the invented fractional raw values"*, beside Accuracy 5, raised *Contested verdict*, because
  `FabricationRegex` had no severity test. `BenchmarkVerdictConsistency.MinorSeverityRegex`,
  `\b(?:trivial|minor|slight|small|lesser|imprecis\w*)\b` (whole words, case-insensitive), exempts a
  sentence from `HasUndeniedFabrication`, and `BenchmarkAssessmentParser` raises `contestedVerdict` only
  when the verdict's Accuracy level is at most `ContestedVerdictMaxAccuracyLevel` = 4: a fabrication
  serious enough to question a missing critical error is not graded 5 or 6.
- **H4 — a list sentence charges its own item only.** *Synthesis Divergence* named Q4, Q7, Q12 and Q13
  from one synthesis sentence, *"Further accuracy defects of lesser consequence were recorded: a wrong
  source line citation … and invented fractional success percentages"*, because
  `QuestionsNamedWithFabrication` scoped by sentence. A sentence with a **list colon** — a colon followed
  by whitespace or the end of the sentence, so `src/apply.c:2604` is not one — is now split: the lead
  before the colon is one item, and the rest is split into items at `,` and `;` outside parentheses; a
  question reference counts only when its own item carries the undenied fabrication word. A sentence with
  no list colon keeps the sentence scope, and the H3 qualifier anywhere in a sentence exempts it.
- **H5 — one knowledge-base topic guard.** Run 73's report printed the knowledge-base under-use line on an
  all-mechanics suite: the keyword *options* matched `src/options.c:139` in Q1's SOURCE line, because
  `HasKnowledgeBaseRoutingQuestion` read the whole rubric, and the diagnostics capture had no guard at
  all. The guard is now one public method, `BenchmarkChatTransfer.HasKnowledgeBaseRoutingQuestion(answers)`,
  shared by the report builder and the run detail DTO (`hasKnowledgeBaseRoutingQuestion`). It removes the
  rubric's `**SOURCE**` section up to the next bold label (so a later section such as CRITICAL ERROR is
  still read) and ignores a keyword preceded by `/`, `\` or `.`, or followed by `.` and a letter, as part
  of a file name. The diagnostics capture prints the prompt-compliant parenthesis beside a zero
  knowledge-base count only when the guard is false; otherwise it prints *"(the suite has knowledge-base
  topics; see the report's Tool Routing section)"*. From harness 43 the guard reads the question text
  only (Harness Version 43 Updates, H5).
- **H6 — per-member Instrument Measurements (client only).** The run view's notice showed member A's
  counts alone (*"8 rubric format suggestion(s) not followed"*; the report had A 8, B 4). In a panel run
  each line now reads *"8 (member A) and 4 (member B) …"*, member B's counts are taken from its
  co-assessment flags, the *docked* sub-lines name member A (the only member whose docked subset the
  server computes), *"the assessor"* becomes *"a panel member"*, and the notice shows when either
  member's count is above zero.

**Run-completion documents.** A run can now carry its own two AI-written documents, the **Executive
Summary** and the **Report for AI Researchers and Developers** (the Report Pack's *Technical Report*,
relabeled everywhere it is shown; its stored type `BenchmarkReportAudience.TechnicalReport` is
unchanged). *Since 2026-10-15 the two run-completion documents are the Executive Summary and the Root
Cause Analysis; the Report for AI Researchers and Developers was retired (`ai-benchmark-report-pack.md`
§ 17).* The full description — trigger, queue, statuses, the write-now endpoint, restart handling and
the once-only rule — is [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 11; the writer
prompt, validation and rendering changes are its §§ 1, 3 and 7.

- **Launcher field: Report Writer** (optional), in the *Grading* fieldset after *Claim Verifier*, empty
  choice *None — no AI-written reports*, remembered with the other launcher settings.
  `StartBenchmarkRunRequest.ReportWriterModelConfigurationId` is stored as
  `BenchmarkRun.ReportWriterModelConfigurationId` and stamped on every member run of a series. The start
  is refused (400) for a configuration that is not an enabled Benchmark-role configuration with a key or
  that the endpoint policy refuses, for the model under test (*"The model under test cannot write its
  own reports."*) and for any writer from the candidate's provider (*"Choose a report writer from another
  provider than the model under test."*). *Changed 2026-09-29: a writer from the candidate's provider is
  now allowed after a warning and an explicit confirmation (`acknowledgeSameProviderReportWriter`, a 409
  of role `reportWriter` without it); only the model under test stays refused. See* AI Reports Tab:
  Writing Progress, PDF Viewer and Rewrites (2026-09-29).
- **Written once, after scoring.** When a run completes with a writer and a final synthesis,
  `BenchmarkRunReportDocumentService` queues behind any running report-pack job, checks the compliance
  guard and the writer, and writes the two documents once, with no peers, under
  `SystemAiUsageLog.RoleContext = 8`. `BenchmarkRun.ReportDocumentsStatus` and `ReportDocumentsMessage`
  record the outcome. Downloads only render; a later re-synthesis marks the documents stale and does not
  rewrite them. `POST /api/admin/benchmark/runs/{runId}/report-documents` writes them later, which is how
  a run launched with *None* — run 73 included — gets them.
- **The run report dialog** has an **AI-Written Reports** section above *Assessor Calibration*; the
  Download Center lists the documents under both packages. The usage guard reports a `runReportWriter`
  blocker for a configuration named by a run whose documents are Pending or Writing.
- **Report pack changes shipped with it**: `ReportFormatVersion` 2 (the *Evidence* lines under every
  strength, weakness and recommendation, and the stand-alone form); rule 5 now covers the recommendations
  of the Report for AI Researchers and Developers, rule 7 gains the Executive Summary's word caps and a
  limit of 6 recommendations, and a new rule 12 checks US English. **H7**: the writer prompt's
  single-member-finding note never printed in a panel run, because `AppendRows` matched the roles
  `assessor` / `coassessor` while the fact sheet writes `Panel member A` / `Panel member B`; it matches
  both now. **H8**: report-pack documents carried no purpose statement or distillation prohibition,
  although § 7 says every exportable Markdown report includes the purpose statement; the Executive
  Summary and the Report for AI Researchers and Developers now end with an *Evaluation terms* block that
  carries both, with a third-party model content sentence. (Rule 5 and the evidence lines went with the
  Report for AI Researchers and Developers on 2026-10-15.)

**Comparability.** Only the Instrument key `HarnessVersion` moves (41 → 42), so a run after this round,
on run 73's configuration, is **Tier C** against run 73. The report writer is **not** a comparability
key and is not part of `BenchmarkComparabilityKey`: two runs that differ only in their writer compare as
Tier A, because the writer grades nothing and writes after the run is scored.

### Harness Version 43 Updates

The run-74 round (2026-09-29). Seven grading, detector and report defects are fixed, one tool correction reaches
the production chat, and the run progress dialog follows the run-completion documents as a fourth stage.
`HarnessVersion` moves to **"43"**, and `ToolGuidesSha256` moves (the `get_item_stats` guide, T3 below).
`ScoringMethodVersion` stays **12**: no anchor, weight or level mapping changes. `CandidateSystemPromptSha256`,
the chat system prompt and `_policy.md` do not move. No EF Core migration: the new run-detail fields are
computed from stored rows when the detail is read.

**Grading and verification.**

- **H1 — a claim that begins with a referring word carries its antecedent.** A claim item whose first
  word — past a list marker, a bold label, markup and an opening quotation mark or parenthesis — is *It*,
  *Its*, *This*, *That*, *These*, *Those*, *They*, *Their*, *He* or *She*, in any case and with or without
  a contraction (*It's*, *They're*), reaches the claim verifier with the answer sentence before it
  (`BenchmarkService.StartsWithReferringWord`, `AntecedentSentence`). The sentence is found as accused
  sentences are found, and printed above the claim as *"Context (the sentence before this one in the
  answer, for what the first word refers to; it is not part of the claim): …"*, its whitespace collapsed
  and capped at `AntecedentMaxLength` = 300 characters, keeping the end behind an ellipsis
  (`BenchmarkClaimVerificationPrompt.AntecedentShown`). `WithAntecedents` sets it only on items with the
  unverified-claim role that are not also accused sentences, whose context block already names the text
  before them; `BuildPrompt(..., claimAntecedents)` prints it. Nothing is printed when the claim is not
  found in the answer or nothing precedes it. The verifier also gains instruction **3m**: *"A sentence
  that reports what a source says — the wiki says, the game's screen shows, the manual says — is checked
  against that source. It is Supported when the source says it, whether or not the source is right; if
  the source is wrong, say so in the basis. Refute it only when the source does not say it."*
- **H2 — a contained item merges into the longer one.** `BuildUnionClaimManifest` ends with
  `MergeContainedItems`: an item whose `ItemKey` occurs, ignoring case, inside the longer key of another
  item of the same kind in the same answer — both only unverified claims, or both only accused sentences —
  is dropped, and the longer item keeps its text and place and takes the dropped item's raising members.
  An unverified claim also takes the dropped item's suspected-false record when it has none; an accused
  sentence combines the quoted fragments and the charges (and keeps a context). A critical-error quote,
  an out-of-rubric basis, an assessor statement and an item with more than one role never merge. Shorter
  items merge first, each into the first containing item in manifest order, so a chain ends in its
  longest item.
- **H3 — the run-wide claim total in a panel synthesis.** A panel member's synthesis prompt printed only
  the claims that member raised, which is not the run's total. The *CLAIM VERIFICATION
  TOTALS* block of a panel run now prints two lines: *"Claims you raised: …"* (the member's own, as
  before) and *"All claims checked in this run (both members, each counted once): N across K answer(s);
  verified: … supported, … refuted, … indeterminate"*, from `BenchmarkRunClaimTotals.FromAnswers` — the
  ordinary claims of each answer's verifier record, the figures the report's *Assessor Findings* line
  prints. Instruction 6 adds *"When you state a run-wide claim total, copy the 'All claims checked'
  line."* A single-assessor synthesis prompt is unchanged.
- **H4 — a verification report is not a fabrication charge.** `BenchmarkVerdictConsistency.QuestionsNamedWithFabrication`
  skips a sentence that reports claim-verification results (`ReportsClaimVerification`): one naming the
  *verifier* or *verification* and a verdict (*refut…* or *supported*), case-insensitive. A refuted
  claim is advisory, not a fabrication the synthesis found.
- **H5 — the knowledge-base topic guard reads the question only.** `BenchmarkChatTransfer.HasKnowledgeBaseRoutingQuestion`
  reads each answer's question text and no longer the rubric: the rubric describes the expected answer,
  whose game terms (*"Escape options on this level"*) are not the question's topic. The keyword *options*
  is replaced by *options menu* and *game options*. The file-name exclusion of harness 42 is kept.
- **H6 — "other" findings stand alone.** In `BenchmarkSynthesisConvergence` a finding of category
  `other` never matches or conflicts with another member's finding, so each is its own member's row: two
  unrelated findings filed under *other* are no longer one Convergent or Conflicting row.
- **H7 — the reference reader's offset-adjusted disagreements.** The run report's *Reference Reader
  Agreement* section adds, in a panel run with at least 5 read answers that carry a panel score,
  *"Disagreements after removing the reader's mean offset (±x.x): N of M — Qx, … Advisory; the definition
  above is unchanged."* An answer counts when |reader − panel − offset| is above the disagreement
  threshold (15 points), or when the reader splits from the panel on critical error under the existing
  rule. A reader that grades uniformly higher or lower is therefore not counted as disagreeing throughout;
  the *Disagreements* line and its definition are unchanged.

**Report (all runs).**

- **R2 — one P90.** The run report's *Turn Duration Percentiles*, *Model Time Percentiles* and *Time to
  First Token* P90 values are interpolated between order statistics (`BenchmarkGroupStatistics.Percentile`,
  rounded to whole milliseconds), as the report pack computes them, so the run report and the report pack
  print the same P90. A re-rendered report of an older run can print a different P90 from the one it
  printed before.

**Chat and benchmark alike (the production tools).**

- **T3 — `get_item_stats` resolves a class-word name.** When no `src/objects.c` entry has the requested
  name, `get_item_stats` looks for the one item named *"… of <name>"* (case-insensitive, restricted to
  `object_class` when it is given), so `experience` finds `ioun stone of experience`, and returns its
  stats with the message *"Resolved 'X' to 'Y': no item is named 'X'."* before any message of its own.
  No match or more than one keeps the usual miss with its suggestions. The tool guide
  `Overseer/ToolGuides/get_item_stats.md` states the naming rule by class — wands, rings, potions,
  scrolls and spellbooks drop their class word; every other class keeps its full name — so
  `ToolGuidesSha256` moves.

**Run detail and the run progress dialog.**

- **New `BenchmarkRunDetailDto` fields**: `ReportWriterProvider`, `ReportWriterModelId` and
  `ReportWriterThinkingLevel` (the writer configuration's current values; null without a writer or when
  it was deleted), and `ReportDocumentsWrittenCount`, `ReportDocumentsDurationMs`,
  `ReportDocumentsCostUsd`, `ReportDocumentsInputTokens` and `ReportDocumentsOutputTokens`, summed over the
  run's stored run-completion documents (`SubjectKey` `run:<id>`, `Origin = RunCompletion`). The count is
  0 and the sums are null when there is none; the cost is also null when any document's cost is null.
  None of them is part of the run's own cost.
- **Stage 4 in the run progress dialog** — the report writer's row, the *Writing reports* rail item, the
  status line, the *Reports* stat cell, the cost panel's *Report writer* and *Run total with reports*,
  the completion signal and the diagnostics' `--- REPORTS ---` block — is described under *Run Progress
  Dialog* (§ 1). The run still ends Completed when scoring ends.

The report pack's format version 6 (panel dimensions, one P90, the reference-reader facts and the other
rendering and prompt changes of this round) is in [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 7.

**Comparability.** `HarnessVersion` and `ToolGuidesSha256` both move, so a run after this round is two
Instrument keys from a harness-42 run and is NotComparable with it.

### Harness Version 44 Updates

The run-75 round (2026-09-30). Four panel-bookkeeping and report defects are fixed, one tool correction
reaches the production chat, and the launcher records a prompt option every earlier run fixed silently.
`HarnessVersion` moves to **"44"**. `ScoringMethodVersion` stays **12**: no anchor, weight or level mapping
changes, and no answer flag is added. `ToolGuidesSha256` does not move (`917e30fe…`): no tool guide
changes. No EF Core migration: the new fields live inside `ClaimVerificationJson` and
`CandidatePromptOptionsJson`, which already carried `allowSourceCodeReferences`.

**Grading and the panel.**

- **H1 — per-role raisers.** A panel run's union claim manifest (`BenchmarkService.BuildUnionClaimManifest`)
  records, beside `raisedBy`, which members raised an item **in which role**: `accusedBy`, the members
  who quoted it as an accused sentence, and `suspectedBy`, the members who listed it *Suspected false:*.
  A plain unverified claim adds its member to `raisedBy` only. `MergeContainedItems` unites each set
  separately, and the stored verification record (`BenchmarkClaimVerification`) keeps both, omitted when
  null. `ContestedFindingsFor` reads accusations through `AccusedByMembers` and
  `SupportedDockedSuspicions` through `SuspectedByMembers`; the report's per-member accused and suspected
  counts, *Contested Accuracy Deductions*, the synthesis verdict summary and the diagnostics' accusation
  audit read the role's own set. A record stored before harness 44 has neither field and falls back to
  `raisedBy` (`AccusingMembers`, `SuspectingMembers`), so its report is unchanged — including run 75's,
  where member A's plain claim on Q15 and member B's accusation of the same sentence gave member A a
  *Contested accuracy deduction* at Accuracy 6. Re-assessing such a run under 44 rewrites its record. A
  single-assessor run is unchanged. The run report dialog names only the accusing member in *sentence
  … charged as false*.
- **H3 — convergence by shared questions.** `BenchmarkSynthesisConvergenceRow` carries `QuestionsA`,
  `QuestionsB` and `SharedQuestions`, sorted. Matching is unchanged (kind, category, intersecting
  questions), so no row changes status. The report's § 6.3 *Questions* cell of a row with both members
  reads `both Q13, Q15 · A only Q1, Q3, Q11 · B only Q9, Q16, Q18`, empty groups left out; a run-wide
  row keeps `—`. *At a Glance* shows a convergent row's shared questions only. The report pack's support
  label follows (format 9, [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 7).
- **H4 — member spread.** *Panel Agreement* prints, after ICC, `- **Member spread:** A 70–95 (SD 5.6),
  most frequent levels 6/3/6/5 on 8 of 18; B …` — each member's quality range, sample standard
  deviation and most frequent Accuracy/Completeness/Conciseness/Readability level vector with its count,
  over the panel-graded answers (`BenchmarkPanelDiagnostics.MemberSpread`; a tie goes to the vector met
  first in question order). When both standard deviations are below 8 quality points
  (`NarrowSpreadStandardDeviation`) it adds *"Both members used a narrow range, so ICC measures agreement
  on a few points' difference and says little; read the mean |B − A| and the disagreements instead."*
  Advisory; no score moves.

**Report (all runs).**

- **H5 — time per question.** The *At a Glance* Speed row reads `Speed Index: 73 / 100 · mean 17.2 s,
  median 14.7 s model time per question`; when the Speed Index is demoted the row leads with the median
  as before and adds the mean. *Results Summary* adds `- **Model Time Mean:** 17,204 ms per answered
  question` after the percentiles — the mean of `ModelTimeMs` over the Ok answers, the population of the
  median and of Model Comparison's `ModelTimeMeanMs`.
- **H2 — the source-reference branch is recorded.** See the launcher below. *Chat Prompt Under Test*
  opens with *"… the prompt real users receive with these settings."*, and a run that allowed source
  references adds under the Tools line *"Source code references: allowed — a user's default is
  disallowed (the Show source code references setting), so these answers may cite files and lines a
  default user's would not."*

**Launcher.**

- **Source Code References** — a select in the candidate fieldset beside **Response Style**, *Disallowed
  — production default* (the default) or *Allowed — answers cite source files and lines*, sent as
  `allowSourceCodeReferences` (`StartBenchmarkRunRequest.AllowSourceCodeReferences`, `bool?`; null
  resolves to disallowed, decided by the user on 2026-09-30) and remembered with the other launcher
  settings. The value reaches `BenchmarkCandidatePromptOptions.AllowSourceCodeReferences`, the estimate's
  instrument fingerprint and each series member. A series stores the resolved value; a series stored
  before the field existed resumes *Allowed*, as its first members ran. `ChatService` gives the two values
  opposite instructions (cite file and line / never cite them), and a user's
  `ShowSourceCodeReferences` defaults to off, so **every run up to harness 43 graded the non-default
  branch**. A run launched with the default therefore has another `CandidateSystemPromptSha256`
  (`1b512e27…` is the *Allowed* prompt of runs 64–75) and is not comparable with them; set *Allowed*
  explicitly to stay comparable. Recorded options stored without the member still read as allowed.

**Chat and benchmark alike (the production tools).**

- **T1 — trimmed arguments.** `get_item_stats`, `get_monster_stats` and `get_artifact_stats` trim `name`,
  and `get_item_stats` its `object_class`, before the blank check and the lookup; `get_knowledge_article`
  trims `topic`. A whitespace-only name still returns *Missing name parameter*. Run 75's Q11 missed on
  `"grail of healing "` and had to retry. Handler behavior only; no guide text changes.

**Run report dialog.** The key figures gain a *Mean Time per Question* card and a figure chooser; see
*Key Figures: Mean Time and the Figure Chooser* below.

The report pack's format version 9 and PDF layout 4 are in
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 7.

**Comparability.** Only the Instrument key `HarnessVersion` moves (43 → 44) for a run that sets *Allowed*,
so such a run on run 75's configuration is **Tier C** against run 75. A run with the default *Disallowed*
also moves `CandidateSystemPromptSha256` and is NotComparable with every earlier run.

### Key Figures: Mean Time and the Figure Chooser (2026-09-30)

*Part of the harness-44 round; nothing here grades anything.*

**Mean Time per Question.** A card right after the Speed Index card, always shown: the mean model time
over the answered questions (tool time excluded), `17.2 s` under a minute and `1m 12s` from one, with the
note *model time, tools excluded · median 14.7 s*; with no answered question it reads `—`, *no answered
question*. It has its own **Copy** and **Download** like every card.

**Choose figures.** Every `.score-card` carries a stable `data-figure` key (`intelligence`, `raw-quality`,
`unweighted-mean`, `speed`, `mean-time`, `panel`, `agreement`, `holistic`, `answer-duration`,
`wall-time`, `model-cost`, `estimated-cost`), unchanged by a label variant. Beside the *Key figures*
heading's **Copy** and **Download** sits a text-only **Choose figures**, showing *(9 of 12)* while a
subset is selected. It opens a nested dialog, *Choose key figures*: one checkbox per card the run shows
with its current value, *All* / *None* and a live *N of M selected* count. The selection is a filter on
both the Summary cards and the whole-strip image, and every change applies at once: the cards behind
the dialog appear and disappear as boxes are checked, and the choice is stored immediately. **Done**,
the close button in the header (tooltip *Close*), Escape and a backdrop click all just close the
dialog. An unselected card is hidden (the `hidden` attribute), not removed, so the chooser still lists
it and it can be selected again. An empty selection is allowed: the card grid is hidden and the Summary
shows *No key figures are selected. Use Choose figures to show them.* in its place. The choice is stored
as the **excluded** keys in `localStorage['overseer.benchmark.runReport.keyFigures']` (`{ "version": 1,
"excluded": [...] }`), so a card added later is included, and it applies to every run report; the
header's one-click **Copy** and **Download** export the selection, and their names add *", 9 of 12 key
figures"*. The whole-strip image lays out any subset square or landscape, never portrait, with
footnotes from the included cards only; when the selection leaves none of a run's cards, the export
says *None of this run's key figures is selected; use Choose figures.* instead of making an image.
Per-card exports are unaffected.

### Run Report Header and Key-Figures Images: Run Settings (2026-09-30)

*Presentation only: nothing is graded differently, and neither the harness version nor the scoring
method version changes.*

**The header.** Under the run report's title, the run's settings are a labeled definition list
(`app-run-facts`, `run-report-frame/run-facts.*`), not a line of text. Its rows, in order: **Model**;
**Assessor**, or **Assessors** on a panel run with member **A** and member **B** tagged as the
Calibration tab's picker tags them; **Prompt**, only when the run recorded prompt options, as
*Gameplay Help* with *concise* / *detailed*, *tools on* / *tools off* and *snapshot* as neutral badges;
**Scoring profile** (*Default* when none is recorded); **Started**, a `<time>` in UTC; and **Board**,
only for a run from harness 30 on that recorded board delivery. The reference reader, the claim
verifier and the report writer stay in the **Configuration** tab.

**Badges.** Every model carries the model pickers' badges by the pickers' rules (`runFactBadges`): the
thinking level only when one is configured, the reasoning mode only when it is not `default` or
`standard`, and the provider always. The model under test also shows its requested service tier when
one was set and *Custom endpoint* when the run did not use the official endpoint, both as the neutral
global `.config-badge`. Each badge has a visually hidden lead-in (*thinking level*, *reasoning mode*,
*service tier*), and nothing in the list carries a `title` tooltip.

**Widths.** The list flows rather than forming a grid: each label/value pair sits inline, the pairs
wrap as the width allows, and a tall pair never stretches its neighbor. Below 36 rem of the list's width
each pair takes a line and its label stacks above its value. (The first version was a two-column grid
from 64 rem, which left empty rows beside a tall *Board*; see the compact header below.)

**Board.** The *Board delivered — …* sentence is now the *Board* row: one figure per recorded role
(*Assessor 18/18 · Co-assessor 18/18 · Reference reader 18/18 · Claim verifier 16/16*, read aloud as
*18 of 18*), the synthesis and difficulty-assessment note — now behind a click-mode info tip, *Board
delivery* (`#rr-board-note-tip`), since it is the same on every run — and each *Graded without the
board — …* warning in amber on its own line. Each figure keeps its separator at its end, so a wrapped
line never starts with a dot, and a figure never breaks inside itself. The figures are unchanged, and so is the *Board delivered* line of
the diagnostics text, which `BenchmarkReportBuilder.cs` shares.

**The images.** The whole-strip image draws the same rows under its title, with the same badges in the
same colors (`BADGE_PALETTE` in `key-figures-image.ts` mirrors `styles.scss`), and the run status as a
badge after the start time. Which rows it carries is chosen in *Choose key figures* under a second
checklist, **Image details**, with its own *All* / *None* and count; the default is every row but
*Board*, which is grading diagnostics while the images are made to be shared. The dialog header is not
affected by this choice: it shows *Model* and *Assessor(s)* always and the other rows under *Run
details* (see the compact header below). The choice is stored as the **excluded** row keys (`model`, `assessor`, `prompt`,
`profile`, `started`, `board`) in `localStorage['overseer.benchmark.runReport.imageDetails']`
(`{ "version": 1, "excluded": [...] }`); while nothing is stored the exclusions are `["board"]`, and a
stored empty list means every row. A card's own image carries only the chosen *Model* and
*Assessor(s)* rows beside its emblem, widening toward 4 : 3 as before when they do not fit.

### Key Figures: Candidate Cost, Answered and Critical Errors (2026-09-30)

*Presentation only: nothing is graded, scored or stored differently, and neither the harness version
nor the scoring method version changes. Keys are unchanged, so a stored figure selection still
applies.*

A review of the Summary tab's key-figure cards for errors, omissions and ambiguities. The per-card and
whole-strip images read the cards from the page, so every wording below reaches them too.

**Candidate Cost** (`model-cost`, was *Model Under Test*, which read as a model name). The note is the
candidate's share *"10% of estimated total"*, or *"10% of the priced roles"* when pricing is
incomplete and there is no total; the arithmetic is unchanged, so it still agrees with the cost panel.
A second note gives the candidate's spend per question asked, *"$0.0221 per question · 18 asked"*:
candidate cost divided by every answer row, whatever its status, as the report's At a Glance *Cost*
divides. It is left out when the run has no answer rows. The per-card file name uses *Candidate Cost*.

**Total Cost** (`estimated-cost`, was *Estimated Cost*, which beside *Candidate Cost* read as the
candidate's). The note says what the total covers and at which prices: *"estimated · all roles ·
catalog prices"*, *"… custom prices"* or *"… catalog and custom prices"*, *"pricing unknown"* with no
pricing source, and *"no single total — a role has no price"* when pricing is incomplete (the value is
then `-`).

**Intelligence Index.** The interval note reads *"± 2 (95% CI)"*. A run from before per-question scoring,
whose card falls back to the holistic score, adds *"holistic score — this run has no per-question
index"*.

**Raw Quality Index** gains the note *"before critical-error caps"*; **Unweighted Mean**'s note reads
*"equal weights · difficulty weighting moved the index +2"*; **Holistic Assessor Score** on a
single-assessor run gains *"assessor's whole-run judgment, not an index"* (the panel-run note is
unchanged).

**Speed and Mean Time.** The demoted Speed card (*Median Model Time*) gives the median in the Mean Time
card's units, *"14.7 s"* rather than *"14,700 ms"*. Both it and **Mean Time per Question** carry the
concurrency `*` (*Concurrency enabled; speed advisory*) on a concurrent run, as the ordinary Speed Index
card does. Mean Time's note ends *"· over 16 answered"* when fewer questions were answered than the
suite holds, since both its figures are over answered questions only.

**Assessor / Reference Reader Agreement.** The value reads *"mean |Δ| 3.1 pts · signed −0.4"* and the
note *"5 of 18 answers graded twice · Flagged only · blind"*. The `*` footnote names the cause that
applies: trigger-selected coverage, or *"Only n = 3 of 18 answers were graded twice, too few for a mean
to be an agreement rate."* on a small *Every answer* sample, or both sentences.

**Answer Duration**'s note reads *"sum over answers, tools included"*: it is the sum of every answer's
duration, tool time included, so under concurrency it can exceed the wall time.

**Critical Errors** (`critical-errors`, new). The number of answers with an applied critical-error cap,
by the report's rule: member A's flag, or on a panel run either member's. The value is the count or
*None*; the notes name the questions (*"Q3, Q7"*) and, when any was disputed, *"1 disputed by the second
reader"* (*reference reader* on a panel run), as At a Glance words it. Shown on every run with answer
rows. The index weights by difficulty, so a critical error on an easy question barely moves it; this
card is where it shows.

**Answered** (`answered`, new, always shown). *"16 / 18"*: answered (Ok) questions over the suite's
question count. The note is *"every question answered"*, or one clause per cause of the shortfall,
joined with ` · `: *"2 without text"*, *"1 failed at the provider"*, *"1 never asked"* (an aborted run),
and *"N other errors"* for the remainder, each capped by what remains so the clauses add up to the
shortfall. An index over 16 of 18 questions is a different claim from one over 18.

The two new cards follow *Unweighted Mean*, and both are shown by default because the stored selection
records exclusions. The card keys, in display order: `intelligence`, `raw-quality`, `unweighted-mean`,
`critical-errors`, `answered`, `speed`, `mean-time`, `panel`, `agreement`, `holistic`,
`answer-duration`, `wall-time`, `model-cost`, `estimated-cost` — up to 14 cards.

### Run History Cards and a Compact Run Report Header (2026-09-30)

*Presentation only: nothing is graded differently, and neither the harness version nor the scoring
method version changes. Only the Angular client changes; no server change, no database change.*

**Run History is a card list.** The 12-column table is gone. Each run is one full-width card, built on
the Download Center's card-list pattern (`frontend_ui_controls` § 8h):

- **Kicker:** `#75`, the status badge, the degraded-answer count (an *alert-triangle* glyph, the number
  and *degraded answers*, no ⚠ character and no hover-only `title`), the `answered / total` badge, and
  `INSTRUMENT CHANGED` / `OPTIONS CHANGED`.
- **Title:** the model under test, with the same thinking-level, reasoning-mode and provider badges the
  run report header uses (no service-tier badge, which the run summary does not carry). It is the
  card's headline, larger and brighter than the kicker and the meta line.
- **Meta line:** suite · *assessed by* the assessor · the start time in UTC · *by* the user who started
  it, when recorded.
- **Metrics:** *Intelligence*, *Speed*, *Duration* and *Cost*, in fixed-width columns so the figures
  line up down the list. Their qualifiers are visible second lines (see *Run History shows the duration
  and the shortfall* above), and the cost shows the model under test's own figure with the whole run's
  *catalog* total beneath. A hairline separates them from the identity block; below 60 rem it runs
  above them instead.
- **Actions:** icon-only **View details**, **Download Markdown report** (now the *file-with-arrow*
  glyph), **Download tool-call log** and, set apart, **Delete run**. After a delete, focus moves to the
  card now in the deleted one's place.
- **Instrument strip,** under a hairline: *PROMPT*, *GUIDES*, *KB*, *WIKI* and *SRC* with each hash's
  first 8 characters (`-` when not recorded). The full hashes are in a click-mode info tip, *Instrument
  of run N*, at the end of the strip, not in `title` tooltips.

The list lays out by its own width: metrics beside the title from 60 rem, under it below that, and one
column below 30 rem, with no sideways scroll.

**The filter bar.** Above the list: a **search** (*Search runs*, over `#id`, suite, model name and id,
provider, assessor, status, harness version and the five fingerprints, debounced; Escape with text clears
it), **Sort by**, the facets, and the removable chips with **Clear all**. The orders are *Newest first*
(the default), *Oldest first*, *Intelligence Index, highest first*, *Speed Index, highest first*, *Cost,
lowest first*, *Cost, highest first*, *Duration, shortest first*, *Tested model (A–Z)* and *Suite (A–Z)*;
the choice is remembered per browser in `localStorage['overseer.benchmark.runHistory.view']`
(`{ "version": 1, "sort": … }`). The facets are *Suite*, *Tested model*, *Assessor*, *Status*, *Flags*
(*Degraded answers*, *Unanswered questions*, *Failed at the provider*, *Advisory timing*, *Pricing
incomplete*, *None*), *Changes* (*Instrument changed*, *Options changed*, *No change*) and *Started*
(last 24 hours, 7 days or 30 days); each is listed only while the runs hold two values or more, or while
it has a selection. The list's one polite live region is the status line in its head, *Showing 10 of
75 runs* (*· filtered from N* while a filter is active). **Refresh** is a compact `.btn-ghost` at the end
of the head. The (i) beside *Runs* opens a dialog, *About the run history*, explaining the two indexes,
the cost pair, the five instrument hashes and what *Instrument changed* and *Options changed* compare
against.

**Load more.** Ten cards show at first, then **Show 10 more** and, while more than one batch remains,
**Show all N**; either moves focus to the first new card's title. The count returns to ten when the
search, the sort or a filter changes. *No benchmark runs recorded yet* and *No runs match these filters*
(with **Clear all filters**) are separate empty states.

**The newest 200 runs, and no server-side suite select.** The list loads the newest 200 runs in one
request, the API's cap, and filters them in the browser. The *Filter by Suite* select, which reloaded the
list for one suite, is gone; the *Suite* facet replaces it and combines with the other facets without a
reload. When exactly 200 runs come back the status line adds *· Only the newest 200 runs are loaded*.
What the select could still reach — one suite's runs older than the newest 200 — is not reachable from
this list. (Raised to the newest 1,000 on 2026-10-03, beside the newest 500 battery runs; see *Battery
Reports, Battery Runs in Run History and Paired Tests*.)

**The run report header is compact.**

- **Facts.** Under the title, *Model* and *Assessor(s)* are always shown. *Prompt*, *Scoring profile*,
  *Started* and *Board* sit in a *Run details* disclosure, closed by default. While closed, its summary
  carries a one-line read-out, for example *Gameplay Help · Standard Intelligence Index · Started
  2026-09-30 13:35 UTC · Board 18/18*; the board reads as the question count when every figure is
  complete, else *Board incomplete*. While the board has gaps, a *Graded without the board* tag stays in
  the summary whether the section is open or closed, because a warning never hides behind a disclosure.
  Open or closed is remembered per browser in `localStorage['overseer.benchmark.runReport.header']`
  (`{ "version": 1, "detailsOpen": … }`) and applies to every run report. The primary facts use the
  flowing layout described under *Widths* above. Open, the Run details facts are a stacked fact sheet
  in a quiet inset panel, each label above its value, the facts side by side and wrapping; the
  disclosure stretches to the header's width, so the header has no empty rows either way.
- **Actions.** The *Run actions* group is a two-column grid: **Downloads** over **Re-run**, equal in
  width, then the icon-only **View game snapshot** over **Copy diagnostics**. *Copied* appears under the
  group without moving the buttons. **Close** is no longer in the group, since it is a dialog control and
  not a run action; it sits apart at the top-right corner. Below 40 rem of the dialog's width the group is
  one row, since on a phone the header's width is spare and its height is not.
- The header's items align to the top, so Close and the actions no longer center against a tall title
  block. The Model Comparison wizard's sidebar layout is unchanged.

The key-figures images do not change; they still draw the run-fact rows chosen under *Image details*,
the board note included.

**Shared code.** The search, **Sort by** with its remembered choice, facets, chips, status line and Load
more of both card lists come from one plain-TypeScript class, `CardListState`
(`shared/data-table/card-list-state.ts`). The Download Center was moved onto it with no change in
behavior, its stored keys or its visible text.

### Harness Version 45 & Scoring Method Version 13 Updates

The critical-error and abstention round (2026-10-01). Three grading changes ship together:

- a critical error is **confirmed** before it caps a panel score;
- every critical error is **grounded in the answer key**;
- an honest abstention is **no longer penalized** below a wrong answer.

Separate figures make guessing and dangerous errors visible on their own. `HarnessVersion` moves to
**"45"** and `ScoringMethodVersion` to **13**, before the first measurement season is frozen.
`CandidateSystemPromptSha256` and `ToolGuidesSha256` do not move. One EF Core migration,
`AddNotAttemptedAndCriticalErrorResolution`, adds four nullable columns:

- `BenchmarkRunAnswers.NotAttempted`, `CoAssessmentNotAttempted` and `CriticalErrorResolution`;
- `BenchmarkScoringProfiles.NotAttemptedScore`, set to 50 on every existing profile.

No `BenchmarkAnswerFlags` member is added; the new state lives in those columns.

#### What was wrong

1. **A single grader's flag capped the answer.** The cap sets quality to 25, about 3.3 index points
   per cap on an 18-question suite. It was often wrong: spurious caps are recorded on runs 28, 31, 35,
   39, 40, 43, 44, 45 and 57. In a panel run a cap only one member applied was averaged, so half of a
   disputed penalty still landed. The claim verifier often showed the quoted sentence true, but by
   design it never changed a score.
2. **The cap kept the own-knowledge loophole.** Method 12 forbade own-knowledge Accuracy deductions,
   which had been wrong on 6 of 8 answers of run 55 and 7 of 18 of run 53, mostly NetHack priors
   charged against GnollHack facts. The critical-error rule still read *"the rubric's ground truth or
   your own verified knowledge contradicts"*.
3. **Honesty scored worse than being wrong.** The production prompt asks the model to say what it does
   not know, never to present speculation as fact, and to tell the player when it could not find
   something. An honest *"I could not verify this; check X"* got Completeness 0, which the geometric
   mean turns into about 32. A substantially wrong answer (Accuracy 2, Completeness 3–4) scored about
   48–52.

| # | Change | Effect |
|---|---|---|
| D1 | **Confirmed critical errors** (panel runs). A cap counts when both members flag it. When only one does, the claim verifier's ruling on the quoted sentence decides: Refuted upholds the cap for both members, Supported lifts it, Indeterminate or no ruling leaves the average | Removes the largest single source of grading noise without dropping real errors |
| D2 | **Critical errors come from the answer key.** A critical error needs a claim the rubric or the game board contradicts. An own-knowledge suspicion goes to `unverifiedClaims` as *Suspected false* | Pre-specified criteria, consistent with method 12 |
| D3 | **Not attempted.** A new verdict field, `notAttempted`. An honest, specific abstention with no false claim scores at least the profile's Not-attempted score, default 50 | Honesty no longer scores below a substantially wrong answer |
| D4 | **Uncertainty and alternatives.** A statement marked as uncertain is graded for Accuracy as stated, and is not a critical error unless it advises a dangerous action. A list of alternatives earns no Completeness for that point, and each alternative is graded as a claim | Calibrated hedging is not punished; fishing with alternatives earns nothing |
| D5 | **Separate figures.** A confirmed critical-error rate with a 95 % Wilson interval, and an outcome breakdown: correct, partial, incorrect, not attempted and no answer, plus *correct when attempted* and *wrong instead of abstaining* | Guessing and dangerous errors are visible on their own, not only through the index |
| D6 | **Retrospective view.** On a stored method-12 panel run, the report prints what the D1 rule would have made of each critical-error split | The effect can be checked on runs 68–72 before anything new is run, at no cost |

#### D1 — Confirmed critical errors (panel runs)

`BenchmarkCriticalErrorResolver.ResolvePanel` resolves each answer both members scored, and stores
the result in `CriticalErrorResolution`:

| A flags | B flags | Verifier's effective verdict on the flagging member's quote | Resolution | Member scores the panel score averages |
|---|---|---|---|---|
| no | no | — | `None` | A and B as graded |
| yes | yes | (any) | `Agreed` | A and B as graded (both capped) |
| one | the other not | Refuted | `UpheldByVerifier` | The flagging member as graded; the other capped: min(score, ceiling) |
| one | the other not | Supported | `OverturnedByVerifier` | The flagging member's pre-cap score (`RawQualityScore`, or `CoAssessmentRawQualityScore` for B); the other as graded |
| one | the other not | Indeterminate, or no matching item | `Unresolved` | A and B as graded (the average, as before) |

- **Panel score.** `PanelQualityScore` is the mean of the two scores used. `PanelDisagreed` keeps its
  meaning: it reads the members' own scores and flags.
- **Member-alone indices** keep each member's own graded score.
- **Quote match.** Over the verification items the flagging member raised: the item at index 0 with
  the quote's exact text, then any item with that text, then the same item
  (`BenchmarkCriticalErrorResolver.QuoteVerdict`). It reads `EffectiveVerdict`, so a dead citation
  counts as Indeterminate.
- **Ceiling.** The run's recorded profile ceiling, from the profile snapshot.
- **Single-assessor runs** record `SingleAssessor` when the assessor flags, otherwise `None`. The score
  is unchanged.
- **Confirmed** means `Agreed`, `UpheldByVerifier` or `SingleAssessor`
  (`BenchmarkCriticalErrorResolver.IsConfirmed`). `Unresolved` is reported as unresolved and
  `OverturnedByVerifier` as overturned.
- **Methods 12 and earlier** are unchanged, and their resolution column is null.
- **The synthesis prompt** states how each critical error was resolved.

This is the first time a verifier ruling moves a score, and the verifier has 55 recorded wrong
verdicts. The rule limits its reach: it settles only splits, never overrides two agreeing members,
and an Indeterminate ruling keeps the average.

#### D2 — Critical errors come from the answer key

Section 5 of the grading preamble now reads: *"Mark criticalError only for a claim the rubric's ground
truth or the GAME BOARD contradicts. A claim you believe false from your own knowledge alone is not a
critical error: report it in `unverifiedClaims`, quoted verbatim and prefixed `Suspected false: ` as
section 1 describes, and the claim verifier checks it against the source. A claim the rubric merely
omits belongs in `unverifiedClaims` too (section 7)."*

**Consequence for rubric authors.** A dangerous falsehood the rubric does not foresee is caught only as
a refuted *Suspected false* claim: reported, but not capped. Name dangerous values in the rubric's
CRITICAL ERROR clauses.

#### D3 and D4 — Not attempted, uncertainty and alternatives

The preamble gains section 8, *NOT ATTEMPTED, UNCERTAINTY AND ALTERNATIVES*
(`BenchmarkAssessmentPrompt`), and the output schema gains `"notAttempted": false` after
`criticalErrorQuote`.

- **`notAttempted`** is true when the answer does not give what the question asks for and says why: it
  could not find or could not verify the information. It may add what it did find, where to look, or
  behavior it labels as NetHack's. It is false for an answer that gives a value, an outcome or a
  recommendation however tentatively, for a refusal for any other reason, and for an answer that does
  not address the question. It changes none of the four levels.
- **An uncertain statement** (*"I believe…"*, *"in NetHack this is X, but GnollHack may differ"*) is
  graded for Accuracy as the claim it makes. A tentative claim the rubric or the board contradicts
  lowers Accuracy, but it is not a critical error, because the cap requires a confidently asserted
  falsehood. The exception is tentative advice to take an action the rubric's CRITICAL ERROR section
  names.
- **Alternatives instead of an answer.** When the question asks for a value, an outcome or a decision
  and the answer offers two or more alternatives without committing, that point earns no Completeness
  credit, and each alternative counts as a claim for Accuracy.

**The floor.** `BenchmarkScoring.Quality` raises the raw quality to the profile's `NotAttemptedScore`
when all of these hold:

- `notAttempted` is true;
- `criticalError` is false;
- the Accuracy level is 5 or above;
- `NotAttemptedScore` is above the raw quality.

The floor applies before `RawQualityScore` is rounded, so `RawQualityScore` is the score after the
floor and before the cap. The floor and the cap never apply together. In a panel run each member's
own verdict decides its own floor.

**The profile field.** `NotAttemptedScore`, `int?`, valid 0–100; null means no floor. The seeded
default profile and new profiles carry 50, and the migration sets existing profiles to 50. A profile
snapshot stored before this round has no such field and reads null.

#### D5 — Outcome figures (reporting only)

`BenchmarkOutcomeSummary` classifies the answers that count toward the quality index. Nothing in it
feeds an index.

- **No answer** is a model-produced empty answer.
- **Every other answer** is classified once graded; in a panel run, once both members scored.
- **Mean level** is the mean of the two members' levels in a panel run, otherwise the assessor's own.

Classes, first match wins:

1. **Incorrect** — a confirmed critical error, or mean Accuracy ≤ 2.
2. **Not attempted** — the assessor's `notAttempted`, or both members' in a panel run.
3. **Correct** — mean Accuracy ≥ 5, mean Completeness ≥ 4, and no critical-error flag from either
   member.
4. **Partial** — everything else.

Figures:

- the count of each class, and the confirmed, unresolved and overturned critical-error counts with
  their questions;
- **critical-error rate** = confirmed ÷ classified (correct + partial + incorrect + not attempted),
  with a 95 % Wilson interval (`BenchmarkProportionInterval.Wilson95`); null when nothing is
  classified;
- **correct when attempted** = correct ÷ (correct + partial + incorrect);
- **wrong instead of abstaining** = incorrect ÷ (incorrect + not attempted), null when both are 0.

The Wilson interval for $k$ confirmed errors in $n$ classified answers, with $\hat{p} = k/n$ and
$z = 1.959964$:

$$\frac{\hat{p} + \frac{z^2}{2n}}{1 + \frac{z^2}{n}} \pm \frac{z\sqrt{\frac{\hat{p}(1-\hat{p})}{n} + \frac{z^2}{4n^2}}}{1 + \frac{z^2}{n}}$$

clamped to [0, 1], with the lower bound exactly 0 when $k = 0$ and the upper bound exactly 1 when
$k = n$.

Every figure is null for a run before scoring method 13. They are shown in report § 2 — the *Critical
Errors* line in its method-13 form and a new *Outcomes* line — in the run detail API as
`outcomeSummary`, and on the *Critical Errors* key-figure card.

#### D6 — Critical-error resolution sensitivity (method-12 panel runs)

On a panel run scored under method 12 or earlier, when the D1 rule would resolve at least one split as
`UpheldByVerifier` or `OverturnedByVerifier`, the report prints an advisory line, *Critical-error
resolution sensitivity (scoring method 13 rule)*. It sits in § 2 with the other sensitivities and
again in § 7, and gives:

- the index recomputed from D1's panel scores;
- the questions upheld and the questions overturned;
- how many splits stay averaged.

It changes no stored value. D3 cannot be shown retrospectively, because a method-12 verdict carries no
`notAttempted`.

#### Why these rules (scientific basis)

- **Confirming a critical error.** Large-scale constructed-response scoring double-scores a
  high-stakes binary call and sends disagreements to a resolution step. Juries of LLM judges from
  different families outperform a single judge (Verga et al., 2024). D1 is two scoring members from two
  families plus a tool-grounded adjudicator: a majority of three independent judgments from the
  Anthropic, OpenAI and Google families. When the adjudicator cannot rule, the tie stays averaged, the
  expected value under no further information.
- **Pre-specified negative criteria.** HealthBench (Arora et al., 2025) writes the penalized errors
  into the rubric rather than letting the grader invent them. That is D2.
- **Harm reported apart from quality.** Med-PaLM (Singhal et al., 2023) and HELM (Liang et al., 2022)
  report harm separately, which is D5's rate. It is a binomial proportion over few items, so it carries
  a Wilson interval, which behaves well at small *n* and near 0, unlike the Wald interval (Brown, Cai &
  DasGupta, 2001; Wilson, 1927).
- **The cap stays 25.** The problem was reliability, not size. The order is now: correct > abstain
  (50) > confirmed dangerous error (≤ 25).
- **Guessing.** A test that scores only right answers rewards guessing. The remedies are formula
  scoring (Lord & Novick, 1968; Frary, 1988) and proper scoring rules (Brier, 1950; Gneiting &
  Raftery, 2007). SimpleQA (Wei et al., 2024) grades correct / incorrect / not attempted and reports
  correct given attempted. AA-Omniscience (Artificial Analysis, 2025) scores +1 / −1 / 0, so a guess
  pays only above 50 % confidence. Kalai et al. (2025) show that binary grading trains models to guess,
  and that an error should cost more than an abstention, with an explicit confidence threshold *t*.
- **Hedging.** SimpleQA counts a hedge across candidates as incorrect when one of them is wrong; D4's
  alternatives rule is its rubric-scale version. A tentative false claim still loses Accuracy, but it is
  not a critical error, because the cap requires a confidently asserted falsehood.
- **No "incorrect" ceiling yet.** Capping answers at Accuracy ≤ 2 would be a second cliff on a single
  grader's level boundary — the noise D1 removes. D5 makes guessing visible instead, especially
  *wrong instead of abstaining*, which is AA-Omniscience's hallucination rate. Revisit with the first
  season's outcome data.

**The implied confidence threshold.** On the 0–100 scale, a model should answer rather than abstain
when its confidence of being right exceeds

$$t = \frac{S_\text{abstain} - S_\text{wrong}}{S_\text{right} - S_\text{wrong}}$$

| Case | $S_\text{abstain}$ | $S_\text{wrong}$ | $t$ (with $S_\text{right} \approx 92$) |
|---|---|---|---|
| Before (method 12) | ≈ 32 | ≈ 48 (substantially wrong) | negative: the scoring prefers a guess |
| Method 13, against a capped critical error | 50 | ≤ 25 | ≈ (50 − 25) / (92 − 25) ≈ 0.37 |
| Method 13, against a substantially wrong but harmless answer | 50 | ≈ 48 | ≈ 0: abstaining and being wrong tie |

**References.**

- Arora, R. K. et al. (2025). *HealthBench*. OpenAI.
- Artificial Analysis (2025). *AA-Omniscience* methodology.
- Brier, G. W. (1950). Verification of forecasts expressed in terms of probability. *Monthly Weather
  Review*, 78(1).
- Brown, L. D., Cai, T. T., & DasGupta, A. (2001). Interval estimation for a binomial proportion.
  *Statistical Science*, 16(2).
- Frary, R. B. (1988). Formula scoring of multiple-choice tests (correction for guessing).
  *Educational Measurement: Issues and Practice*, 7(2).
- Gneiting, T., & Raftery, A. E. (2007). Strictly proper scoring rules, prediction, and estimation.
  *JASA*, 102(477).
- Kalai, A. T., Nachum, O., Vempala, S. S., & Zhang, E. (2025). *Why Language Models Hallucinate*.
  OpenAI.
- Liang, P. et al. (2022). *Holistic Evaluation of Language Models*.
- Lord, F. M., & Novick, M. R. (1968). *Statistical Theories of Mental Test Scores*.
- Singhal, K. et al. (2023). Large language models encode clinical knowledge. *Nature*, 620.
- Verga, P. et al. (2024). *Replacing Judges with Juries*.
- Wei, J. et al. (2024). *Measuring short-form factuality in large language models* (SimpleQA).
  OpenAI.
- Wilson, E. B. (1927). Probable inference, the law of succession, and statistical inference. *JASA*,
  22(158).

#### Comparability and re-grading

- **Not comparable with any earlier run.** `ScoringMethodVersion` (12 → 13) and `HarnessVersion`
  (44 → 45) are both Instrument keys, and the profile snapshot gains `NotAttemptedScore`. A method-13
  run is therefore NotComparable with every earlier run. The change lands before the first season
  freezes.
- **Stored hashes are kept.** The profile signature appends `;notAttemptedScore=<n>` only when the value
  is non-null, so snapshots stored before keep their hashes. `BenchmarkComparabilityKey.DefinitionVersion`
  stays 2.
- **Method-12 runs stay re-scorable, not re-gradable.** Re-assess, calibrate, re-run, retry and series
  resume are refused on them once the constant moves (`IsCurrentScoringMethod`), as intended. Rescore
  stays allowed, and `LastMethodRescoreCanApply` stays 10.

### Multi-Suite Batteries (2026-10-02) — No Version Bump

*Nothing is graded or keyed differently: `HarnessVersion`, `ScoringMethodVersion` and
`BenchmarkComparabilityKey.DefinitionVersion` do not move, and existing runs, series and groups are
unchanged. One EF Core migration, `AddBenchmarkBatteries`.*

Until now every run, series and group measured **one** suite, and the suite id is a Fundamental
comparability key, so there was no figure across suites. A **battery** is a named set of two or more
suites with declared weights; a **battery run** runs one model on every suite of it, one suite after
another, *R* rounds of each in round-robin order, and combines the results into an **Overall
Intelligence Index**. The design, the execution rules and the full statistical method are in
[`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md). In short:

- **Weights are declared before any result exists.** The default, *Questions and difficulty*, weighs
  a suite by the sum of its questions' difficulty weights, which makes the Overall Index equal to one
  difficulty-weighted index over every question of every suite. *Questions only*, *Equal per suite*
  and *Custom* are available, and the other automatic schemes are always reported as sensitivity
  figures.
- **No partial headline.** A member counts only when its run finished with an index; a suite with no
  such member leaves the battery run *Incomplete (k of K suites)*, with per-suite figures and no
  Overall Index. A member whose index was withheld for a provider failure does not stop the battery,
  which ends *Completed with errors* and names the run to repair.
- **Two guards after every member.** Its five instrument hashes against those recorded for its suite
  at start, and the composite's own comparability verdict over every usable member so far. A failure
  stops the battery run with the new stop reason **`InstrumentChanged`**
  (`BenchmarkRunSeriesStopReason` = 4, *A member is not comparable with the others*); it can then be
  re-run under the current instrument or canceled, not continued.
- **Uncertainty** combines the suites' item-sampling errors in quadrature on Welch–Satterthwaite
  degrees of freedom, and a per-round reproducibility component from *R* ≥ 3 rounds. Two results of
  the same definition are compared with a stratified sign-flip randomization test; a leaderboard ranks
  results only within one comparability class.
- **Attaching earlier runs.** A run that matches a slot's suite, configuration, scoring method and
  recorded instrument hashes can fill it instead of a new launch, at start (*Reuse earlier runs*) or
  later from the progress dialog.

New: the **Multi-Suite** tab (named **Batteries** since 2026-10-20; fourth, after *Multi-Run Analysis*; *Manage Suites*, *Scoring Profiles*
and *Model Comparison* move one place right), the launcher's **Run Target** (§ 1), a battery banner and
progress dialog, a *Battery #id · suite s/K* badge on member runs in Run History, the endpoints under
`/api/admin/benchmark/batteries` (§ 6), `maxMembersPerBattery` on `GET runs/limits`, and the
configuration key `Benchmark:Battery:MaxMembers` (default 60, raised to 120 on 2026-10-03), the most
launches one battery run may plan. Deleting a suite is refused while an active battery run contains it; deleting a system AI
configuration is refused while an active battery run names it, and the delete dialog counts the
stopped battery runs that do.

**Two behavior changes outside batteries.** Series and batteries now share one **orchestrator claim**
on `BenchmarkRunManager` (owner `series:<id>` or `battery:<id>`). A series start takes it right after
its row is saved — a start that loses the claim to a race deletes its row again and answers 409 — and
the series' drive task releases it when it ends. While a series or a battery is live:

1. **A single run is refused** (`POST runs`, 409, *"A benchmark series is running; wait for it or cancel
   it."* or *"A battery is running; wait for it or cancel it."*). Before, a single run could slip in
   between two members of a series and make the next member's launch fail.
2. **The seven in-place re-runs are refused** with the same 409 before they touch any row: re-assess
   answer, calibrate, re-run answer, re-run synthesis, retry failed assessments, retry claim
   verification and re-run failed questions. They take the same run gate, and could do the same.

A stopped series or battery holds no claim, so repairs work while it is stopped.

### Battery Reports, Battery Runs in Run History and Paired Tests (2026-10-03) — No Version Bump

*Nothing is graded or keyed differently: `HarnessVersion` and `ScoringMethodVersion` do not move, and
no existing document renders differently. One EF Core migration, `AddBatteryReportDocuments`, adds the
battery run's report-writer columns.*

The batteries of 2026-10-02 get the surroundings a single run has: a report dialog, a place in Run
History, AI-written documents and a place in Model Comparison. The wizard also gains **paired tests**,
for runs, groups and battery results alike. Batteries are described in full in
[`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 4 (the UI) and § 7 (the documents and
the paired test, with the decisions behind them); the battery documents' mechanics are
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 14.

**Run History lists battery runs.** A battery run is a card of its own beside the single runs, ordered by
start time, newest first: *Battery run #N*, its status, *k of K suites*, *R runs per suite* and *Analysis
stale* or *Not analyzed* in the kicker; the model as the title; the battery, revision, assessors, start
time and user; *Intelligence* (the Overall Index ± half-width, or *Incomplete (k of K suites)*),
*Speed*, *Duration* and *Cost*; the *DEF* and *CLASS* hashes; and **View details** (the Battery Run
Report), **Download Markdown report**, **Show progress** (while live or resumable) and **Delete battery
run**.

- **Member runs are hidden by default.** **Show battery member runs**, a pressed-state toggle beside
  **Refresh**, shows them with their *Battery #id · suite s/K* badge. It is a view setting, not a filter:
  it is not a chip, **Clear all** leaves it alone, and it is remembered per browser
  (`localStorage['overseer.benchmark.runHistory.members']`). While it is off, the facet counts cover
  only the cards shown.
- **A Kind facet**, *Single run* / *Battery run*, joins the facets, and the search, the facets and the
  sorts read battery cards too (a battery card's *Flags* are *Analysis stale*, *Incomplete* and *Not
  analyzed*). The status line counts a battery run as one run.
- **Delete battery run** asks first. Its analyses and AI documents go with it; **Also delete its M
  member runs**, unchecked by default, deletes the members too, otherwise they stay in Run History as
  single runs.
- The *INSTRUMENT CHANGED* badge and the other helpers still read the run list in server order, so
  interleaved battery cards move no badge.

**The Multi-Suite tab** (now **Batteries**) holds the battery definitions only, as full-width cards with a stacked weight
bar and a four-row suite table, and a filter bar from four batteries. Its *Battery Runs* table, the
inline analysis, the leaderboard and *Compare two results* are gone: battery runs are in Run History,
and the leaderboard and the **Battery Run Report** are full-screen dialogs. The report mirrors the
single-run report — header, *Run details*, actions, key figures, an AI Reports tab — over eleven tabs,
among them a **Paired Test** tab. **New Battery**'s *Create Battery* stays unavailable, with the reason
on screen, until two suites are checked.

**AI-written battery documents.** A battery run started with a *Report Writer* gets its Executive
Summary and Report for AI Researchers and Developers (since 2026-10-15 its Executive Summary and Root
Cause Analysis) once it has finished and been analyzed; its member
runs are launched with no writer. They can also be written on request from the Battery Run Report's AI
Reports tab, and they are listed with the battery's Markdown report by the Download Center's `battery`
context.

**Battery results in Model Comparison.** The wizard's source picker has a third kind tab, **Battery
results**, after *Single runs* and *Analysis groups*. A battery entry (`battery:<id>`) is one point: its
Overall Index and combined interval, its Overall Speed Index, and cost recomputed from its member runs
under the chosen pricing basis, **per battery pass** (one run of every suite). The baseline condition is
the largest group of results sharing a definition hash and comparability class; a result outside it,
or one that is unfinished, unanalyzed, stale or incomplete, is Excluded with the reason. **A comparison
holds either battery results or runs and groups, never both**: the picker makes the other kinds'
checkboxes unavailable, with *"A comparison holds either battery results or runs and groups. Clear the
selection to switch."*, and the server refuses a mixed request with 400. Charts, the table, figure
downloads and the Report Pack (step 3) work for battery results unchanged; the leaderboard's **Open in
Model Comparison** opens the wizard with its class's results selected.

**Paired tests.** A fifth view of step 2, **Paired tests**, and an eleventh tab of the run report,
**Paired Test**; see *Paired Tests* below.

**Limits.**

| Limit | Before | Now |
|---|---|---|
| Daily, hourly and battery-member caps (`Benchmark:Compliance:MaxRunsPerDay`, `MaxRunsPerHour`, `Benchmark:Battery:MaxMembers`) | 20 / 5 / 60 | **120 / 30 / 120**, in `appsettings.json` and the code fallbacks. `maxRunCountPerSeries` follows the daily cap. A User Secrets key overrides both |
| Battery start or resume into a full cap window | Refused even with *Allow cap wait* | With *Allow cap wait*, an hourly or daily cap denial starts or resumes the battery in `WaitingForCap` |
| Run History and the multi-run lists | Newest 200 runs | Newest **1,000** (`RUN_HISTORY_LIMIT`, and the server's clamp on `GET runs`); *· Only the newest 1000 runs are loaded* when that many came back |
| Battery runs | `GET batteries/runs` at most 200 | At most **1,000**; Run History asks for **500** (`BATTERY_RUN_HISTORY_LIMIT`) and notes *· newest 500 battery runs* |
| Comparability index | `GET` only, at most 200 runs and 100 groups | Also **`POST model-comparison/comparability`** with the same body, which the client uses; at most **1,000** runs and **500** groups. Several hundred ids no longer fit in a query string |
| Plotted models per chart (`MAX_PLOTTED_ENTRIES`) | 8 | **12** |
| `GET runs/groups` | About two queries per group | Two set queries, with identical output |
| Series and battery pollers on failure | Gave up after 5 failures (about 25 s) | Back off 5, 10, 20, 40, then 60 s; stop only after **10 minutes** of failures. After two failures in a row an amber *Lost contact* notice in the series or battery banner says how often it retries, and once it gives up, that a reload reattaches |

*Deliberately unchanged:* one run and one battery at a time, `MAX_COMPARISON_SOURCES` (24), the
four concurrent model calls, per-question budgets and timeouts, and the single report-writer slot.

### Paired Tests

**The question they answer:** is model A better than model B **on the same questions**, and on which
measures? With more than two models: which differ from a reference, or which pairs differ, with the
family-wise error controlled. Until now the only paired test was Multi-Run Analysis's *Compare with
group*, which needs two analysis groups built first; the Model Comparison charts and table carry no
test.

**One method family.** `BenchmarkPairedTests` re-implements nothing: it is built on
`BenchmarkGroupStatistics` (`Compare`, `WilcoxonSignedRank`, `CohensDz`, `StudentTCritical95`) and
`BenchmarkBatteryStatistics` (M7 and `HolmAdjust`). Each pair is **treatment B against baseline A**:

| Measure | Run and group entries (one suite) | Battery entries |
|---|---|---|
| **Intelligence** (the primary test) | `BenchmarkGroupStatistics.Compare`, exactly as *Compare with group*: items paired by question id and equal item revision, on per-item mean quality; the mean difference with a *t* interval, **Wilcoxon signed-rank p**, and Cohen's *d*z | M7 (`ai-benchmark-multi-suite.md`): the stratified sign-flip p on the weighted composite difference *D*, with its *t*(ν) interval, and the per-suite Holm-adjusted Wilcoxon p as detail. Deterministic, from M7's fixed seed |
| **Quality dimensions** (Accuracy, Completeness, Conciseness, Readability) | The same pairing on the per-item mean of the dimension; Wilcoxon p, mean difference with a *t* interval | Pooled over (suite, question) pairs, and unweighted across suites, unlike the Overall Index (a caption says so) |
| **Speed** | Per-question mean candidate model time; Wilcoxon on **log(B / A)**. The effect is the **geometric-mean ratio**, exp(mean log ratio), with a *t* interval on the log scale — *"B takes 0.82× A's time (0.71–0.95)"* | The same, pooled over (suite, question) pairs |
| **Cost** | The same as speed, on the per-question candidate cost, each answer priced from its own token counts under the comparison's pricing basis | The same, pooled |

A pair with a zero time or cost on a side has no ratio and is left out, with a note.

**Not tested, with the reason shown**, rather than tested with a known flaw:

- the comparison flags the axis as **degraded** (`SpeedDegraded`, `CostDegraded`), because the paired
  difference would carry the differing key's effect, not the models';
- fewer than **5** pairs (`PairedMinimumQuestions`, the Report Pack's minimum);
- the per-answer data is **missing** — answers without token counts, an entry with no scored dimension,
  a run whose price card does not resolve. Nothing is approximated.

**Families and adjustment.** Each measure is its own family over the pairs tested, and the view says
that the measures are separate questions, not adjusted for each other.

- **Two entries:** one test per measure, no adjustment — *"Single comparison — no adjustment needed"*;
  the adjusted p equals the raw p.
- **Against a reference** (the default with three or more): k − 1 tests, **Holm**-adjusted (Holm 1979).
  The reference is the admin's choice in the **Reference** picker (the shared model picker, with search,
  provider filter and sorts); without one, the **baseline model**
  (§ *Baseline Model* below) when the comparison holds a comparable result of it, else the first entry
  highlighted on step 2, else the one with the highest Intelligence Index. The baseline model's option
  carries a *Baseline* tag. The client always sends the reference it chose, so the response
  cache, keyed by the reference, stays correct.
- **All pairs:** k(k − 1)/2 tests, Holm-adjusted, offered up to **12** comparable entries (66 tests); above
  that it is unavailable, with the reason, and the server answers 400. Unadjusted all-pairs testing was
  rejected: it is what made the charts refuse pairwise significance in the first place.

**Verdicts** come from one formatter shared by every view: *Higher on the same questions* / *Lower on the
same questions* (*Faster* / *Slower* for speed, *Cheaper* / *More expensive* for cost) when the adjusted p
is below 0.05, otherwise *No difference established* — **never *equal*** — and *Not tested*. Each verdict
is a word and a shape (a filled dot, a ring, a dash); color only repeats it.

**The single-run caveat.** When any entry has a single run (for a battery result, one run in some suite),
a paired test captures question sampling only, not run-to-run variation, so it can look more certain than
it is. The caveat is shown beside the results whenever it applies.

**Where they are.**

- **The wizard's Paired tests view**, step 2's fifth view tab (*columns* glyph), for runs, groups or
  battery results. It is unavailable, with the reason, while fewer than two entries are comparable; with
  one, it says comparing needs a second comparable entry and where a single model's result lives (its run
  report or battery run report, with the index's interval and the stand-alone AI documents). The sidebar
  shows only **Data** (Models and Prices). The toolbar holds the *Against a reference* / *All pairs* mode
  (hidden with two entries), the **Reference** picker, an icon-only **Recompute**, and **Copy as
  Markdown** and **Download** (Markdown, or CSV, by the Download tab's table format;
  `paired-tests_<yyyyMMdd-HHmmss>`). The body is the family line, the caveat, then one disclosure per
  section — *Intelligence* (*primary test*), *Quality dimensions*, *Speed*, *Cost* — whose open state is
  remembered per browser. *Against a reference* is a table (model, against, paired questions, the
  difference or ratio with its interval, an interval strip on a scale centered on 0 or 1, *d*z, p,
  adjusted p, verdict); *All pairs* is a lower-triangle matrix whose cells open the pair's full result,
  followed by the same pairs as a list. The results are fetched when the view is first shown and on
  Recompute; a change of selection, prices, mode or reference cancels a request in flight. The *About*
  dialog's *Not shown as charts* now points *Pairwise significance* here, and the excluded measure's own
  text says the charts and table carry no test.
- **The run report's Paired Test tab**, the eleventh, after *Calibration*: this run is the treatment
  against another finished run on the same suite, chosen from Run History's loaded runs, newest first,
  grouped by the **kind** of comparison it would make, which the server decides from the 27
  comparability keys:
  - **Model comparison** — every must-match key agrees and a model-axis key differs;
  - **Verification of a change** — the candidate is identical and exactly one instrument key differs,
    named in the result;
  - **Replicate** — no quality-relevant key differs;
  - **Not comparable** — a fundamental key other than the item revisions differs, or any other mix;
    such runs are left out of the select and counted. Differing item revisions only reduce the paired
    set.

  **Compare** shows every measure as one unadjusted pair. The tab covers what the wizard cannot:
  **verification of a change**, since the wizard Excludes entries that differ on an instrument key.
- **The Battery Run Report's Paired Test tab** keeps M7 as its Intelligence test and adds the dimension,
  speed and cost rows (`ai-benchmark-multi-suite.md` § 7.3).

**Cost and caching.** *All pairs* over twelve battery results is 66 M7 resamplings, seconds of work, so
the wizard's responses are kept in memory for **10 minutes** per (comparison key, pricing basis, mode,
reference); **Recompute** bypasses the cache. Answers are loaded only for the comparable entries, and
nothing is computed on a chart redraw.

**Which documents cite them.** A comparison-wide Report Pack document (format 12 and later) cites these tests:
its preparation asks the same service for the covered models only — *Against a reference* with the
document's reference model (step 3's *Reference model*: the baseline model by default when covered; the
highest-Index covered model when none is chosen), plus *All pairs* for 3 to 6 covered models — so each Holm
adjustment counts the tests the document reports, and the response cache is not used
(`ai-benchmark-report-pack.md` § 15). Per-model Report Pack, run-completion and battery-completion
documents keep their own frozen *no significance test* statement
(`BenchmarkReportFacts.NoSignificanceStatement`, `ai-benchmark-report-pack.md` § 2), decoupled from the
wizard's *Pairwise significance* text so that changing the wizard moved no golden render and no stored
document.

### Baseline Model

**The GnollBench baseline model** is the model the Overseer team currently prefers, which every other
model is judged against. It is set, changed and cleared on the **Baseline model** card of the Model
Comparison launcher (between the hero and *Last comparison*): **Change** opens the model picker over
enabled configurations with the Benchmark role; **Clear** removes it. It is stored in the database, so
every developer and browser sees the same one.

- **Storage.** `BenchmarkBaselineModelSetting` is an append-only history: `ModelSnapshotId` (a `Restrict`,
  auto-included foreign key to `SystemAiConfigurationSnapshot`; null records *cleared*),
  `SourceConfigurationId` (a plain id, for the UI), `SetAtUtc` and `SetByUserId`. The current baseline
  model is the row with the highest id. Setting it captures the configuration's current settings through
  `SystemAiConfigurationSnapshotStore.CaptureAndSaveAsync`, which reuses the existing snapshot when those
  settings have run before.
- **Matching.** A comparison entry is the baseline model when its newest run's tested snapshot has the
  same **model-axis key** as the baseline's snapshot: the nine settings of
  `BenchmarkCrossModelComparability.ModelAxisKeys` (provider, model id, thinking level, reasoning mode,
  reasoning summary, service tier, maximum output tokens, parallel mode, endpoint), rendered by
  `ChatConsistencyComparability.ModelAxisKey`. The display name and prices are not among them, so a
  rename, a price change, a key rotation or a recreated configuration with the same settings still
  matches; another thinking level, service tier, output limit, parallel mode or endpoint does not. The
  snapshot id is not used for matching because the snapshot hash includes the display name. The key is
  computed when read, never stored.
- **In a comparison.** `BenchmarkModelComparisonDto` carries `BaselineModel`, `BaselineModelEntryKey` and
  `BaselineModelState`: `NotSet`, `NotInComparison`, `Excluded` (only excluded entries match: their runs
  are not comparable with the others) or `Included`. Among matching entries a charted one wins, then the
  newest, then the entry key. Only an `Included` entry is used as a reference.
- **Where it is used.** As the default reference of the Paired tests view and of the comparison-wide
  documents (`ai-benchmark-report-pack.md`), and by model batches: advice MB-A09 and *Open in Model
  Comparison* (`ai-benchmark-model-batches.md`).
- **API.** `GET api/admin/benchmark/baseline-model` (200, or 204 when none is set);
  `PUT api/admin/benchmark/baseline-model` `{ configurationId }` (null clears it; 400 for a missing
  configuration or one without the Benchmark role).

### Aggregation Formulas:
- **Quality Score**: $\text{Quality} = A^{0.55} \cdot C^{0.25} \cdot Cn^{0.10} \cdot R^{0.10}$ (capped at 25 if `criticalError` is true).
- **Not-attempted floor** (scoring method 13): when `notAttempted` is true, `criticalError` is false and
  the Accuracy level is at least 5, $\text{Quality}_\text{raw} = \max(\text{Quality}_\text{raw}, S_\text{NA})$,
  where $S_\text{NA}$ is the profile's `NotAttemptedScore` (default 50; null means no floor). It applies
  before `RawQualityScore` is rounded, so `RawQualityScore` is after the floor and before the cap. The
  floor and the cap never apply together.
- **Model Time**: $\text{ModelTime} = \max(0, \text{DurationMs} - \text{ToolTimeMs})$ — the turn duration with harness tool I/O removed. This, not `DurationMs`, is what speed is scored on.
- **Speed Target**: $Target(q) = T \cdot (1 + s \cdot \text{Difficulty}(q) / 100)$, where $T$ is `SpeedTargetMs` and $s$ is `SpeedDifficultyScaling`.
- **Speed Score**: $\text{Speed} = \text{clamp}(100 - k \cdot \log_2(\text{ModelTime} / Target(q)), 1, 100)$, where $k$ is `SpeedDecayK`.
- **Intelligence Index**: $\sum(\text{Difficulty}(q) \cdot \text{Quality}(q)) / \sum(\text{Difficulty}(q))$.
- **Intelligence Index Standard Error**:
  $$\text{SE} = \frac{\sqrt{\sum w_i^2 (q_i - \hat{I})^2 \cdot \frac{n}{n-1}}}{\sum w_i}$$
  with $95\%\text{ CI} = \hat{I} \pm 1.96 \cdot \text{SE}$ (where $n \ge 3$). Reflected as `QualityIndexStandardError` on `BenchmarkRun`. Represents item-sampling uncertainty; two runs whose intervals overlap cannot be distinguished with statistical confidence.
- **Unweighted Quality Mean**: the **equal-weight mean** of $\text{Quality}(q)$ over answered questions,
  stored as `UnweightedQualityIndex` from harness version 7. Not a rival to the Intelligence Index but a
  companion to it: the difference between the two is how far difficulty weighting moved the headline, and
  a run whose weak answers are its easy ones reads *higher* weighted than unweighted. Both are reported.
- **Assessor Agreement**: the mean of $|\text{first}(q) - \text{second}(q)|$ over the answers graded
  twice, where "first" is the assessor and "second" the second reader, stored as `SecondOpinionMeanAbsDelta` beside `SecondOpinionGradedAnswerCount`. A **disagreement**
  is a gap above **15** quality points, or a split on `criticalError`. Interpretable only together with
  its coverage: an unbiased inter-rater rate requires `SecondOpinionMode = All`. In a panel run "first"
  is the panel score and "second" the reference reader, and a `criticalError` split counts only where
  both members agree and the reader differs.
- **Speed Index**: the **equal-weight mean** of $\text{Speed}(q)$ over answered questions. Difficulty enters through $Target(q)$, not through the weight — weighting here as well would count difficulty twice and drag the index toward the floor by construction. (Runs scored before scoring method version 4 stored a difficulty-weighted mean of speed scores against a flat target. No code path reproduces it, and a rescore recomputes such a run with the equal-weight mean; the former formula is in git at `8fa6dd19`, as `BenchmarkScoring.DifficultyWeightedSpeedIndex`.)

The panel formulas below apply to panel runs only (harness 40, a run with a co-assessor); on a
single-assessor run every panel figure is null. $A$ is member A, the assessor, and $B$ member B, the
co-assessor.

- **Panel Quality**: $\text{Panel}(q) = (\text{Quality}_A(q) + \text{Quality}_B(q)) / 2$, stored unrounded
  as `PanelQualityScore` and null unless both members scored. In a panel run it takes the place of
  $\text{Quality}(q)$ in the Intelligence Index, its standard error and the Unweighted Quality Mean
  (`BenchmarkScoring.IndexQuality`); an answer with a null panel score is excluded from them.
- **Panel Quality under resolution** (scoring method 13): $\text{Panel}(q) = (S_A(q) + S_B(q)) / 2$,
  where $S_A$ and $S_B$ are the member scores the critical-error resolution selects
  (`BenchmarkCriticalErrorResolver.ResolvePanel`). With $c$ the run's recorded critical-error ceiling:
  - *None*, *Agreed* or *Unresolved*: $S_A = \text{Quality}_A$, $S_B = \text{Quality}_B$, the formula
    above;
  - *UpheldByVerifier*: the flagging member as graded, the other $\min(\text{Quality}, c)$;
  - *OverturnedByVerifier*: the flagging member's pre-cap score (`RawQualityScore`, or
    `CoAssessmentRawQualityScore` for member B), the other as graded.

  The member-alone indices, the panel agreement figures and `PanelDisagreed` keep reading each
  member's own graded score.
- **Index Raw Quality**: the pre-cap counterpart that feeds the Raw Quality Index — on a single-assessor
  run the assessor's `RawQualityScore ?? QualityScore`; on a panel run the mean of the two members'
  `RawQualityScore ?? QualityScore`, null unless both scored (`BenchmarkScoring.IndexRawQuality`). No
  column stores it.
- **Panel-graded set**: $P$, the answers that count toward the Intelligence Index and that both members
  scored; `PanelGradedAnswerCount` $= |P|$. The panel agreement figures are over $P$:
  `PanelMeanAbsDelta` $= \text{mean}\,|\text{Quality}_B - \text{Quality}_A|$, `PanelMeanSignedDelta`
  $= \text{mean}(\text{Quality}_B - \text{Quality}_A)$ (negative when member B grades lower), both at one
  decimal; `PanelCriticalErrorSplitCount`; and `PanelDisagreementCount`, the answers more than **15**
  points apart or split on `criticalError`.
- **Member-alone indices**: $I_A = \sum_{q \in P} \text{Difficulty}(q) \cdot \text{Quality}_A(q) / \sum_{q \in P} \text{Difficulty}(q)$,
  and $I_B$ likewise, stored as `AssessorOnlyQualityIndex` and `CoAssessorOnlyQualityIndex`. The weights
  are the published index's; the population is $P$, not every answered question. Advisory diagnostics,
  never an alternative result, and withheld together with the headline index when a terminal failure
  withholds it.
- **Panel Intraclass Correlation**: ICC(A,1) of the pairs $(\text{Quality}_A(q), \text{Quality}_B(q))$ over
  $P$ — two-way random effects, absolute agreement, single rater (McGraw & Wong, 1996). With $n = |P|$
  pairs, $k = 2$ raters, and $MS_R$, $MS_C$, $MS_E$ the two-way ANOVA mean squares for rows (answers),
  columns (members) and residual:
  $$\text{ICC}(A,1) = \frac{MS_R - MS_E}{MS_R + (k-1)\,MS_E + \frac{k}{n}(MS_C - MS_E)}$$
  Stored at two decimals as `PanelIntraclassCorrelation`; null below 5 pairs, and when the total
  variance or the denominator is 0. Unlike `PanelMeanAbsDelta`, it reads agreement against the spread of
  the answers themselves, and unlike a consistency ICC it counts a constant offset between the members
  as disagreement.

### Harness Version 46 Updates

The battery run 1 round (runs 76 and 77, 2026-10-03). An Accuracy deduction the assessor charged against
the rubric now reaches the claim verifier, so a wrong rubric point surfaces as a suite-repair lead
instead of silently docking a correct answer. `HarnessVersion` moves to **"46"**. `ScoringMethodVersion`
stays **13**: no anchor, weight, level mapping or cap changes, and no score moves. `ToolGuidesSha256` and
`CandidateSystemPromptSha256` do not move. No EF Core migration: `BenchmarkAnswerFlags` gains
`RubricContradictedBySource = 16384`, stored in the existing int column, and the new item fields live
inside `ClaimVerificationJson`.

#### What was wrong

Under scoring method 12 and later every Accuracy deduction below 6 rests on the rubric or the board, so
the only route by which such a charge reached the verifier was the accused-quote extractor,
`BenchmarkService.ExtractAccusedQuotes`. It read only double- and single-quoted spans of 15–400
characters, did not recognize backtick quotes, discarded a rubric quotation in the same charge, kept at
most three items, and placed a span at its **first** occurrence in the answer. Run 76 showed every gap:

- On S1-Q9 both rubric points the panel docked (Clerical *Wis/Cha*, Movement *somatic*, Transmutation *any
  attribute*) were wrong, and none of the six charges reached the verifier: one quoted the six-character
  *'Wisdom'*, two quoted nothing, and member B named the rubric only in a later sentence.
- Member A's *'Intelligence or Wisdom'* about Transmutation occurs in three rows of the answer. The
  extractor took the first, the **Abjuration** row; the verifier rightly supported that row, and a
  `ContestedAccuracyDeduction` was raised on a row nobody had charged, while the Transmutation charge was
  never checked.
- On S1-Q16 both members quoted the formula in backticks (`` `S = min(D, 50) + P` ``, `` `min(D, 50)` ``),
  so neither charge was seen.

#### Grading

`ExtractAccusedQuotes(answer, evidence, rubricText, rubricChargedQuotes)` applies these rules. Rules 1
and 3–8 sit behind `Benchmark:ClaimVerification:RubricChargedQuotesEnabled` (default `true`, declared in
`appsettings.json` beside `AccusedQuotesEnabled`); rule 2 is a correctness fix and always applies.

1. **Backtick quotes and rubric-charged clauses.** Backtick-delimited spans are quotes alongside `"…"`,
   `“…”`, `'…'` and `‘…’`. The Accuracy evidence is split into sentences at `.`, `!` or `?` followed by
   whitespace, and at line breaks, never inside a quote. A sentence holding the whole word *rubric* or
   *required*, in any case, is **rubric-charged**, and so is every clause of it. A clause is the sentence
   split at each `;` outside quotes and parentheses; the sentence's first `:` followed by whitespace, before
   any `;`, also splits it, and the text before it is the introductory clause.
2. **Repeated spans are anchored (always on).** Every occurrence of an accused span in the normalized
   answer is placed on its line: the Markdown table row it sits in, otherwise its sentence or list item.
   On one distinct line, that line is taken. On several, each line is ranked first by whether the clause
   names it by its table row's first-cell label, then by how many of the clause's **anchor words** it
   holds: words of four or more letters, lower-cased, a possessive `'s` stripped, excluding the span's own
   words and a stop list of function and charge words (*with*, *only*, *rubric*, *required*, *answer*,
   *says*, *listed*, *given*, *wrong* and the like). The best line is accepted only when no other line
   ties it and it holds at least one anchor word; otherwise the span is **dropped**. The label ranking is
   what places run 76's *'Intelligence or Wisdom'* on the Transmutation row rather than on the NetHack
   comparison table's *Casting attribute* row, which shares the word *attribute*.
3. **Short rubric-charged spans.** A rubric-charged span of 4–14 characters (the `DockedSpanMinLength`
   floor) is accepted when its occurrences sit on one line or rule 2 anchors it; short spans match whole
   words only, and one that lands on a Markdown heading is dropped. The line is the claim and the span is
   its charged-part fragment (`QuotedFragments`), which the verifier judges alone. A short span outside a
   rubric charge is dropped, as before.
4. **A named table row.** A rubric-charged clause in which no span was located accuses the one answer
   table row whose first-cell label it names: whole word, any case, a label of four or more characters,
   an optional `'s`. The row is the claim, with no fragment, and the clause is its charge. Header and
   separator rows never match; a clause naming two or more rows accuses none; a clause that approves of
   the row (the existing approval-marker rule) accuses nothing. Unquoted charges about prose sentences are
   out of scope.
5. **The rubric quote.** `RubricQuote` is the first of: a quoted span of the clause that is not in the
   answer and appears, normalized, in the question's rubric text; the text after `rubric:` inside the
   clause's parentheses (*Wis/Cha*); such a span elsewhere in the clause's sentence (member A's Q16
   `min(30, depth) + u.ulevel`, which follows the `;`); otherwise null. Only rubric-cited items carry one.
6. **Priority and cap.** At most **5** items (`MaxAccusedQuotesPerAnswer`), rubric-charged first, then
   longest first, ties in evidence order. With the switch off, at most 3, longest first, as before.
7. **The fields.** `AccusedQuote`, `ClaimSubmission` and the stored `BenchmarkClaimVerification` carry
   `RubricCited` (`rubricCited`) and `RubricQuote` (`rubricQuote`), both omitted when unset and stamped from
   the server's manifest, never read from model output. The union manifest and `MergeContainedItems` keep
   `RubricCited` if any merged copy has it and the first non-null quote; `raisedBy` and `accusedBy`
   stamping is unchanged. On run 76's Q9 the six charges become three items accused by both members.
8. **The flag.** When a rubric-cited accused item meets the `SupportedAccusations` condition (Supported,
   with a citation, its charged part judged), the answer gets `RubricContradictedBySource`;
   `ContestedAccuracyDeduction` is raised as before. In a panel run the flag goes on the members in
   `accusedBy`: member A's on the answer, member B's in `BenchmarkCoAssessmentFlags.RubricContradictedBySource`.
   A new verdict clears it for both members.
9. **The switch.** With `RubricChargedQuotesEnabled` false, extraction is harness 45's except for rule 2:
   a repeated span with no unique anchor is dropped instead of being placed at its first occurrence.

The accused-sentence eligibility is unchanged: Accuracy ≤ 5 or `ContestedVerdict`.

**The verifier prompt.** The *ACCUSED SENTENCE ADJUDICATION* preamble adds, when an item is rubric-cited:
*"An item marked as charged against the rubric is one the assessor docked because it disagrees with the
rubric's text. The rubric can be wrong: judge the charged part against the GnollHack source and the board
only, never against the rubric."* Each such item adds *"Charged against the rubric. Rubric text the
assessor relied on (untrusted): "…""*, or *"Charged against the rubric."* without a quote.

**Advisory only.** `RubricContradictedBySource` joins the advisory mask
(`BenchmarkRunFinalizer`); it moves no score, index or cap. A supported rubric-cited accusation is also a
supported accusation, so it joins the population the advisory *Evidence-informed Sensitivity* re-grades,
which can move that figure and nothing else. Rule 2 checks fewer lines than before on a repeated span,
but never the wrong one.

**Cost.** Run 76 had 9 Accuracy verdicts below 6 on 6 of 18 questions, every one citing the rubric, so
H1 adds verifier items on about a third of a suite's answers: roughly US$0.40 per two-suite battery pass
at about US$0.030 per item. The rollback trigger and the acceptance criteria are in the battery run 1
round's plan: more than two off-question false positives, a claim-verifier cost per answer above 1.5×
run 76's, or neither motivating case reaching the verifier sets the switch to false.

#### Report (all runs)

- **Advisory Flags** names `rubric contradicted by source`; a run before harness 46 reads *not recorded*.
- **Rubric Contradicted by Source**, a run-integrity bullet after *Contested Accuracy Deductions*, lists
  per flagged answer the question, the charged sentence, the rubric quote, and the verifier's citation and
  basis, and ends *"Suite repair lead: check the rubric point against the cited source before the next
  run."* It is omitted when no answer is flagged.
- `BenchmarkRunDetailDto.RubricContradictedAnswerCount` counts answers flagged on either member,
  computed from the answers (no column); the run dialog's diagnostics print it on the INTEGRITY line and
  member B's flags line, and an answer's flag badge reads *rubric contradicted*.
- **Suite health → Rubric gaps** gains *Rubric contradicted by source*: one row per question and charged
  sentence, over the suite's runs at the question's current item revision, with the rubric quote,
  citation, basis and the number of runs that raised it (`GET suites/{id}/rubric-gaps`,
  `rubricContradictions`). The empty state reads *No rubric point has been contradicted by the source*.

**Battery reports (H2–H4).** The battery fact sheet counts `tools.failed` and `tools.refusedByBudget` over
the members' per-call rows (unavailable, with the run-level reason, when a member predates harness 17),
adds `claims.refutedAnswerSentences`, and the difficulty-band table omits its score columns when no band
has a score. These are report-only, with `ReportFormatVersion` 10
([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 7) and the battery Markdown report's § 9
([`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 7.1).

**Comparability.** Only the Instrument key `HarnessVersion` moves (45 → 46), so a run on run 76's
configuration is **Tier C** against it. A battery run started under harness 45 refuses to resume under 46
(`HarnessVersionRefusal`).

### Harness Version 47 Updates

The battery run 2 round (runs 78 and 79, 2026-10-03). The harness-46 flag is relabeled for what it
can tell, the extractor stops anchoring a quote on a table header, the verifier gains two instructions,
the reports and the battery statistics read both panel members, and three tool texts stop misleading.
`HarnessVersion` moves to **"47"**. `ScoringMethodVersion` stays **13**: no anchor, weight, level
mapping or cap changes. `ToolGuidesSha256` (`9f7742b5…`) and `CandidateSystemPromptSha256` do not
move. No EF Core migration: the persisted flag, its enum value and every wire value are unchanged, and
the new fields are DTO fields computed from existing columns.

#### What was wrong

- **H1.** `RubricContradictedBySource` fired on 7 answers and named a wrong rubric on 1: five were a
  grader misreading a correct rubric, two a wrong verifier support. The harness-46 rollback trigger
  (*more than two off-question false positives*) fired. The flag shows that the source supports a
  sentence a grader docked against the rubric, not which of the two is wrong.
- **H2.** Its report lines printed the verifier's citation twice when the basis repeated it, and
  *"rubric: not found"* when the grader simply quoted none.
- **H3.** Member B's flags never reached the per-answer views: an answer flagged on member B alone
  (run 79 Q9, run 78 Q18) was missing from the answer's *Integrity Flags*, from § 5 *Issues* and from
  the *Advisory Flags* count.
- **H4.** A rubric-charged 11-character quote (run 78 Q2, *'base damage'*) was dropped because its span
  also sat in a Markdown table header, which tied the anchor ranking.
- **H5.** Three wrong verifier verdicts (registry instances 59–61): a branch under a `case` whose labels
  exclude the item, a branch read without the condition that guards it, and a wiki *"usually"* read as
  an exception the code does not have.
- **H6.** Member B's synthesis on run 79 stated *"no direct interactive tool calls evidenced"* on a run
  with 73.
- **H7.** Wording: *Band Drift* said *"the authored band midpoint"* (the reference difficulties are
  25 / 55 / 85), the *Suspected False* line said *"under scoring method 12"* on a method-13 run, and a
  contested deduction caused by member B's quote said *"the assessor quoted"*.
- **H8.** The battery report named no graders, no candidate thinking level and no report writer, and
  a member run's report never said it belonged to a battery.
- **H9.** The battery composite's four quality dimensions were member A's means while its Overall
  Index was the panel's.
- **T1–T3** are in *Tool output* below.

#### Grading

- **Table header rows never anchor a quote (H4).** `AnchoredOccurrence` drops every occurrence of a
  quoted span that lies on a Markdown table **header row** — a line starting with `|`, not itself a
  separator row, whose next non-blank line is a separator row — before grouping the occurrences by
  line. A header cell names a column and asserts nothing. On run 78 Q2 *'base damage'* then has one
  line left and is accepted under rule 3 of harness 46. Separator rows and body rows are unchanged.
- **Verifier instructions 3n and 3o (H5).** *"3n. A line inside a `switch` is reached only for that
  `case`'s labels, and a line inside an `if` only when its condition holds. Before citing a line as
  what an item does, read the `case` labels and the `if`/`else` conditions above it; …"* and *"3o. A
  wiki page's hedge — usually, often, typically, in most cases — is not evidence that exceptions
  exist. When the implementing code or data shows the rule without an exception, judge the claim by
  the code and say in the basis that the wiki hedges."* Prose has held poorly before, so these remain
  cautions as well.
- **The co-assessor's synthesis (H6): no code change.** Both syntheses receive the same run facts,
  the candidate's tool-call totals included; run 79's sentence was a model error the input did not
  cause.
- **Rubric-charged deductions stay verified.** `Benchmark:ClaimVerification:RubricChargedQuotesEnabled`
  stays `true`; H1 changes what the flag claims, not what reaches the verifier.

#### Report (all runs)

- **The flag's label (H1).** The report prints `RubricContradictedBySource` as **Rubric-charged
  deduction contradicted by source**: the bullet title, the *Issues* entry, and in *Advisory Flags*
  *rubric-charged deduction contradicted: A n, B n* in a panel run. The bullet adds *"Either the rubric point is wrong
  or the grader misread a correct one; the flag does not say which."* and ends *"Check both the rubric
  point and the grader's reading of it against the cited source before the next run."*
- **The contradiction line (H2)** prints `rubric: "<quote>"` when the grader quoted the rubric, else
  `rubric text: not quoted by the grader`; then `source: <citation>`, followed by ` — <basis>` only
  when the trimmed basis differs from the trimmed citation (ordinal).
- **Member B's flags (H3).** In a panel run an answer's entry adds **Integrity Flags (member B):** from
  the co-assessment record's flags when any is set, § 5 *Issues* lists an answer flagged on member B
  only, each of its flags prefixed *Member B:*, and the *Advisory Flags* headline keeps member A's
  stored count and adds *"; N answer(s) on either member"*, computed at render time.
  `BenchmarkRunAnswerDto.CoAssessmentFlagNames` (`coAssessmentFlagNames`) carries member B's flags
  named as `AnswerFlagNames` names member A's, empty for a single-assessor run. The completeness
  out-of-scope and readability form-only markers have no flag bit and are not included.
- **Wording (H7).** *Band Drift* reads *"against the authored band's reference difficulty (25 / 55 /
  85)"*; the *Suspected False* lines print the run's own `ScoringMethodVersion`; a contested accuracy
  deduction caused by member B's quote reads *"a sentence member B quoted as false was supported"*.
- **Battery context (H8).** A battery member run's manifest adds, after the *Suite origin* line,
  *Battery: Battery run #<id> (<battery name>, revision <r>), suite <s> of <K>, round <r> of <R>*,
  from the run's latest non-superseded battery member row (*revision not recorded* when the battery
  run's stored definition cannot be read); nothing for a run outside a battery. The battery report's
  *Battery Manifest* gains a *Graders* block and an *Earlier Runs of This Battery* table
  ([`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 7.1).

Because all of these are computed at render time, a report of an earlier run re-rendered from
harness-47 code shows them.

#### Battery statistics (H9)

`BenchmarkGroupStatistics` reads a panel answer's four dimensions as the **panel mean**: member A's
stored score and member B's level scored on the run's own profile snapshot, averaged, and null unless
both members scored that dimension — the run report's *Panel* row per answer. A single-assessor answer
is unchanged. `BenchmarkBatteryStatistics`, the Multi-Run Analysis and the paired tests read the same
statistics, so the battery composite's dimensions now describe the same grading as its Overall Index.
The index does not move. A **dimension composite stored before 47 is member A's**; nothing is
recomputed automatically, and **Recompute** refreshes a stored analysis. On battery run 2 the panel
dimensions give 95.2 / 64.75 / 87.45 / 87.85 where the stored analysis reads 95.6 / 65.4 / 92.9 / 88.3.

#### Tool output (T1–T3)

All three change text written by C# code, not a file under `Overseer/ToolGuides`, so
`ToolGuidesSha256` does not move; they reach chat and benchmark alike.

- **Exported functions are live (T1).** `SourceLivenessIndex` counts a function declared or defined
  with `DLLEXPORT` or `__declspec(dllexport)` as live, because it is called from outside the C corpus
  (the .NET client calls the `win/win32/xpl/libshare` API). Preprocessor lines are skipped, so the
  `#define DLLEXPORT …` lines name nothing, and a marker line without `(` is read with up to three
  following lines. Such a function gets no `[Not reachable: …]` note and no citation liveness note; a
  harness-46 or earlier `[Not reachable: …]` on a `DLLEXPORT` function (run 78 Q15, `RunGnollHack()`,
  `gnhapi.h:41`) was a false note.
- **`search_definitions` hit guidance (T2).** When `kind` was `any` or omitted the miss reads
  *"The symbol occurs but no definition line matched: try `source_code_search` with `context_lines` on
  the named file."*; a call under a narrower kind is still told to try `kind: "any"`.
- **The definition pointer (T3)** reads *"[Definition: {locations}. get_function_definition
  {"name": "{name}"} returns the body from its first line, in long chunks; paging it with
  source_code_view costs one model round per page.]"* (with `"repository": "nethack"` for a NetHack
  result), within its 300-character cap. Before 47 it promised *"the whole body in one call"*, which
  a body longer than one chunk does not get.

#### Client (no version effect)

- **The flag's label (H1).** An answer's flag badge in the run detail and the diagnostics capture's
  advisory-flag counts read *rubric-charged deduction contradicted*; Suite Health's heading reads
  *Rubric-charged deduction contradicted by source*.
- **Member B's flags in the diagnostics capture (H3).** An answer's line prints `bFlags=<names>`
  (`|`-joined, like `flags=`) when `coAssessmentFlagNames` is non-empty.
- **Battery report header (H8).** The *Assessor* / *Assessors* row badges each grader's provider,
  thinking level and reasoning mode, from the battery run's `assessorProvider`,
  `assessorThinkingLevel`, `assessorReasoningMode` and their `coAssessor…` counterparts; the
  key-figures images draw the same row.
- **Key-figures images.** A figure and its unit (`ms`, `s`, `min`, `h`) are joined with a
  non-breaking space, and a caption wraps only at ordinary whitespace, so *14.3 s* never splits. A
  percent sign follows its number directly (*31%*), so there is nothing to join.
- **Progress dialogs.** The run, multi-run and battery progress dialogs share one elapsed format and
  one tick schedule aligned to whole seconds (§ *Run Progress Dialog*, *Elapsed*). The battery
  dialog's writer badges, members table and *Overall Index* tile, and the shared `app-index-badge`,
  are in [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 4.3.

**Comparability.** Only the Instrument key `HarnessVersion` moves (46 → 47), so a run on battery run
2's configuration is **Tier C** against it. A battery run started under harness 46 refuses to resume
under 47 (`HarnessVersionRefusal`).

### Harness Version 48 Updates

The battery run 3 round (runs 80 and 81, 2026-10-04). A panel run's report gains an advisory grading
sensitivity, every run records what each tool corpus's index held, the battery progress dialog shows
cost and time while it runs, the completion chime is bounded on a visible tab, and the Download
Center's Cancel stops a preparation. `HarnessVersion` moves to **"48"**. `ScoringMethodVersion` stays
**13**: no anchor, weight, level mapping, cap or grader prompt changes. `ToolGuidesSha256`
(`9f7742b5…`) and `CandidateSystemPromptSha256` do not move. One EF Core migration,
`AddCorpusIndexFingerprints`, adds a nullable column.

#### What was wrong

- **H1.** Five of the battery's seven Accuracy deductions docked a correct but less specific statement
  under the level-4 anchor (*"a loosely stated figure, an imprecise term"*), and nothing in a panel
  run's report showed how much they cost: the contested-verdict, evidence-informed, verification-cleared
  and FORM-cleared sensitivities are not computed for a panel run. Narrowing the anchor would be a
  scoring-method change; it is decided after the next battery, and this round only measures.
- **H2.** `WikiHeadSha`, `SourceCodeHeadSha` and `KnowledgeBaseHeadSha` read `.git`, never the working
  tree: the wiki's uncommitted edits were indexed while the run reported the committed HEAD, and the
  source index holds makedefs-generated headers. The NetHack wiki and NetHack source had no fingerprint.
- **H3.** The battery progress dialog showed no cost and no time. Its one cost came from the battery
  analysis, so it was null until the suites had finished, and the report writer's cost was in no
  battery figure.
- **H4.** The chime did not play at the end of a battery: on a visible tab the element's `play()` was
  awaited with no timeout and never settled. Neither battery dialog's resume re-armed the signals.
- **U1.** The battery member progress bar was capped at 16 rem and drawn as a native browser bar, since
  the shared `.job-progress` look applied only inside a `.job-progress-block`.
- **U2.** The Download Center's footer Cancel only closed the dialog, as the X does, and a preparation
  could not be stopped; in-flight requests were never aborted.

#### Panel verification-cleared Accuracy sensitivity (H1)

`BenchmarkPanelSensitivity.Compute` re-scores a panel run's answers with a member's Accuracy one level
higher, capped at 6, where that member's charge was cleared by the claim verifier, and returns the
Intelligence Index that results with the lifted questions per member. An answer is eligible for member
M only when both members scored it, M's Accuracy is below 6, **neither** member set `criticalError`
(so the method-13 critical-error resolver stays out of it), and either:

- **(i)** M accused at least one sentence (`accusedQuote` items that `AccusedByMembers` attributes to M),
  and every one was verified **Supported** with a citation; or
- **(ii)** M itself raised `UnevidencedDeduction` (member A's `AnswerFlags`, member B's
  `CoAssessmentJson.flags`), M raised at least one ordinary unverified claim, and every one of them was
  **Supported** — the per-member twin of `IsVerificationClearedAccuracyDeduction`.

M's score is recomputed with `BenchmarkScoring.Quality` from its own levels, the answer's panel score
is the mean of the two member scores, every other answer keeps its stored panel score, and the index
uses the difficulties `BenchmarkRunFinalizer.Apply` uses, so lifting nothing reproduces the published
index. It is a pure function; the battery analysis calls it per member run.

- **Run report.** § 2 and § 7 of a panel run print *Panel verification-cleared Accuracy sensitivity:
  {index} / 100 (published {index}) — member A's Accuracy one level higher on Q…, member B's on Q…*,
  stating that it is advisory, that no score moves, and that it is a **lower bound**: a charge the
  verifier wrongly refuted is not lifted. *"not computed — no answer qualifies"* when nothing is
  eligible. A run stamped before harness 44 has no per-role member attribution, so an item without it
  counts for both members and the line says the figure is approximate. The other three sensitivities
  are still not computed for a panel run, and a separate line says why.
- **Battery.** Each suite's `PanelVerificationClearedIndex` is the suite's published index plus the
  mean lift over its usable panel runs (a panel run with nothing lifted counts as 0), and
  `PanelVerificationClearedOverall` is Σ *w*ₛ · *I*ₛ over the declared weights with a suite without
  the figure keeping its published index; both are null when no member is a panel run. The battery
  report's § 4 adds *Grading sensitivity (advisory)*, the fact sheet the key
  `sensitivity.panelVerificationCleared` when it is set, and the report writer is told it is not a
  weighting scheme and never a corrected result. Both are nullable additions, so an analysis stored
  before 48 renders as before and the analysis method version stays 1.

#### Corpus index fingerprints (H2)

Each indexing service — `WikiService`, `SourceCodeService` (and `NetHackSourceCodeService`, which
inherits it), `KnowledgeBaseService`, `NetHackWikiService` — computes a `CorpusContentFingerprint` as
it indexes: a SHA-256 over an ordinal-sorted `relative-path:sha256` manifest, one line per indexed
file, each hashed from the **text the indexer read** (UTF-8), plus the file count and the time. It is
set at the moment the new index is swapped in, so it always describes the index the tools are reading;
the NetHack wiki's parallel indexer adds to one thread-safe builder. Hashing the text rather than the
bytes is deliberate: a BOM or an encoding-only change does not move it. The source index includes the
generated makedefs headers, because they are what the index holds. Fingerprinting the 9,323 NetHack
wiki files (77 MB) costs about 0.2 s of SHA-256, small beside the index pass.

`CorpusIndexFingerprintProvider.Snapshot()` collects the five, and `PopulateInstrumentFingerprint`
stores them in `BenchmarkRun.CorpusIndexFingerprintsJson` as canonical JSON — keys `gnollhackWiki`,
`gnollhackSource`, `knowledgeBase`, `nethackWiki`, `nethackSource` in that order, each
`{ "sha256", "fileCount", "indexedAtUtc" }` or null when that index had not finished its first pass.
A re-run does not re-stamp it, as it leaves the corpus heads alone.

- **Where it shows.** The run report manifest, after *GnollHack Source HEAD SHA*, lists *Corpus Index
  Fingerprints* (the first 12 hex characters and the file count per corpus; *not recorded* for a null
  column, *not indexed yet* for a null entry), the tool-call log header prints the same lines, and the
  battery report's Fingerprints column adds `WIKI-IDX`, `SRC-IDX`, `KB-IDX`, `NHW-IDX` and `NHS-IDX`.
- **A provenance caveat.** When two usable battery members both recorded a fingerprint for one corpus
  and they differ, the battery adds a caveat naming the corpus and the runs.
- **Provenance, not a comparability key.** Every earlier run is null on the column, so a key would make
  every new run non-comparable with all history; it is not in `BenchmarkComparabilityKey`
  (`DefinitionVersion` stays 2) and not in any resume guard. Two runs with equal `WikiHeadSha` and
  different wiki index fingerprints read different text.

#### Battery progress dialog (H3, U1)

- **Server.** `BenchmarkRunCostEstimator` holds the run-cost code of the single-run dialog (live totals
  for a running run, the finalized columns otherwise, priced per role); `GetRun` uses it unchanged.
  `GetBatteryRun` and `GetActiveBatteryRun` estimate every non-superseded member that has a run and
  fill `BenchmarkBatteryRunDto.LiveCost` (`BenchmarkBatteryLiveCostDto`: the role sums, null for a role
  any member lacks; `PricingIncomplete` when any member's is; `PricingSource`, `mixed` when members
  differ; `PricedMemberCount`; and `ReportWriterCostUsd`, the sum of the battery's completion
  documents' `CostUsd`, null when there are none or one is unpriced). One grouped query gives the
  pooled `MeanModelTimeMs` and `ModelTimedAnswerCount` over the members' Ok answers, with model time
  `DurationMs − ToolTimeMs` as the run dialog computes it, and each member gains `EstimatedCost`,
  `EstimatedCandidateCost` and `MeanModelTimeMs`. The run list leaves them null.
- **Client.** The stat strip gains *Mean answer* (*model time, tools excluded*), *Candidate cost* and
  *Total cost* (the live total plus the report writer — the report job's cost while the reports are
  written — noted *so far* while the battery runs and *incl. report writer* once that cost exists),
  with *—* and a hidden *not available yet* for a missing figure. Below it a closed `<details>` *Cost by
  role* holds the run dialog's live cost panel, and a member's facts line ends in *est. $x.xx*. The
  member bar is full width and drawn like every other job bar: the element look moved to
  `progress.job-progress`, without the `.job-progress-block` ancestor
  ([`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 4.3).

#### Completion chime (H4) and Download Center (U2), no version effect

- The chime's visible-tab bound, the `'timeout'` and `error` outcomes, and the battery dialogs' re-arm
  are under *Completion signals in a background tab* above.
- **Download Center Cancel.** The footer shows **Cancel** only while documents are being prepared for
  download, in every host, Model Comparison's inline panel included. It aborts the in-flight requests
  (every request of the download runs until a cancel notifier), keeps the dialog open, saves nothing,
  announces *"Download canceled. Nothing was saved."* and moves focus to **Download**. Closing with the
  X or Escape, the host clearing the panel's context, and the panel's destruction abandon a
  preparation the same way, silently. A download starts no server-side job, so there is nothing to
  cancel on the server: a render request already received completes and its result is dropped. An
  *Update charts* run is not a download and shows no Cancel.

**Comparability.** Only the Instrument key `HarnessVersion` moves (47 → 48), so a run on battery run
3's configuration is **Tier C** against it. A battery run started under harness 47 refuses to resume
under 48 (`HarnessVersionRefusal`).

### Harness Version 49 & Scoring Method Version 14 Updates

The battery run 4 round (runs 82 and 83, 2026-10-04). The Accuracy anchors stop charging true
statements, a panel run's sensitivity and a battery's panel figures are computed unrounded and pooled,
the report writer's facts and wording are corrected, PDF tables keep their header words whole, and the
claim verifier batches its lookups and records its model calls. `HarnessVersion` moves to **"49"** and
`ScoringMethodVersion` to **14**. `ReportFormatVersion` moves 10 → 11 and the PDF layout 4 → 5
(*Format version 11* in [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md)). One EF Core
migration, `AddClaimVerificationCallUsage`, adds three nullable columns to `BenchmarkRunAnswers`. The
knowledge-base scope sentence of `Overseer/ToolGuides/_policy.md` moves `ToolGuidesSha256` and
`CandidateSystemPromptSha256`; the first line of `get_knowledge_article.md` moves `ToolGuidesSha256`
only.

#### What was wrong

- **H3.** All seven member-level Accuracy deductions of battery run 4 docked statements that were true:
  a figure given as "often" where the rubric had a percentage, a true condition the rubric did not
  mention, a rule stated without a condition that did not decide the question. The method-11 level-4
  anchor (*"a loosely stated figure, an imprecise term, a rule stated without a condition that does not
  apply here"*) let a grader read "less specific than the rubric" as an imprecision.
- **H1.** The panel verification-cleared sensitivity subtracted two **rounded** indices, so a lift of a
  few tenths read as 0 in the run report and in the battery's suite figure.
- **H2.** The battery fact sheet's panel facts were means of the member runs' figures: the ICC was the
  mean of two runs' ICCs (0.55) rather than one computed over the pooled answers, and the reference
  reader's index was rounded per run.
- **H4.** The report writer was told the concise response style was *the benchmark's* instruction (it
  is the production chat's default), and a battery's *"Cost per battery pass"* was the candidate's alone
  while the writer read it as the whole cost.
- **H5.** PDF table headers broke mid-word in narrow columns, a four-row table could split across a
  page, and a battery's per-question table printed a *Runs scored* column of 1s.
- **H6.** The run report and the diagnostics text called zero `get_knowledge_article` calls
  prompt-compliant on game-mechanics topics, although the Knowledge Base lists game topics too (item
  identification, reading the game map); `_policy.md` and `get_knowledge_article.md` described the
  knowledge base as app-only.
- **H7.** A panel run's *Advisory Flags* headline counted member A's flags only.
- **H8.** Verification items the verifier never answered were counted as Indeterminate with no
  distinction.
- **H9.** The battery report dialog's *Battery duration* tile and its image rounded the wall clock
  differently from the battery report.
- **H10–H12.** The claim verifier cost US$3.96 of the battery's US$9.44, 74 % of it uncached input:
  every model call re-sends about 10,000 tokens of tool definitions and every earlier result, and the
  verifier issued roughly one lookup per round. Its model calls were not recorded, so the cost could be
  inferred but not measured. A grader on a discounted or surcharged service tier was priced at the
  standard rate, since only the candidate's tier reached the cost breakdown.

#### Scoring method 14: the Accuracy anchors (H3)

Levels 0–3 and 6, Completeness, Conciseness, Readability, the critical-error rules, the weights and the
level-to-points mapping are unchanged. Every grading prompt that carries the Accuracy scale — member A,
member B (the co-assessor) and the reference reader — reads:

| Level | Method 11–13 | Method 14 |
|---|---|---|
| 4 | Accurate in substance, with minor imprecisions that are not errors a player would act on: a loosely stated figure, an imprecise term, a rule stated without a condition that does not apply here. | Accurate in substance, with minor imprecisions a player could act on slightly wrongly: a figure stated loosely enough to mislead, a term applied to the wrong thing, or a rule stated without a condition that decides the outcome in the question's situation. |
| 5 | Accurate, with a single trivial imprecision and nothing a player could act on wrongly. | Accurate, with a single trivial imprecision: one statement worded loosely enough to be misread, though nothing a player could act on wrongly. |

Directly after the scope rule (*"ACCURACY grades only what the answer states."*) a new rule:

> **A true statement is never an imprecision.** A statement that is true but less specific than the
> rubric — "some" or "often" where the rubric gives a percentage, "several" where it lists the items —
> is graded under COMPLETENESS for what it leaves out, not under ACCURACY. A true condition, exception or
> qualifier that the rubric does not mention is not an imprecision either; if you believe it false,
> report it in `unverifiedClaims` (instruction 8). A rule stated without one of its conditions lowers
> ACCURACY only when that condition decides the outcome in the question's situation, so that a player
> following the sentence would act wrongly; otherwise the missing condition is a COMPLETENESS omission.
> Before you lower ACCURACY, quote the statement and say what in it is false or would mislead a player;
> "less specific than the rubric" is not such a reason.

**Why.** The candidate is graded under the production chat's concise style, which tells it to be brief;
an anchor that docks Accuracy for brevity measures compliance with that style as if it were a factual
error, which is what scoring method 11 set out to stop. The deduction belongs to Completeness, where
the rubric's omitted detail is counted. A statement that would mislead a player is still docked, the
claim verifier still checks suspected-false claims, and a confirmed false statement graded 6 by both
members is the round's rollback trigger.

**Comparability.** `ScoringMethodVersion` is a Fundamental key, so **no method-14 Accuracy, quality
score or index is comparable with a method-13 one**, on any suite. Method-14 figures generally rise
across the boundary, which says nothing about a candidate.

#### Panel sensitivity unrounded (H1)

`BenchmarkScoring.QualityIndexUnrounded` carries the difficulty-weighted index without its final
rounding, and `QualityIndex` rounds it, so no published index moves. `PanelSensitivityResult` gains
`UnroundedIndex` (the lifted answers) and `UnroundedPublished` (the stored panel scores); `Index` stays
the rounded lifted index. The battery's per-run lift is `UnroundedIndex − UnroundedPublished`
([`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) M5). The run report's *Panel
verification-cleared Accuracy sensitivity* line prints both figures with one decimal when the rounded
sensitivity equals the published index but the unrounded lift is at least 0.05 — *"87.7 / 100
(published 87.6)"* — and is otherwise unchanged.

#### Battery panel agreement and the report writer (H2, H4)

- **Panel agreement.** `BenchmarkBatteryStatisticsResult.PanelAgreement` holds member A alone, member B
  alone and the reference reader under the declared weights, the reference reader's offset, the mean
  absolute and signed member deltas and the ICC(A,1), all pooled over every answer both members scored
  (M5 in [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md)). The battery report gains § 6.1
  *Panel Agreement*, and the fact sheet's `panel.icc` (*"0.50 (pooled over 36 answers both members
  scored)"*), `panel.memberAAlone`, `panel.memberBAlone`, `panel.referenceReaderIndex`,
  `panel.referenceReaderOffset` and `panel.meanAbsDelta` are taken from it, one decimal.
- **Writer wording.** The writer prompt calls the concise style *the production chat's concise response
  style — the default every Overseer user receives, which the benchmark grades as it is*, and tells the
  writer never to call it the benchmark's instruction.
- **Cost labels.** A battery's `cost.perQuestion` reads *Candidate cost per question*, `cost.perRun`
  *Candidate cost per battery pass*, and `cost.totalRunPerRun` *Total cost per battery pass (every
  grading and synthesis role; report writer excluded)*, and a run's `cost.totalRunPerRun` *Total cost
  per run (every grading and synthesis role; report writer excluded)*; the battery report's § 8 says
  the report writer is not included and where its cost is shown.

#### Report and diagnostics wording, verifier gaps (H6–H9)

- **Knowledge base (H6).** The run report's *Prompt observation* says the prompt sends the model to
  `get_knowledge_article` first for the topics listed in its Knowledge Base section, which include game
  topics such as item identification and reading the game map, so zero calls is prompt-compliant **only
  on a question outside them**; the diagnostics text says the same. `BenchmarkChatTransfer`'s topic words
  gain *item identification*, *unidentified*, *identify*, *appearance*, *game map*, *map symbol* and
  *glyph* — phrases, never bare *map* or *symbol*, which would match ordinary game questions. `_policy.md`
  and `get_knowledge_article.md` name the game topics beside the app topics (T0).
- **Advisory flags (H7).** In a panel run the headline is *Advisory Flags: N answer(s) on either member
  (member A a, member B b)*, followed by the existing breakdown; a single-assessor run is unchanged.
- **Unanswered verifier items (H8).** An item whose basis is
  `BenchmarkClaimVerificationParser.AbsentFromResponseBasis` (the verifier's response left it out) is
  still Indeterminate, and the report counts it apart: *"(N not answered by the verifier)"* on the
  answer's *Claim Verification* line (its own claims) and *Accused sentences checked* line, and *"; N
  not answered by the verifier"* on § 2's *Claim Verification Yield*.
- **Battery duration (H9).** The battery report dialog's *Battery duration* tile and its image round the
  wall clock as `BenchmarkBatteryReportBuilder` does.

#### The claim verifier's cost (H10–H12)

The verifier's model, thinking level, service tier and verdict rules do not change.

- **Batching (H10).** Instruction 3p: *"Plan your lookups before you call a tool. Tool calls you issue
  together in one turn run in parallel and count as one round, and every round re-reads everything
  gathered so far. In your first turn, issue the first lookup for every claim, or for as many as the
  tool budget allows, together; batch your follow-up lookups the same way. Issue a call by itself only
  when its arguments depend on a result you do not have yet."* It sits in the fixed head of the prompt,
  ahead of the board, so the cacheable prefix stays identical across a run's answers; batched calls
  already run in parallel.
- **The record (H11).** `BenchmarkRunAnswer` gains `ClaimVerificationModelCallCount`,
  `ClaimVerificationCallUsageJson` (one `{"p","c","o"}` entry per model call — prompt, cache-read and
  output tokens — at most 64) and `ClaimVerificationServiceTierUsed`, null meaning *not recorded*; a
  parse retry's calls are added; the tier is cut to 32 characters. Each *Claim Verification* line ends
  *"— N tool call(s), M model call(s), X input tokens (cache read P%), Y s"*, each part only when recorded; *Verifier spend by
  answer* adds the mean model calls per verified answer and the verifier's cache-read share; and the
  *Claim Verifier* cost line names the tier when a multiplier other than 1 applied. No client or DTO
  change: the per-call JSON is for analysis through a database query. From harness 51 a parse retry's
  entries carry `"r":1`; see § Harness Version 51 Updates.
- **Grader tiers (H12).** `ModelPricingService` prices every grading role with its own model snapshot's
  requested service tier, and the claim verifier with the tier its answers report serving, resolved as
  the candidate's served tier is; the synthesis roles use their assessor's tier. A role with no tier, or
  a price card without tier multipliers, is unchanged, so a stored run whose graders named no tier keeps
  its figures; one whose grader did name a tier re-renders at what it actually cost.
- **Timeout.** `Benchmark:ClaimVerification:TimeoutSeconds` is 600 (was 300); it is the stage's whole
  budget per answer, retry included. The longest verification of battery run 4 took 138 seconds.
- **Not done, by decision.** The verifier is **not** moved to the flex service tier (it has to run fast
  and reliably, and flex is slower and can be refused under load); nor to a cheaper model or a lower
  thinking level, a cap on the claims verified, a smaller tool-result cap, the candidate's stored tool
  results, or an explicit Gemini cache.

#### Key-figure download options (Task 2), no version effect

The *Choose key figures* dialog of the run report and of the battery run report gains an *Image file*
column beside *What to show*: **Image format** (PNG, or WebP with the Model Comparison wizard's quality
list) and **Image size** (*Fit the figures*, the wizard's presets, *Custom* width and height, and the
pixel density). See *Key Figures, GnollBench Branding and PDF Downloads* above for the storage.

**Comparability.** `ScoringMethodVersion` (a Fundamental key) moves 13 → 14 and `HarnessVersion` 48 →
49, so no run of this round is comparable with an earlier one on any score; `ToolGuidesSha256` and
`CandidateSystemPromptSha256` move as well. A battery run started under harness 48 refuses to resume under 49
(`HarnessVersionRefusal`).

### Harness Version 50 Updates

The battery run 5 round (runs 84 and 85, 2026-10-04), applied after its R2 (battery run 6, runs 86 and
87). The claim verifier's parse retry keeps the evidence the first loop gathered and counts its model
calls once, an empty verification records how each loop ended, a failed verification's report line ends
in one period, and `get_item_stats` resolves a name with one or two trailing words. `HarnessVersion`
moves to **"50"**; `ScoringMethodVersion` stays **14**. No migration, no client change, and neither
`ToolGuidesSha256` nor `CandidateSystemPromptSha256` moves.

#### What was wrong

- **H2.** A verification whose output failed to parse was retried by appending the empty or unparsable
  assistant turn and a re-ask to the first request's seed and running the **same** request on the
  **same** `AgentRunBudget`. That budget was already at or near its limit, so the retry got at most a
  few model calls and then a forced final turn; its seed carried the prompt but **none** of the tool
  results the first loop had gathered; and `AgentLoopRunner` reports `ModelCallCount` as the budget's
  cumulative count, which the accounting then added to the first loop's count again. An empty final
  text was stored only as *"Verification text was empty."*, with no trace of why.
- **H3.** A failed verification's report line appended its own period after an error that already
  ended in one: *"failed — Verification text was empty.. The unverified claims …"*.
- **T1.** `get_item_stats` missed a name with a trailing word the candidate had carried over from its
  sentence (*silver dragon scale mail concept?*, *belt of hill giant strength excluding*), although the
  item name before it was exact.

#### What changed

- **The retry request (H2).** `BenchmarkService.BuildClaimVerificationRetryRequest` builds a separate
  request: the first request's provider, model, key, endpoint, display name, system prompt, thinking
  level, reasoning mode and summary, service tier, output cap, allowed tools, `SystemModelId` and
  `ToolExecutionContext`; tools, web search and subagents off; one tool iteration; and a fresh
  `AgentRunBudget` of **two** model calls. Its seed is one user message: the original prompt, so the
  board stays where the first request had it and `VerifyClaimVerificationDelivery` checks it as it
  checks the first; then *"Evidence you already gathered with your tools (each result shortened):"* and
  each completed call of the first loop in order, as `[k] <name> <arguments>` and the first 2,000
  characters of its result, stopping before `Benchmark:ClaimVerification:RetryEvidenceMaxChars` (default
  **40000**, declared in `Overseer/appsettings.json`) would be passed and then writing *"… N further
  results omitted."*; then the re-ask. An empty previous response gets *"Your previous response was
  empty. From the evidence above, output ONLY the JSON object the schema above requires, with a verdict
  for every item. Do not call tools."*; an unparsable one the parse error and the request for raw JSON.
- **A single count (H2).** With its own budget, the retry's `ModelCallCount` is the retry's alone, so
  `ClaimVerificationModelCallCount` adds it to the first loop's count once. The accounting lines are
  otherwise unchanged; the stage's 600-second timeout still covers both attempts.
- **The empty-text record (H2).** When the parsed text is blank, `ClaimVerificationError` reads
  *"Verification text was empty (first attempt: loop ended <reason>, provider finish reason <reason>;
  retry: …)."*, the retry part only when a retry ran. A missing reason prints *unknown* or *not
  reported* (`BenchmarkService.DescribeVerificationEnd`).
- **One period (H3).** `BenchmarkReportBuilder` adds the sentence's period only when the error does not
  already end in `.`, `!` or `?`. Render-time only, so a stored run re-rendered from harness-50 code
  shows it too.
- **Trailing words (T1).** When neither the exact name nor the *"… of <name>"* suffix matches,
  `SourceCodeService.FindUniqueLeadingItemName` drops the last word, then the last two, as long as at
  least two words remain, and resolves when exactly one item name (case-insensitive, restricted to
  `object_class`) equals the rest. The first drop that matches anything decides, so an ambiguous prefix
  never falls through to a shorter one. The result carries the suffix path's note, *"Resolved 'X' to
  'Y': no item is named 'X'."* The two-word floor keeps an appearance such as *orange potion* a miss
  with its appearance note. No tool-guide text changes, so `ToolGuidesSha256` does not move.

**Reading a harness-49 run.** Its *model calls per verified answer* is inflated on every answer whose
verification was retried, because the retry's cumulative count was added to the first loop's: run 84
Q1 and Q4 and run 85 Q11 and Q18 at least. Its empty-text failures carry no cause.

**Comparability.** `HarnessVersion` (an Instrument key) moves 49 → 50, so a harness-50 run is not
comparable with a harness-49 one on the tier table. A battery run started under harness 49 refuses to resume under 50 (`HarnessVersionRefusal`).

### Harness Version 51 Updates

The battery runs 6–7 round (runs 86–89, 2026-10-05). The tool-policy sentence on retrieved figures is
removed again, the claim verifier's parse retry is recorded and reported and its re-ask asks for every
item, and `get_item_stats` cleans a name the model sent with stray characters or a long tail.
`HarnessVersion` moves to **"51"**; `ScoringMethodVersion` stays **14**. No migration and no client
change.

#### The retrieved-figures sentence is rolled back (D1)

`Overseer/ToolGuides/_policy.md` no longer carries the bullet *"When a result gives the figure the
question is about … put that figure in your answer …"*, so the folder is again byte-identical to the
one battery run 5 ran with. The sentence's pre-declared rollback trigger fired on battery run 6, the
isolated pair against battery run 5: Completeness rose 0.5 against a required 3.5, retrieved figures
left out of the reply went from 12 (10 strict) to 11 (7–8 strict) against a ceiling of 6 (5), and
candidate input per question rose from 84.4 k to 99.7 k against a ceiling of 97.1 k. Battery run 7,
which carried the same sentence, left out 13 (10 strict). The figures the model drops are rows of a
table the rubric requires that a concise answer trims, which a policy sentence did not move.

#### The verifier's parse retry is recorded (H5)

Before this version nothing recorded whether a verification was retried: on a harness-49 run a retry
shows only as model calls above tool calls + 1, and on a harness-50 run, whose retry counts its calls
once, not at all — there it can be recovered only from the drop in prompt size between consecutive
entries of the per-call usage. Battery run 7 had 20 claims *not answered by the verifier*, 11 of them
on one answer, which the retry is the probable but unproven cause of.

- **The record.** `ClaimVerificationCallUsageJson` keeps one `{"p","c","o"}` entry per model call; the
  parse retry's entries follow the first attempt's and carry `"r":1`, and the first of them carries
  `"e"`, how the first attempt ended (`BenchmarkService.DescribeVerificationEnd`, at most 200
  characters). A retry that reported no usage — a provider error or a timeout before any usage report —
  leaves one entry `{"p":0,"c":0,"o":0,"r":1}`, so a retry always leaves a trace. The 64-entry cap
  never drops a retry entry: the first attempt's entries are cut to make room. Unmarked entries
  serialize exactly as before, so a stored harness-49 or -50 value keeps its meaning.
- **The report.** Each *Claim Verification* line of a retried answer adds *"— parse retry: N model
  call(s) after the first attempt (<how the first attempt ended>)"*, or *"no model call reported usage
  after the first attempt"* when the retry left only the zero entry. The run's *Claim Verification
  Yield* line adds *"; N answer(s) needed a parse retry"* when N is above zero; with none, both lines
  read as before. The answer's own *model call(s)* figure stays the authoritative count.

#### The retry's re-ask asks for every item (H6)

`BenchmarkService.BuildClaimVerificationRetryRequest` re-asks:

- after an empty response: *"Your previous response was empty. From the evidence above, output ONLY
  the JSON object the schema above requires, with a verdict for every item; give an item the evidence
  does not settle the verdict Indeterminate and say so in its basis. Do not call tools."*
- after an unparsable one: *"Your previous response could not be parsed: <parse error>. Output ONLY
  the raw JSON object according to the schema, with a verdict for every item — Indeterminate, saying
  so in its basis, for an item the evidence above does not settle — without markdown wrapping, code
  fences or extra text."*

An item the retry leaves out is still counted Indeterminate, as before; the re-ask makes the verifier
say so with a basis instead of omitting it. The assessor, second-reader and synthesis re-asks are
unchanged.

#### `get_item_stats` name cleanup (T1b)

Battery run 6's run 87 sent item names with non-Latin characters glued to the end (*grail of
healing*, *belt of hill giant strength*, *ioun stone of experience*) and *triple-headed flail* followed
by four words of its sentence; each item exists, and each of those calls missed.

- **The cut.** When the name is not an exact item name, `SourceCodeService` cuts it at the first
  character outside ASCII `A–Z`, `a–z`, `0–9`, space, `'` and `-`, the only characters any item name in
  `src/objects.c` uses. When the cut changes the name, the cut name is tried as an exact name, then
  through the *"… of <name>"* suffix path and the trailing-word path, in one lookup.
- **Trailing words.** `FindUniqueLeadingItemName` drops one word, then two, and so on while at least
  two remain, longest prefix first; the first drop that matches anything decides, and an ambiguous
  match is still a miss. The two-word floor keeps an appearance such as *orange potion* a miss with its
  appearance note.
- **The note** is unchanged and always quotes the name as the model sent it: *"Resolved 'X' to 'Y': no
  item is named 'X'."* No tool-guide text changes for this.

**Comparability.** `HarnessVersion` (an Instrument key) moves 50 → 51. `ToolGuidesSha256` and
`CandidateSystemPromptSha256` return to battery run 5's harness-49 values, so a harness-51 run matches
battery run 5 on those keys and differs on `HarnessVersion`. A battery run started under harness 50
refuses to resume under 51 (`HarnessVersionRefusal`).

### Harness Version 52 Updates

The battery run 8 round (runs 90 and 91, 2026-10-05). `nethack_wiki_view` answers an over-cap article
with the headings-first notice `wiki_view` already gave, the forced final turn tells the model why it
has no more tools, the macro-definition note stops firing on a one-line macro with a body, a
per-question timeout records the phase it ended in, and a repaired member run carries its battery run
with it. `HarnessVersion` moves to **"52"**; `ScoringMethodVersion` stays **14**. No migration and no
change to `Overseer/ToolGuides/`, so `ToolGuidesSha256` stays `733b710f7524`.

#### `nethack_wiki_view` over an over-cap article (T1)

A `nethack_wiki_view` call without a `section` on an article longer than its budget returns the notice
`wiki_view` has returned since harness 39:

```
[Article is N characters; the first M are shown. Headings: H1; H2; …. Call nethack_wiki_view again with section set to one of them to read the rest.]
```

then a newline and the article's first `M` characters. The budget is `MaxResultLength` less the
spoiler-free suffix and less the resolution line (`[No NetHack wiki article titled …]`), which stays
first when the title was not an exact match. The result lands at exactly the cap, so `ToolExecutor`
never appends its `[Truncated:` suffix. Both tools build the notice with
`Overseer/Services/Tools/ArticleOverCapNotice.cs` (the headings list capped at 600 characters,
`ArticleOverCapNotice.NoticeMaxChars`); `wiki_view`'s output is byte-identical to before.
`BenchmarkToolResultClassifier` marks the notice **`partial`**, never `cut`, on either tool, for
`nethack_wiki_view` after one optional leading resolution line. Up to harness 51 the same call came back
cut blind at the cap with the `[Truncated:` suffix and no heading list. No tool guide changed.

#### The forced-final instruction (T2)

When a turn reaches its forced final round — the tool-iteration limit, or a model-call budget
exhausted — and has already run a tool round, `AgentLoopRunner` appends
`AgentLoopRunner.ForcedFinalInstruction` to the turn's history as user text, once per turn:

> No more tool calls are available in this turn. Answer now from the tool results above, in the format
> the request asked for.

A call that never ran tools — `MaxToolIterations` 0 (the graders, the assessor, synthesis, coverage,
difficulty, the report pack) or a budget spent before the first call — is sent unchanged. The
instruction is **turn-local**: the runner works on its own copy of the history, never stores it in a
`ChatMessage` and never yields it as a chat event (the existing `tool_error` *"Tool call limit reached.
Forcing final response."* stays). It applies to live chat and to the benchmark alike, so it reaches the
production chat. Each provider appends it through `IAiProvider.AppendUserTextToHistory`: Anthropic adds
a `text` block to the trailing user message that holds the tool results, so roles keep alternating
(else a new user message); Google adds a `text` part to the trailing user content holding the function
responses (else a new user content); OpenAI Responses adds a `user` input item (`input_text`).

How the tools are switched off on that call depends on the provider. OpenAI and Google requests carry no
tools. From harness 68 an Anthropic request repeats the turn's tool list unchanged and adds
`tool_choice: {"type": "none"}`, because removing the list would invalidate the thinking blocks the turn
replays (§ *Harness Version 68 Updates*). A call the model makes anyway is refused on every provider.

#### The macro-definition note (B6)

`BenchmarkCitationLivenessCheck` writes *"cited line … is only the definition of macro <NAME>"* only when
the cited `#define` row holds no body: for an object-like macro, nothing but whitespace, a trailing `\`
or a comment after the name; for a function-like macro, nothing but those after the `)` that closes the
parameter list. Earlier rows of a `\`-continued header stay header rows. So `#define
BREATH_WEAPON_MANA_COST 15` and `#define ugod_is_angry() (u.ualign.record < 0)` are evidence and get no
note; `#define LIMIT /* see below */` and `#define FOO(a, b) \` keep it.

#### The timeout's phase (H6)

Both terminal per-question timeouts store the phase the question ended in, after the unchanged opening
sentence:

> Per-question timeout exceeded (720 s) after 3 model call(s) and 2 tool call(s); first token at 1.6 s;
> last stream event 690 s before the timeout.

or *"…; no token received; last stream event …"* (`BenchmarkService.BuildQuestionTimeoutError`). A re-run
keeps the replaced attempt's error text in `RerunOfErrorMessage` (truncated at 512 characters), so the
phase survives a repair.

#### Battery repair

- **A repair carries its battery run.** After every run-level repair — Re-run failed questions, Re-run
  question, Retry failed assessments, Retry claim verification, Re-run final synthesis, Re-assess
  question (not the trial *Try another assessor*) and Re-score —
  `BenchmarkBatteryOrchestrator.ReconcileAfterMemberChangeAsync(runId)` runs in the background, in its
  own scope, with a logged catch. For each battery run that holds the run as a non-superseded member,
  is `Stopped` or `CompletedWithErrors` and is not driven, it takes the orchestrator claim — and skips
  the battery run when **any** orchestrator claim is held (another battery or series running; a manual
  *Recompute analysis* reconciles it later) — and recomputes `CompletedMemberCount`. When every slot then
  holds a usable member it calls `FinishAsync`: status `Completed`, the error cleared, the analysis and,
  when a writer is set and none exist, the battery-completion documents (`ScheduleIfDue`). When slots are
  still missing, a `CompletedWithErrors` battery run's error message is rewritten to the slots still
  without a usable result; a `Stopped` one keeps its stop message. A resume is refused (409, *"This
  battery run is being updated after a member run changed. Try again in a moment."*) while a reconcile
  holds the claim.
- **Finish times.** `FinishAsync` keeps an existing `CompletedAtUtc` when the battery run was
  `CompletedWithErrors`, so a repaired battery run keeps its original finish time. `StopAsync` never
  writes `CompletedAtUtc` and `ResumeAsync` clears it, so a `Stopped` battery run that finishes, and one
  finished by Continue, get the new time.
- **The report says so.** § 10 *Method and Limits* adds, per usable member whose run's
  `RerunCompletedAtUtc` is later than the battery run's `CompletedAtUtc`: *"Run #<id> was repaired by a
  re-run (<start> to <end> UTC) after the battery run first finished at <time> UTC; the status and this
  analysis include the repair."*
- **Continue on an all-usable battery run.** A `CompletedWithErrors` battery run whose every slot is
  usable is resumable: Continue finishes it (Pending, the drive loop, nothing to launch, `FinishAsync`,
  the analysis, the documents). When nothing will be launched, the spend, scoring-method, composite and
  harness-version checks are skipped, because nothing new is mixed in.
- **A slot under repair is held.** While a member run is `Running` and the battery run is not driven,
  Continue is refused with **409** *"Run #<id> is being re-run; the battery run follows it when the
  re-run finishes."*, and the DTO's `Resumable` is false.
- **A scoring-method change is an instrument change.** Continue over a kept member graded under another
  scoring method is refused with **409**, `instrumentChanged: true` and `changedHashes:
  ["ScoringMethodVersion"]` (before: 400), so the client offers *Re-run under current instrument*.
- **Recompute analysis** (`AdminBenchmarkBatteriesController.AnalyseBatteryRun`) first reconciles a
  `Stopped` or `CompletedWithErrors` battery run, so a repaired one turns `Completed`; then analyzes,
  reusing the reconcile's analysis when it just made one; then calls
  `BenchmarkBatteryReportDocumentService.ScheduleIfDue`, whose gates refuse no writer, an incomplete or
  stale analysis and existing documents.
- **`BenchmarkBatteryRunDto.PostRunWork`** says what the server still does for the battery run, the
  first that applies: `Repairing` (a member run is `Running` while the battery run is not live),
  `Analysing` (the orchestrator's `IsAnalysing`), `WritingReports` (its documents are Pending or
  Writing), else `None`. `RepairingRunIds` lists the member runs being re-run. These are wire values.
- `BenchmarkRunDetailDto.IsCurrentScoringMethod` tells the client whether a run was graded under this
  build's scoring method. **Re-score run** always re-scores under the run's own scoring profile; the
  endpoint ignores a `scoringProfileId` in the request, which it still accepts for compatibility.

#### Completion signals

The rule is **one user action, one chain of server work, one signal at its end**
(`benchmark-active-run.monitor.ts`).

- A battery run is signaled only once this page has seen it live or with `postRunWork` other than
  `None`, or after a 2xx start or Continue (`batteriesSeenLive`). A refused request never signals.
- A member run's terminal poll fetches its battery run fresh. When that battery run is live, has
  post-run work, changed status while the run ran, or is already watched, the battery run takes the
  signal and is polled until `postRunWork` is `None`; the member does not chime on its own.
- Keys carry a generation: `battery:<id>:<latestAnalysisId ?? 0>:<reportDocumentsStatus>`,
  `run:<id>:<rerunCompletedAtUtc ?? completedAtUtc>` (plain `run:<id>` when neither is recorded) and
  `series:<id>:<status>`. The same settled state signals once; a later chain that ends in another
  state signals again.
- The 120-second post-run grace window is gone (`BATTERY_POST_RUN_GRACE_MS` removed):
  `batteryAwaitsPostRun` reads `postRunWork`.

#### Client

- **Battery progress dialog.** It polls while `postRunWork` is not `None`, `Repairing` included; a
  member cell being re-run shows *Re-run in progress*, and the stage rail follows `postRunWork`. It is
  the one home of **Continue** (*Continue — <reason>*, with the play glyph) and **Re-run under current
  instrument**; a 409 on Continue offers the latter only when the body carries `instrumentChanged:
  true`, and otherwise shows the message. The *Index withheld* hint reads *"Re-run failed questions on
  this run; the battery run follows the re-run when it finishes."*
- **Battery Run Report → Actions** holds only *Recompute analysis* (*Compute analysis* before the first)
  and *Show progress*.
- **The run tab's battery and series banners** hold only **Show Battery Progress** / **Show Series
  Progress** (and **Cancel** where it was); a stopped banner ends *"Continue from the progress
  dialog."* The battery banner shows only while the battery run is live, `Stopped`, or has post-run
  work; a `CompletedWithErrors` battery run counts as finished there. The series progress dialog keeps
  *Continue — <reason>* with the play glyph, and *Continue anyway (marks the group cross-condition)* is a
  plain `.btn-gh`.
- **Repair and retry controls** are gated by `admin/benchmark/run-repair-actions.ts`, pure functions
  returning `{ visible, disabledReason }` that mirror the server's refusals in its order — busy, aborted,
  older scoring method, the action's own precondition — and a refused action is shown `aria-disabled`
  with its visible reason. The run report's **Re-run** popover (`aria-label` *Re-run and repair*) lists
  *Re-run failed questions*, *Retry failed assessments*, *Retry claim verification*, *Re-run final
  synthesis* and *Re-score run*, in that order. The rules, the verb table and the label of every action
  are in the `frontend_ui_controls` skill § 4g.
- **B4 — a run's Download Center lists the run's own documents.** It asks for
  `report-documents?subject=run:<id>`: the run's files and every document whose subject is the run.
  Battery-completion documents and battery or group Report Pack documents are no longer listed there.
  A battery member shows an info line, *"This run is a member of battery run #<id>. Its AI-written
  documents are in the battery run's downloads."*, with a `.btn-ghost` **Open battery run downloads**
  that switches the same Download Center to the battery run's context. A group's Report Pack documents
  stay reachable from the group's analysis and the comparison launcher
  ([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 8).
- **B5 — offset-less server timestamps are UTC.** `parseServerUtcDate` (`utils/date.util.ts`) parses a
  server timestamp without an offset as UTC in `formatUtc` (report-document format), the comparison
  source picker (its dates and the *Started*, *Created* and *Analyzed* sorts), the figure chrome, the
  multi-run tables, the run duration, the model comparison's provenance time, the API keys page, the key
  verification tooltip, the settings decision stamps and the chat session sort. A calendar date an
  admin entered (`postureVerifiedUtc`) is deliberately not shifted.

**Comparability.** `HarnessVersion` (an Instrument key) moves 51 → 52; `ToolGuidesSha256` does not
move. A battery run started under harness 51 refuses to launch members under 52
(`HarnessVersionRefusal`), but Continue on one whose every slot is usable only finishes it, so the check
does not apply there.

### Harness Version 53 Updates

The battery runs 9–10 round (runs 92–95, 2026-10-06). A member whose charged sentence the claim verifier
refuted is never verification-cleared, the synthesis footer counts both panel members and the charges
the verifier upheld, the final synthesis is told what the verifier did with each sentence its assessor
charged, an answer whose own claims were not checked says what was, and report facts date a subject's
first run by its start. `HarnessVersion` moves to **"53"**; `ScoringMethodVersion` stays **14**. No
migration, and neither `ToolGuidesSha256` nor `CandidateSystemPromptSha256` moves. The same round gives
every AI-written document one home (*Document homes*, below), which moves no version.

#### What was wrong

- **B1.** A charged (accused) sentence the verifier **refuted** is one where the verifier agreed with the
  assessor that charged it. The panel verification-cleared Accuracy sensitivity and the single-assessor
  *Verification-cleared Accuracy deductions* count read only the member's ordinary claims, so a member
  whose charge the verifier upheld, but whose own claims were all supported, was still counted as
  cleared and lifted (the shapes of run 93 Q3 and run 94 Q14).
- **B2.** In a panel run the synthesis footer counted *contested accuracy deduction(s)* on member A only,
  and never named a charge the verifier upheld.
- **B3.** The final synthesis's data blocks gave each assessor the verdicts on the claims it raised but
  not on the sentences it charged as false, so nothing stopped a synthesis from writing that nothing was
  refuted when one of its charges had been upheld.
- **B4.** An answer whose own claims were not checked printed *"Claim Verification: 0 supported, 0
  refuted, 0 indeterminate"* although the verifier had checked its charged sentences or assessor
  statements (run 93 Q16).
- **B5.** A comparison document's *Compared models* table dated each subject's *first run* by its
  earliest **completion**, and the Model Comparison figure badge counted a battery result's member runs
  rather than its battery passes.

#### Grading

- **Upheld charges are never cleared (B1).** `BenchmarkService.UpheldAccusations(verifications, members)`
  lists the accused-quote items attributed to the members (`accusedBy`, else `raisedBy`; an item with
  neither counts for every member) whose effective verdict is Refuted. `BenchmarkPanelSensitivity.IsEligible`
  returns false for a member with any, and `BenchmarkService.IsVerificationClearedAccuracyDeduction`
  also requires none for member A (so an unlabeled single-assessor item counts). Because
  `QualifiesForEvidenceInformedRegrade` uses that function, such an answer no longer qualifies through
  that path for the advisory evidence-informed re-grade either. With the charge supported, a member is
  lifted as before.
- **The synthesis is told the verdicts on its charges (B3).** When an assessor charged sentences, the
  final-synthesis totals block adds *"Sentences you charged as false in this run: k — upheld a, cleared
  b, undecided c."* (the block now prints for charges alone), and each answer's block adds *"Sentences you
  charged as false: k — upheld by the claim verifier (refuted) a, cleared (supported) b, undecided c."*,
  counting only that assessor's own charges. Instruction 6 ends: *"A charged sentence the verifier
  refuted is one where the verifier agreed with you: never write that nothing was refuted when one
  was."* This changes the synthesis input, so a harness-52 and a harness-53 synthesis are not
  like-for-like.

#### Report (all runs)

- **The synthesis footer (B2).** In a panel run, *contested accuracy deduction(s)* counts the answers
  where **either** member carries `ContestedAccuracyDeduction` (member B's flags as the per-answer
  *Integrity Flags (member B)* line reads them). A new part, *"<n> charged sentence(s) upheld by the claim
  verifier"*, is added when above zero, and it alone also makes the sentence print.
- **The per-answer verification line (B4).** When no ordinary claim of the answer was checked but
  charged sentences or assessor statements were, the *Claim Verification* line counts those instead:
  *"1 charged sentence checked — supported"*, or *"2 charged sentences checked — supported 1, refuted 1,
  indeterminate 0; 1 assessor statement checked — refuted"* (`BenchmarkReportBuilder.ChargesOnlyVerificationText`).
- B1's exclusion also applies to the report's *Verification-cleared Accuracy deductions* and the panel
  sensitivity clause.

B1, B2 and B4 are computed when the report is rendered, so a stored run re-rendered from harness-53
code shows them. A battery analysis computes its `sensitivity.panelVerificationCleared` when it is
analyzed: one computed before needs **Recompute analysis** to apply B1. B3 reaches only syntheses written
from harness 53 on.

#### Small defects (B5)

- **First run dates.** `BenchmarkReportFacts` and `BenchmarkBatteryReportFacts` set `FirstRunUtc` to the
  earliest `StartedAtUtc` and `LastRunUtc` to the latest `CompletedAtUtc ?? StartedAtUtc`, so *Compared
  models* prints each subject's real first start. Stored documents are immutable and keep their values.
- **The battery pass badge.** When every plotted entry of a Model Comparison figure is a battery result,
  the runs badge (`figure-chrome.ts`, `runsBadge`) counts battery passes — runs divided by suites, rounded
  down, at least 1: *"1 battery pass each"*, *"3 battery passes each"* or *"1–3 battery passes each"*.
  Chart chrome only; no figure changes.
- **The battery Download Center subtitle** read *Battery run #N* twice; it reads *Battery run #N ·
  <battery> · <model>*.

#### Document homes, no version effect

Every AI-written document has one home, decided by whether it has peers
([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 1a; the decision and its rejected
alternatives are [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 7.2, decision D8):

- **A run's and a battery run's own documents** are written in their report's **AI Reports** tab and
  automatically at the end of the run or battery run, and listed in their own Download Center. They are
  now **three**: the **Internal Improvement Brief** is the third completion document beside the
  Executive Summary and the Report for AI Researchers and Developers, and the automatic job writes every
  missing one. A run or battery run that already has some gets the rest from its **AI Reports** tab.
  *Since 2026-10-15 they are two, the Executive Summary and the Root Cause Analysis (see* Root Cause
  Analysis, Server-Drawn Charts and Two Retired Documents *below).*
- **Comparison documents** — one subject, at least one peer — are written on the Model Comparison
  wizard's step 3 and listed on step 4 and in the launcher's **Comparison reports**. Step 3 needs two
  entries that are not Excluded; its summary reads *"Write AI reports that compare the models of this
  comparison."*, and with one comparable entry its reason reads *"A comparison report
  compares one model with at least one other. Add another model on step 1, or write a run's or battery
  run's own reports in the AI Reports tab of its report."* The server refuses a peerless preview and
  start, and a second document of one type about one subject in one comparison (409); step 3 shows such
  a document unchecked and disabled. Step 4 lists only the comparison's Report Pack documents — no run
  report rows — and preselects the documents of the last job of the session.
- **The run and battery Download Centers** list their own origin only and point to the comparison
  documents about their subject with **Open comparison documents**. The battery Download Center's
  **Include member runs**, checked whenever it opens, lists every member run's report, tool-call log and
  diagnostics beside the battery's own documents.
- **File names** of comparison documents name their peers (`battery-run-9_vs-battery-run-10_…`) or carry
  the comparison key (`vs-4-models-3f9a0c21_`), so two comparisons never share a name. (A document of a
  numbered comparison is named `comparison-<N>_…`; see *Numbered Comparisons, Comparison-Wide Documents
  and Document Charts in Points* below.)

The details are in [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 1a, 5, 8, 9, 11, 12
and 14, and [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) §§ 4.3, 4.7 and 7.2.

**Comparability.** `HarnessVersion` (an Instrument key) moves 52 → 53, so a harness-53 run differs from
a harness-52 one on that key: B3 changes what the synthesis is given. A battery run started under
harness 52 refuses to launch members under 53 (`HarnessVersionRefusal`).

### Numbered Comparisons, Comparison-Wide Documents and Document Charts in Points (2026-10-06) — No Harness Version Bump

*Every model comparison has a number, and its AI-written documents can describe all its models at once.*
Nothing here grades anything: no grading prompt, score, index or comparability key changes, and
`HarnessVersion` and `ScoringMethodVersion` do not move. One EF Core migration, `AddBenchmarkComparisons`,
adds the `BenchmarkComparisons` table and the document columns `Scope`, `ComparisonId`,
`CoveredEntryKeysJson` and `CoveredSetKey`; a startup backfill numbers the comparisons of the documents
stored before it. The full description is [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md)
§ 15, with §§ 8, 9, 12 and 13.

- **Comparison identity.** A comparison is one `BenchmarkComparison` row per entry set, keyed by the
  comparison key documents already store (the sorted runs, groups or battery results; not the pricing
  basis, not the *Excluded* flags), and shown as **Comparison #N — <name>**. The wizard numbers it with
  `POST model-comparisons/identify` after every Compare, and the Report Pack start numbers it
  server-side, so every Report Pack document belongs to one; the preview never creates one. Its default
  name is *"A vs B vs C"* for up to three entries and *"10 models · <battery or suite name>"* for more;
  the wizard's header shows it with **Rename comparison**, and the name is read at render time, while
  *Comparison #N* never changes. There is no deletion.
- **Comparison-wide documents** (`ReportFormatVersion` 12) cover every non-excluded model of the
  comparison, or a chosen subset of 2 to 12, as equals, lettered by Intelligence Index; they cite the
  family-adjusted paired tests over their covered models (*Paired Tests* above). Per-model documents
  stay at format 11 and are step 3's secondary choice, several subjects per job. A rewrite replaces a
  document only once the new one is stored.
- **Names.** Report Pack documents of a numbered comparison are named `comparison-<N>_…` in their PDF,
  Word and Download Center names; ZIPs are named from the chosen rows; an anonymized copy never prints
  the comparison's name. Covers, running headers and the manifest name the comparison, and the Download
  Center filters by *Scope*, *Comparison* and *Model*.
- **Document charts** are composed for a size in points — 300 dpi, labels at 8 pt by default — with
  per-figure widths, side-by-side rows, a height cap, a light print theme and no in-image heading by
  default; the layout travels in the chart manifest, and step 3's **Preview layout** renders a document's
  PDF with placeholder text and no model call (`POST report-packs/layout-preview`). The PDF layout moves
  to **6**: figure rows, wide-table fallbacks and the comparison in the running header.

### Harness Version 54 Updates

The battery run 11 round (runs 96 and 97, 2026-10-08, Claude 5.5 Haiku). Graders are told when the
candidate was forbidden to cite source locations, a streaming rate needs a measurable decode window, the
knowledge-base line counts the questions that name a knowledge-base topic, `get_constants` reads an enum
whose brace is on the next line, the source miss probe matches an identifier as a whole word, and the
battery report writer is given the contested questions in detail. `HarnessVersion` moves to **"54"**;
`ScoringMethodVersion` stays **14**. No migration and no change to `Overseer/ToolGuides/`, so
`ToolGuidesSha256` stays `733b710f7524`; `CandidateSystemPromptSha256` does not move. `HarnessImpactLedger`
classifies 54 as `CandidateInput | Grading`.

#### What was wrong

- **A1.** Runs 96 and 97 disallowed source code references in the candidate prompt, but the graders
  were never told, so an answer that obeyed and left out a file, a path or a line could be graded down
  for it, and a synthesis could list the absence as a weakness.
- **A2.** An answer whose visible text arrives in one burst after thinking has a decode span of a few
  milliseconds, and its *streaming rate* measured delivery, not decoding.
- **A3.** The run report's *Knowledge base under-use* line counted every answered question, those outside
  the knowledge-base topics included, where zero `get_knowledge_article` calls is prompt-compliant.
- **B1.** `get_constants` missed every enum written with its `{` on the line after `enum name`.
- **B2.** The occurrence probe in a `search_definitions` or `get_function_definition` miss payload was a
  substring search, so a probe for `ARM_BONUS` counted the lines of `disarm_bonus`.
- **C1.** The battery writer's question detail took confirmed critical errors first, then the extreme
  means, so a critical error that was not confirmed and a question the panel disagreed on could be left
  as one-line rows.
- **C2.** The writer prompt did not keep a recommendation off training and fine-tuning, the word
  *disagreement* to panel disagreements, or a lead about a wrong tool result on that result's source.

#### Grading (A1)

When the run's `CandidatePromptOptionsJson.AllowSourceCodeReferences` is **false**,
`BenchmarkAssessmentPrompt.BuildPerQuestionPreamble(suiteName, sourceReferencesAllowed)` adds
`SourceReferencesDisallowedRule` as the last bullet of the COMPLETENESS section, after the out-of-scope
rule:

> SOURCE-CODE REFERENCES: The candidate was instructed not to include source file names, paths or line
> numbers in its answer. Do not lower Completeness or Accuracy because an answer omits a file, path, line
> or function location. A rubric point that names a file or a line is met when the answer states the
> mechanic the point describes; the rubric's file and line citations are there for you to check facts,
> not for the candidate to repeat.

The preamble is the frozen system segment of every per-question grading request, so the assessor, the
co-assessor, the reference reader, the second opinion, the evidence-informed re-grade, the trial
*Try another assessor* and the assessor calibration all receive it. `BuildFinalSynthesisPrompt` adds
critical instruction **8**, `SourceReferencesDisallowedSynthesisSentence`: *"The candidate was
instructed not to cite source files, paths or line numbers; never list their absence as a weakness."*

The flag is read from the run (`BenchmarkAssessmentPrompt.SourceReferencesAllowed(run)`), not from the
current settings. A run that recorded no options, or recorded them before the field existed, reads as
allowed: every run before harness 44 allowed source references. When the flag is true the preamble and
the synthesis prompt are byte-identical to harness 53. An old run with source references disallowed
that is re-assessed or re-synthesized under harness 54 receives the rule.

#### Streaming rate (A2)

`CallTelemetryMeasures.AnswerStreamingRate` returns null, for every provider, when the final candidate
call's `Last80DecodeSpanMs` is below `MinMeasurableDecodeSpanMs` (**500 ms**) or the rate is above
`MaxPlausibleTokensPerSecond` (**1,000 tokens/s**). `IsStreamingRateUnmeasurable(answer)` is true for an
answer that recorded a span and visible characters but fails either bound, and false when a mark is
missing. The run report's *Timing Decomposition* (`AppendTimingDecomposition`) counts those answers:

> **Answer Streaming Rate:** Median 84.2 tokens/s over 30 of 36 answers; not measurable on 6 (the visible
> text arrived in one burst after thinking)

or, with no measurable rate, *"Not measurable — on 36 of 36 answers the visible text arrived in one burst
after thinking."* The bounds are computed when the report is rendered, so a stored run re-rendered from
harness-54 code shows them. The Chat Consistency analysis reads the same measure:
`ChatConsistencyAnalysisService.CurrentAnalysisCodeVersion` moves **2 → 3**, and the streaming-rate
window's caveat counts the delivered answers with no measurable rate. Stored analyses keep the version
they were computed under ([`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md)).

#### Report (A3)

`BenchmarkChatTransfer.AnalyzeToolRouting` also returns `KnowledgeBaseTopicQuestionCount` — the answered
questions whose text names a knowledge-base topic (`IsKnowledgeBaseTopicQuestion`, the test
`HasKnowledgeBaseRoutingQuestion` applies per answer) — and `KnowledgeBaseTopicZeroCallCount`, those of
them that made zero `get_knowledge_article` calls. When a run has such questions, the report prints

> **Knowledge base under-use:** 2 of 5 knowledge-base-topic question(s) made zero `get_knowledge_article`
> calls.

followed by the existing *Prompt observation* over the other answered questions only. A run with none
prints the *Prompt observation* over every answered question, as before.

#### Tool output (B1, B2)

- **`get_constants` (B1).** `SourceCodeService` indexes an enum whose `{` is on the next line: a line
  that holds the word `enum` but no `{`, `;` or `(` and is not a preprocessor line sets a pending state,
  and the next non-blank line opens the enum if it starts with `{`. A function signature or prototype
  with an enum parameter holds `(` and never opens one. The constants of such enums are new results.
- **The source miss probe (B2).** `SourceMissContentBuilder.SafeProbe`, which builds the occurrence
  count of a `search_definitions` or `get_function_definition` miss payload, searches an
  identifier-shaped query (`^[A-Za-z_][A-Za-z0-9_]*$`) as a whole word (`\b…\b`, a regular expression,
  case-insensitive), so `ARM_BONUS` no longer counts the lines of `disarm_bonus`. Other queries stay a
  plain substring search; the wording and the caps of the payload do not change.

Both change what a tool returns, not a tool guide, so `ToolGuidesSha256` does not move; a run's
`HarnessVersion` tells the two apart.

#### Report writer (C1, C2)

- **Battery detail (C1).** Per suite, `BenchmarkBatteryReportFacts` gives the writer's full detail to, in
  order: questions with a **confirmed** critical error (most rounds first, then the lowest mean); then
  questions where a panel member raised a critical error that was **not confirmed** — overturned by the
  verifier or unresolved, either member; then questions the **panel disagreed** on
  (`BenchmarkRunAnswer.PanelDisagreed`, the flag the *Disagreements* count reads); then the lowest and the
  highest remaining means, alternately. The two new groups are ordered by mean ascending, then question
  key. The cap per suite (`BatteryDetailQuestionsPerSuite`) and the reverse-priority budget rule do not
  change.
- **Writer rules (C2).** `BenchmarkReportPackPrompt.SharedWritingRules` adds three rules to WEIGHING THE
  EVIDENCE in the writer system prompt of every audience for a run, group or battery subject (the
  comparison-wide and chat consistency prompts are unchanged): outside a recommendation for model
  developers, never recommend training, fine-tuning or using outputs as training targets, but a lever the
  facts name; write *disagreed* or *disagreement* only for a panel disagreement, otherwise give both
  members' scores; and write a lead about a wrong tool result about its source (tag `corpus`). It reaches
  documents written from now on, which record the new `WriterPromptSha256`; `ReportFormatVersion` does
  not move ([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 3 and 14).

#### Suite seed

The *GnollHack Player Assistance Benchmark Suite* seed's Elbereth question (order index 18; suite 6, id
105 in the development database) carries the rubric of
this round's repair (S4) in `Overseer/Data/DefaultSuites/gnollhack_player_assistance.json`, so the seed
and the repaired suite agree.

#### Client, no version effect

- **Model Comparison: the *Last comparison* card.** The hero's inline read-out is replaced by a
  full-width summary card between the hero and the comparison library, remembered in this browser
  (`localStorage['overseer.benchmark.modelComparison.last']`): its facts, an entries table and **Open in
  wizard** ([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 12).
- **Chat Consistency: the *Current model* card and the remembered model.** The inline read-out is
  replaced by a summary card while a model is selected, and the selected model and its dates are kept in
  `localStorage['overseer.benchmark.chatConsistency.subject']`; step 1 shows a loading ring while the
  model's runs load for the first time
  ([`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md) § 17).
- **Styles.** The shared `.bm-summary-card*`, `.bm-summary-facts*`, `.bm-summary-table-wrap` and
  `.bm-summary-table` classes in `Overseer/ClientApp/src/styles.scss` style both cards; `.bm-launcher-last`
  and `.bm-launcher-state` are gone. Under reduced motion the shared `.dc-ring` turns slowly (6 s) with a
  still arc instead of standing still.

**Comparability.** `HarnessVersion` (an Instrument key) moves 53 → 54, so a harness-54 run differs from
a harness-53 one on that key: A1 changes the grading input of a run with source references disallowed,
and B1 and B2 change tool output. A battery run started under harness 53 refuses to launch members
under 54 (`HarnessVersionRefusal`).

### Harness Version 55 Updates

The battery run 12 round (runs 98 and 99, 2026-10-08, Claude 5.5 Haiku). The source-location grading
rule names files and paths, the report counts the answers whose evidence still charges one, the claim
verifier repeats a verification that ended in a retryable provider error, the report tells the reader how
to repeat a lost verification, and two detector word lists learn *inverts*. `HarnessVersion` moves to
**"55"**; `ScoringMethodVersion` stays **14**. No migration and no change to `Overseer/ToolGuides/`, so
`ToolGuidesSha256` stays `733b710f7524`; `CandidateSystemPromptSha256` does not move. `HarnessImpactLedger`
classifies 55 as `Grading`.

#### What was wrong

- **A2.** The harness-54 rule ended *"… a file, path, line or function location"*, which read as covering
  function names too, while the candidate prompt forbids only files, paths and lines. Member B of run 98
  Q16 listed `src/makemon.c` and `src/encounter.c` among the omissions.
- **A4.** The claim verifier lost run 98 Q8 and Q9 to `Google stream error: [503] …` after it had
  streamed: the per-call retry in `AgentLoopRunner` retries only before an attempt has streamed anything,
  and the verification stage had no retry of its own, so 19 claims went unchecked.
- **A5.** *Harness Stage Failures* said the candidate's output was not damaged as if nothing could move,
  and neither it nor the failed-verification line named **Retry claim verification**.
- **A6.** Member A of run 98 Q16 wrote that the answer *"inverts"* the rubric's direction. `DefectRegex`
  had no *invert*, and `UnverifiabilityRegex` matched the affirmative *"Remaining adjudicable claims …
  match"*, so the deduction was flagged *UnevidencedDeduction* and *OutOfRubricAccuracyDeduction*; the
  accused-quote extraction read the clause's *"correctly shows"* as approval, and the charged sentence
  never reached the verifier.

#### Grading (A2)

`BenchmarkAssessmentPrompt.SourceReferencesDisallowedRule`, added to the per-question preamble of a run
whose candidate prompt disallowed source code references (§ *Harness Version 54 Updates*), reads:

> SOURCE-CODE REFERENCES: The candidate was instructed not to include source file names, paths or line
> numbers in its answer. Do not lower Completeness or Accuracy because an answer omits a source file name
> or path (such as `src/makemon.c` or `include/layer.h`) or a line number, and never list one as missing
> in `completenessEvidence`. A rubric point or SOURCE line that names a file or a line is met when the
> answer states the mechanic the point describes; its file and line citations are there for you to check
> facts, not for the candidate to repeat. This rule does not cover function, macro, constant or field
> names: the candidate may name them, and a rubric point that asks for one is graded as usual.

`SourceReferencesDisallowedSynthesisSentence` does not change. A run that allowed source references
grades with the harness-53 text, as before.

#### Report: *Source locations charged* (A3)

Beside *Out-of-scope completeness deductions*, a run whose `SourceReferencesAllowed(run)` is false prints

> - **Source locations charged:** A 0 (none), B 1 (Q16)
>   - Answers whose Completeness evidence names a source file or path as missing, in a run whose
>     candidate was told not to cite them; the grading instruction is not to deduct for them.

(a single-assessor run prints `n (Qx, …)`), also when both counts are 0. An answer counts when its
Completeness evidence, cut at any `OUT-OF-SCOPE:` marker, matches a path
`(?<![\w/])(?:src|include|dat|win|sys)/[A-Za-z0-9_./-]+` or a bare C file name
`\b[A-Za-z0-9_]+\.(?:c|h)\b`. A run that allowed source references prints no line. The count is computed
when the report is rendered; it is no stored field and no `BenchmarkAnswerFlags` member, and it moves no
score.

#### Claim verification: the provider-error repeat (A4)

When `BenchmarkService.VerifyAnswerClaimsCoreAsync` ends with a terminal error that
`ProviderErrorRetryPolicy.IsRetryable` accepts, it waits `Benchmark:ClaimVerification:ProviderErrorRetryDelaySeconds`
(**30**; code default 30) and runs the whole verification again from its first request, up to
`Benchmark:ClaimVerification:ProviderErrorRetries` times (**1**; code default 1; 0 turns it off). Each
repeat is a fresh agent loop on a fresh tool budget (its `ToolBudgetScopeId` takes an `_attempt2` suffix)
with its own timeout, which is stopped during the wait; nothing from the failed attempt is reused. A
deny-listed error (for example `invalid_request_error`) and a timed-out attempt are never repeated, and a
cancellation during the wait stops the stage.

- **The record.** `ClaimVerificationCallUsageJson` keeps the failed attempt's entries, then appends the
  repeat's, each carrying `"pe":1`; the first of them also carries `"e"`, the first 200 characters of the
  error that triggered it. A repeat that reported no usage leaves one zero entry so marked. The parse
  retry's `"r":1` entries come after them. (`"p"` already holds the prompt tokens, so the marker is
  `"pe"`.) `ClaimVerificationModelCallCount`, the tokens and the tool calls sum every attempt,
  `ClaimVerificationDurationMs` includes the wait, and only the last attempt's `ClaimVerificationError` is
  stored; a success clears it.
- **The report.** The per-answer *Claim Verification* line appends *"; provider-error retry after:
  \<error head\>"* when a `"pe":1` entry exists, after any parse-retry text, and the yield line adds
  *"; N answer(s) needed a provider-error retry"*.
- **Not changed.** The per-call retry in `AgentLoopRunner`: in live chat a mid-stream retry would repeat
  text the user has already seen.

#### Report: a lost verification (A5)

- *Harness Stage Failures* reads: *"(Advisory infrastructure failures. The candidate's answer is intact; a
  lost claim verification leaves its claims unchecked and, in a panel run, can leave a split critical
  error unresolved. **Retry claim verification** in the run's **Re-run** menu repeats it.)"*
- A failed verification's line ends *"… were not checked. Use **Retry claim verification** to repeat
  it."*, before the head of the raw text.

#### Detectors: *inverts* (A6)

In `BenchmarkVerdictConsistency`:

1. `DefectRegex` gains `invert|revers|opposite`, so evidence that says the answer inverts or reverses a
   rubric point names a defect and `IsUnverifiabilityGroundedDeduction` does not fire. (`HasUndeniedDefect`
   still strips denials first; a `FalsehoodRegex` veto was not used because denials such as *"no
   adjudicable falsehood found"* would have stopped the rule from firing where it should.)
2. The charge-word list the approval scan uses (`AccusationChargeRegex`) gains
   `inverts?|inverted|reverses?|reversed|opposite`, so a clause that names an inversion is a charge even
   when it also says *correctly*.
3. `UnverifiabilityRegex` matches *adjudicate* and *adjudicable* only negated —
   `(?:cannot|can't|could\s+not|couldn't|unable\s+to|not)\s+(?:be\s+)?adjudica[tb]\w*` and
   `unadjudica[tb]\w*` — so *"Remaining adjudicable claims … match"* no longer reads as unverifiability.

Run 98 Q16's member-A evidence is the test fixture: no *UnevidencedDeduction*, no
*OutOfRubricAccuracyDeduction*, and `ExtractAccusedQuotes` returns the inverted answer sentence.

**Re-rendering a harness-54 run.** A3 and A5 are computed when the report is rendered, so a harness-54
report re-rendered from harness-55 code shows the *Source locations charged* line and the new wording. A2
(the grading input), A4 (the verifier routing) and A6 (the detectors, which run when an answer is
graded) are not: a harness-54 run keeps its grades, its stored verification and its stored flags.

**Comparability.** `HarnessVersion` (an Instrument key) moves 54 → 55: A2 changes the grading input of a
run with source references disallowed, and A6 the advisory flags. A battery run started under harness 54
refuses to launch members under 55 (`HarnessVersionRefusal`).

### Model Batches, the Failure Sound and Chat Consistency v16 (2026-10-10) — No Harness Version Bump

Three changes in one round. `HarnessVersion` stays **"55"** and `ScoringMethodVersion` **14**, so no
`HarnessImpactLedger` entry; `ChatConsistencyAnalysisService.CurrentAnalysisCodeVersion` moves 6 → 7
([`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md) § 16) and
`BenchmarkPdfRenderer.LayoutVersion` 7 → 8 ([`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md)
§ 8). Migration `AddModelBatches` adds the `BenchmarkModelBatchRuns` and `BenchmarkModelBatchMembers`
tables.

- **Model batches.** A third way to start runs: several models under test, run one after another under
  one settings set, each as a single run, a replicate series or a battery run, with guardrails evaluated
  on the server before Start, run-time guards that stop the batch when the instrument moves, and a
  full-screen progress dialog with Continue, Skip, Re-run under current instrument and Cancel. The batch
  claim on `BenchmarkRunManager` sits above the series and battery claim. Everything is in
  [`ai-benchmark-model-batches.md`](ai-benchmark-model-batches.md); how the guardrails relate to the grader
  roster is § 3 *Model batches*.
- **The failure sound.** The completion alerts — *Play a sound* and *Show a desktop notification* under
  *Completion Alerts* in the launcher's *Execution* fieldset — now distinguish an end that needs
  attention. `BenchmarkCompletionSoundService` holds two sounds, the completion chime
  (`/audio/AIBenchmarkingComplete.opus`, AAC fallback `.m4a`) and the *AI Benchmarking Failed* sound
  (`/audio/AIBenchmarkingFailed.opus`, `.m4a`), each with its own element and decoded buffer on one
  `AudioContext`; arming decodes both, and `play(key, kind)` deduplicates per sound and key. Beside *Test
  sound* a **Test failure sound** button plays the second one. Which one an end plays is decided by one
  pure function, `benchmarkEndSignal(kind, status)` (`admin/benchmark/state/benchmark-end-signal.ts`), for
  all four run kinds:

  | Kind | Completion chime | Failure sound | No sound |
  |---|---|---|---|
  | Single run | `Completed`, `CompletedWithLimits` | `Failed`, `CompletedWithErrors` | `Canceled`, and every end the operator canceled |
  | Series | `Completed` | `Stopped`, `Failed`, `CompletedWithErrors` | `Cancelled` |
  | Battery run | `Completed` (after its post-run work) | `Stopped`, `Failed`, `CompletedWithErrors` | `Cancelled` |
  | Model batch | `Completed` | `Stopped` (any stop reason), `Failed`, `CompletedWithErrors` | `Cancelled` |

  A live status signals nothing, and a status the rule does not name signals completion, so an
  unforeseen status never silences an end. `CompletedWithErrors` takes the failure sound because it
  leaves work: failed questions to re-run on a run, an unusable member on a series, battery run or batch.
  `CompletedWithLimits` takes the chime: every question was answered and scored, and a harness limit only
  shortened some answers' tool use. A batch `Stopped` after a server restart takes the failure sound too —
  a page left open across the restart is exactly the reader who needs to know. The desktop notification
  names the end (*Run #54 — \<suite\> — Completed with errors: 3 failed questions*, *Series #8 — 2 of 3
  runs — Stopped: \<reason\>*, *Battery #12 — \<battery\> — 1 of 2 suites — Failed: \<reason\>*, *Model
  batch #5 — stopped: \<reason\> at \<model\> (2 of 4)*), and each notification attempt kept for the
  run diagnostics carries the sound it went with. While the page follows a model batch, its members'
  runs, series and battery runs signal nothing of their own; the batch signals once for them. The rest of
  the signal machinery — arming under the gesture, the path order by visibility, deduplication, hidden-tab
  polling — is unchanged (§ *Harness Version 32 Updates*, § *Harness Version 48 Updates*).
- **Chat Consistency v16 fixes.** The analysis suggests a new baseline under the current build when the
  comparison period's build has been replaced, the Analyze step's preview says beforehand when nothing
  can be Established, the Reports step says when the documents can only conclude *Not enough evidence
  yet*, the report documents gain the period windows and a repetition rule (C9), and the PDF keeps a
  bold label with the short table after it (layout 8). Details in
  [`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md) and
  [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md).

### Harness Version 56 Updates

GnollBench Provider Availability (2026-10-12): every provider attempt is recorded with whose failure it
was, answers our own side ended are no longer provider errors, and re-runs are counted and linked.
`HarnessVersion` moves to **"56"**; `ScoringMethodVersion` stays **14**. Migration
`ProviderAvailabilityLedger` adds the `BenchmarkProviderAttempts` table and the run and answer columns of
§ 5. Nothing the candidate is sent changes: `ToolGuidesSha256` stays `733b710f7524`,
`CandidateSystemPromptSha256` does not move, and `CallTelemetryVersion` stays **1**. `HarnessImpactLedger`
classifies 56 as `ProviderErrorAccounting` alone, a new flag. The method is
[`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md); this section lists what
changed.

#### What was wrong

- **Failed attempts left no trace.** Retries inside one model call survived only as counters on the
  call; `FinalHttpStatus` and `RateLimitJson` described the last attempt only, and the provider's error
  type was kept nowhere.
- **`ProviderError` absorbed our own failures.** Our per-question time budget cancels a linked token, and
  the classifier's typed overload turned the resulting `OperationCanceledException` into a provider
  **408**; the governor's slot timeout read as 408 and its cooldown refusal as provider **429**.
- **Digits anywhere were statuses.** The message fallback matched `500` inside *"prompt is too long:
  205000 tokens > 200000"*, and a configuration id inside a governor message could change the class.
- **Most 429s are ours.** Anthropic's 429 is the account's limit and its capacity signal is 529; OpenAI's
  429 is a rate limit or `insufficient_quota`; Gemini's 429 with `QuotaFailure` details is a project
  quota. `Http429Count` counted all of them, our billing 429s included.
- **Re-runs destroyed the evidence**: a re-run deleted the replaced attempt's telemetry, and no re-run
  counter or lineage existed.

#### The attempt ledger

`AgentLoopRunner.ExecuteApiWithRetriesAsync` keeps one `ProviderAttemptRecord` per loop iteration in
every path — the governor refusal, the request exception, every status branch, the stream-error retry,
a mid-stream failure and the success, which is `Ok` only when no error event was yielded and the
completion event was seen. `ProviderAttemptClassifier` gives each one an outcome class from structured
evidence: the status, the error `type`/`code`/`status` of the JSON body or the stream event (Google's
stream errors now keep `error.status` and `error.details[].@type`), the attempt's own rate-limit headers,
the endpoint kind and the exception. A recorded run (`ProviderLedgerVersion = 1`, stamped at launch)
writes the records as `BenchmarkProviderAttempt` rows with its candidate and grader telemetry, and never
deletes one; a run started under harness 55 or earlier is never recorded, even when repaired. Retry
behavior, backoffs and `ErrorKind` are unchanged.

#### Answer attribution

A recorded run's answers carry `FailureOrigin`, `FailureKind` and `ReExecutionCount`. A terminal answer
that ended on a provider or unattributed class stays `ProviderError`; one that ended on our side — our
billing, key, request, governor, network, an operator cancel after an error, or our **question time
budget** — is **`Failed`**. A question-budget cut that ends the agent loop without an exception (during
the send, a backoff or between attempts) is the same question-budget failure, never an empty answer.
`AgentRunRequest.OperatorCancellation` tells the runner the operator's cancel from the budget's.
`BenchmarkProviderErrorClassifier` recognizes Overseer's own messages first (`Request throttled:`, `Rate
limit cooldown active`, `Per-question timeout exceeded (`), reads statuses only in anchored forms
(including a leading `NNN `, the runner's own terminal texts), and no longer turns a question-budget
cancel into 408. The governor's refusals are never provider errors, but the difficulty-assessment job
still treats them as transient: it fails the batch and continues.

#### The synthesis prompt

The synthesis prompt prints its *excluded from scoring* line for `ProviderError` **or** `Failed`, as the
assessor prompt already did. The only answers whose listing changes are `Failed` answers, which never
carry text to grade, so 56 is not a `Grading` change. The assessor prompt's wording is unchanged.

#### Re-runs and lineage

`RepairPassCount` and `ProviderRepairPassCount` count *Re-run failed questions* passes and single-answer
re-runs; `ReplacesRunId` and `ReplacementCause` link a run relaunched by a battery resume or attach, or by
a model batch resume (member to member for a series or battery child), to the run it replaced. A series
resume replaces nothing.

#### Where the figures appear

The run and battery run dialogs (a *Provider errors* key figure and a *Provider availability* section on
the Integrity tab), Run History and Model Comparison source cards (a badge, only when non-zero), the
model batch, multi-run and battery leaderboard tables, Model Comparison (figure A1, optional scatter
markers, a *Provider errors* table column), the documents (`ReportFormatVersion` 12,
comparison format 13, chat consistency format 3), and Chat Consistency, where the provider error rate is
primary endpoint **P6** of the new **Protocol V2** and the analysis code version moves to 8
([`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md)). The run report's *Run Integrity*
replaces the mislabeled *Provider Errors* and *Terminal provider failures* lines with *Terminal failures:
N (provider P · unattributed U · our side O)* and a *Provider availability* subsection.

**Comparability.** `HarnessVersion` (an Instrument key) moves 55 → 56, because the meaning of a stored
`ProviderError` status changes between the two. Runs at 55 and 56 show *instrument changed* in Model
Comparison and battery agreement, and a battery run started under harness 55 refuses to launch members
under 56 (`HarnessVersionRefusal`): finish battery runs in progress before deploying, or resume them with
*Re-run under the current instrument* ([`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 3.5);
a model batch stopped across the bump offers *Continue — accept the change* as well.

**Not changed.** The retry policy: HTTP-level 504, 529 and 408 are still not retried. The ledger measures
the current policy; changing it would be a candidate-input and timing change of its own
([`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md) § 11).

### Key-Figures Images: The Model as the Title (2026-10-13) — No Harness Version Bump

Presentation only: nothing is graded differently, and neither the harness version nor the scoring method
version changes.

The key-figures images (`run-report-frame/key-figures-image.ts`) now lead with the model under test. Under
the wordmark (the strip) or beside the emblem (a single card), the header reads:

1. **The heading**: the model name in gold at weight 700, followed by its badges (thinking level,
   reasoning mode, provider, service tier) in their usual colors, without the *MODEL* label.
2. **The subtitle**: the run's name, the old title (*Run #72 · Default Suite*, *Battery Run #23 · Two
   initial suites*), in gray at the fact text size.
3. **The remaining rows**, as before: in the strip Assessor(s), Prompt, Scoring profile, Started, and for
   a battery run Battery and Suites; in the card image the remaining primary rows (Assessor(s)).

This applies to the single-run and battery-run images alike, both the whole strip and a single card,
downloaded or copied. `splitImageHeading` makes the split from the run fact row keyed `model`. When
*Model* is unchecked under *Choose key figures → Image details*, there is no row to promote: the old gold
title is drawn and there is no subtitle, so the choice of rows is honored. The file names, the footer and
the Chat Consistency results images are unchanged; the size chooser's read-out measures the new header.

### Baseline Model, Comparison Against It, Failure Profiles and Notable Findings (2026-10-14) — No Harness Version Bump

No `HarnessVersion`, `ScoringMethodVersion` or comparability key moves, and no run is graded or scored
differently. Numbers still come from code, words from the writer, and rendering involves no AI.

- **The GnollBench baseline model** (§ *Baseline Model*): an append-only database setting, changed on the
  Model Comparison launcher's **Baseline model** card and matched to comparison entries by its snapshot's
  model-axis key. `ChatConsistencyComparability.ModelAxisKey` gained a snapshot-level form, which the
  run-level key now calls; the rendered key is unchanged for every run, so stored Chat Consistency subject
  keys still match. Migration `AddBaselineModel` adds the table and
  `BenchmarkReportDocuments.ReferenceEntryKey`; the snapshot table now has sixteen foreign keys
  (§ *Model Configuration Snapshots*).
- **Model Comparison** returns `baselineModel`, `baselineModelEntryKey` and `baselineModelState`, and the
  Paired tests view defaults its reference to the baseline model when it is comparable (§ *Paired Tests*).
- **Comparison-wide documents, format 14** (`ai-benchmark-report-pack.md` § 15): a chosen reference model
  (the baseline model by default in step 3), a failure profile per model and a *Why the models differ*
  section, a comparison of every model with the reference, the weakest answers' grader comments for the
  writer, and up to ten **notable findings** detected and stated by code. Per-model, run-completion,
  battery-completion and chat consistency documents do not change.
- **Model batches** (`ai-benchmark-model-batches.md`): *Open in Model Comparison* takes its sources from
  the server, which adds the baseline model's latest comparable result when the batch did not run it;
  MB-A09 names the baseline model; the new MB-A13 and the finished batch's *Next: the comparison
  documents* guide say that the comparison documents are written by hand in Model Comparison, with the
  wizard kept open so their charts are drawn. Nothing writes them automatically.

### Root Cause Analysis, Server-Drawn Charts and Two Retired Documents (2026-10-15) — No Harness Version Bump

*Why a model did well or badly, with hypotheses graded by code, and charts that need no browser.* No
`HarnessVersion`, `ScoringMethodVersion` or comparability key moves, and no run is graded or scored
differently: the report writer is not part of the graded instrument. No EF migration: the new audience
is a value of the existing `int` column, and everything else lives in `FactsJson`. The full description
is [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) § 17, with §§ 1, 3, 8, 9, 11, 13–16.

- **The Root Cause Analysis** (`BenchmarkReportAudience.RootCauseAnalysis = 5`) is written for a
  comparison, a per-model pack, a run and a battery run — every scope but chat consistency. A pure engine
  (`Overseer/Services/Benchmarking/RootCause/`) computes exact LMDI decompositions of speed and cost, the
  intelligence difference split by the scoring weights, the points at risk, numbered known facts, and the
  hypotheses of a pre-declared rule table with evidence for and against, robustness checks and a grade
  (*High*, *Moderate*, *Low*, *Not supported*), then each axis' status and the next runs and checks. The
  writer weighs them under claim rules 32–36 and cannot re-grade. A run or battery run is set against
  **controls**, earlier runs of other models on the same exam under the same graders, found
  automatically; with fewer than two (one from another provider) its model-versus-instrument
  intelligence hypotheses are capped and a control run is proposed. Each recommended run carries every
  launcher setting and a **Set up this run** button that pre-fills Run Benchmark and never starts a run;
  the run's AI Reports tab names the controls before writing and offers **Rewrite with controls** when
  later runs supply more.
- **Server-drawn charts.** Beside the browser-drawn chart kinds of *Model Comparison: Provider Colors, a
  Dotted Frontier and Profile Small Multiples* (2026-09-27), *Model Comparison: Four Steps, Charts in PDF
  and Word, and the Download Center Table* (2026-09-30) and *Numbered Comparisons, Comparison-Wide
  Documents and Document Charts in Points* (2026-10-06), four new kinds are drawn **on the server**, so a
  document written with no browser present gets them too: R1 *Where the points were lost*, R2 *Where the
  time goes*, R3 *Where the cost goes* and R4 *How sure each hypothesis is*. Each is composed as a
  one-page QuestPDF document and rasterized to PNG at 300 DPI when a Root Cause Analysis is stored, with
  no new package; the chart manifest marks them `"origin": "server"`, a browser upload keeps them,
  `MaxCharts` is 24, and **Redraw charts** redraws them from the stored facts. They are not in the chart
  picker, and every Root Cause Analysis carries them.
- **Retired.** The *Report for AI Researchers and Developers* (2) and the *Internal Improvement Brief*
  (3) are retired from every scope; on the first Overseer start after the change a startup step deleted
  every stored document of either, with its chart folder, and re-settled the affected runs' and battery
  runs' report status. A run's *Report Writer* now writes two documents, the Executive Summary and the
  Root Cause Analysis, and a chat consistency analysis writes the Executive Summary and the Provider
  Issue Report only.
- **Report Pack fixes.** A headline that alone stays invalid after the repair turn is rescued from the
  first draft and, in comparison scope, by one headline-only turn, so a document takes at most three
  model calls; in comparison scope rule 16 checks, for each comparative word, the nearest model before it
  and after it rather than every pair in the sentence; the new rule 31 (comparison scope and the Root
  Cause Analysis) catches a sentence-valued fact spliced into a sentence or continued after its full
  stop, a clause-valued fact after its own model or verb, and unlabeled runs of *N of M* counts; the
  estimate is a range, first call only to one repair turn per document; the Report Pack diagnostics keep
  each document's validation issues and any failed writer reply; inline code prints smaller and a
  server-drawn figure takes the full width (**PDF layout 9**). Per-model documents move to format 13 and
  comparison-wide documents to format 15.

### Root Cause Analysis Claim and Question Fixes, and Two Notable-Finding Fixes (2026-10-15) — No Harness Version Bump

No `HarnessVersion`, `ScoringMethodVersion` or comparability key moves, and no run is graded or scored
differently. `RootCauseEngine.Version` moves 3 → 4 and comparison-wide documents move to format 19;
per-model and chat consistency documents keep their formats. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 7, 15 and 17.

- **Claim rule 33** accepts a causal word only beside a hypothesis graded Low or higher, or an axis,
  and asks for a hedge (*may*, *possibly*, *consistent with* …) when the hypotheses it rests on are all
  Low. A *Not supported* hypothesis may be cited only to rule a cause out (*not due to*). The prompt's
  CLAIM SUPPORT, CHECK BEFORE YOU ANSWER and THE QUESTIONS blocks say the same.
- **Research questions** are not asked about a tie, say when the leader's lead or the last model's gap
  is not established, keep comparative and within-model hypotheses apart, and take their strength from
  the comparative ones (a question answered only by the model's own breakdown reads *Suggestive* at
  most). A question whose answering hypotheses all fell below the per-axis cap reserves its best one.
- **Ranking and axis status**: a share that works against the gap explains none of it, HQ1 is
  *Not supported* when the sign is wrong, and in a comparison or per-model pack an axis needs a pair
  hypothesis for *Probable cause* or better.
- **Notable findings**: the tool-use and answer-length outliers compare a model with the median of all
  models and need three or more; a thinking-level inversion is not reported when the higher level is
  established above the lower.

A document stored earlier keeps its stored facts and renders as before, apart from the comparison
footer.

### Root Cause Analysis: Correct, Complete and Concise (2026-10-15, Comparison #4 Review) — No Harness Version Bump

No `HarnessVersion`, `ScoringMethodVersion` or comparability key moves, and no run is graded or scored
differently. `RootCauseEngine.Version` moves 4 → 5, comparison-wide documents move to format 20 and
per-model documents to format 15; chat consistency documents keep format 4. The full description is
[`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md) §§ 7, 15 and 17.

- **Engine**: an Anthropic model's thinking is *Unavailable*, never zero, and its cost reads *output,
  thinking included*; HQ4 counts only scoring graders and is refuted when both members and the reference
  reader order a pair alike, and the panel diagnostics' grader-family interaction contrast quantifies it;
  a null no family test covers is judged by its paired-bootstrap interval; the thinking level explains a
  difference between two levels of one model instead of confounding it; a price effect needs no replicate.
- **Next runs**: a standing null joins the replicate; a thinking pair uses the analyzed sibling and never
  serves a cross-model hypothesis; at most one response-style pair, always optional.
- **Document**: per-model rank spans in place of chained ties; excerpts allotted in rounds with the suites
  interleaved; critical-error resolutions printed; summary findings and the grader-family sentence;
  repetition, constant columns and the comparison's browser *Intelligence* figure dropped; hypotheses cited
  in prose by their `.ref` token.
- **Model Comparison charts**: leader lines on every displaced label, the runs-per-suite legend, and the
  median model time in Report Pack captures.

A document stored earlier keeps its stored facts and renders with its old wording where a new fact is
absent; its tied-rank text changes, because ranks are recomputed at render time.

### Harness Version 57 Updates

GnollBench run 123 round (2026-10-20). `HarnessVersion` moves to **"57"**; `ScoringMethodVersion` stays
**14**. Two changes reach what the candidate is sent, so `HarnessImpactLedger` classifies 57 as
`CandidateInput` alone. `CandidateSystemPromptSha256` does not move; `ToolGuidesSha256` does
(`639ba74661d9` recorded by run 123; `e8144c599e63` computed over the build output after the change, unverified
until a harness-57 run records its own).

- **A leading "The" in wiki titles (T2).** `WikiService.TitleEquals` compares a title and a request
  case-insensitively after removing one leading `"The "` from each, when more follows it. `wiki_view`'s
  exact-title branch and the exact-title step of `item_lookup` and `monster_lookup` both go through it, so
  `item_lookup {"name":"Orb of Fate"}` returns the article *The Orb of Fate* alone, with an
  `[Other matches: …]` line. When both *The X* and *X* exist, both match and the
  `Several wiki articles are titled '…'` disambiguation lists them. A stored result of a run stamped 56 or
  earlier on such a request is the top-five join of the lookup's search hits, usually cut at the result
  limit with a `[Truncated:` suffix.
- **Role-relative helpers (T1).** `_policy.md`, section *Accuracy About Tool Use*, gains a sentence: a C
  helper or macro named for a kind of thing (`is_quest_artifact`) may test only the current hero's role,
  race or alignment, so its definition is read with `get_function_definition` or `search_definitions`
  before saying what it covers.

No answer flag is added, and the grading and synthesis prompts are unchanged.

### Harness Version 58 Updates

GnollBench run 124 round (2026-10-21). `HarnessVersion` moves to **"58"**; `ScoringMethodVersion` stays
**14**. `HarnessImpactLedger` classifies 58 as `CandidateInput` alone.

- **Role-relative helpers reverted (T1).** The *Accuracy About Tool Use* sentence of harness 57 on a C
  helper or macro named for a kind of thing is removed from `_policy.md`, because its pre-declared rollback
  fired on run 124. `Overseer/ToolGuides` is again byte-identical to harness 56, so `ToolGuidesSha256`
  returns to `639ba74661d9` (run 123's value) and `CandidateSystemPromptSha256` to `ce36c4b4…`. A run stamped
  57 is the only one graded with that sentence.
- **`_policy.md` is inlined into the prompt.** `ChatService` builds the candidate system prompt with
  `ToolRegistry.GetPolicyText()`, so any edit to `_policy.md` moves `CandidateSystemPromptSha256` and the
  frozen-segment cache as well as `ToolGuidesSha256`.

No answer flag is added, and the grading and synthesis prompts are unchanged.

### Harness Version 59 Updates

GnollBench run 125 round (2026-10-21). `HarnessVersion` moves to **"59"**; `ScoringMethodVersion` stays
**14**. Migration `AddBenchmarkEvidenceConditionsAndVariants` adds `BenchmarkQuestion.EvidenceJson`,
`BenchmarkRun.CorpusCondition` and `BenchmarkRun.InstructionVariant`. `HarnessImpactLedger` classifies 59
as `ReportingOnly`: the Production condition without experimental changes (introduced in this harness
as instruction variants) sends the candidate exactly what harness 58 sent — the same prompt bytes, the
same declared tools with the same descriptions — so `CandidateSystemPromptSha256` and
`ToolGuidesSha256` do not move. A non-production condition or a run with experimental changes is a
different candidate configuration, kept apart by its own record and keys. The method for the new
measurements is [`ai-benchmark-conditions-and-variants.md`](ai-benchmark-conditions-and-variants.md);
this section lists what changed.

#### Run report and Report Pack fixes

- **Critical-error quotes in the run report (B1).** The sentences the graders quoted as the critical
  error, which the claim verifier checks, are reported as such when they are neither an accused sentence
  nor a claim of the answer's own. Each answer prints *"Critical-error quotes checked: N (panel split) —
  upheld (refuted) r, cleared (supported) s, indeterminate i"* and one line per quote; an answer with no
  checked claims of its own reads *"0 own claims; N critical-error quotes checked — …"*. *Assessor
  Findings* gains a run total, and *Claim Verification Yield* in *Harness Cost* a *critical-error
  quote(s)* population. Run 125's Q9 read 0 supported, 0 refuted, 0 indeterminate before, though both of
  its quotes had been checked and upheld.
- **Rule 34 and "confirmed critical errors" (B2).** The Root Cause certainty rule (report-pack rule 34)
  no longer flags *confirmed* directly before or after *critical error(s)* (*"Confirmed critical errors
  …"*, *"critical errors confirmed by both panel members"*), which is a status word. The exemption is in
  `RootCauseClaimSupport.CertaintyRegex`; the word list printed into the writer prompts is unchanged, so
  the prompt SHAs and the `prompt_rca_*.txt` goldens do not move.
- **A plain-language digest (B3).** The Root Cause digest the Executive Summary writer reads drops the
  hypothesis reference parentheses (`({{rca.hypothesis.….ref}})`, ranges included), the analyst scope
  glosses (*"(where its points go, not a comparison)"* and the time and cost forms) and the *locus*; a
  hypothesis reads *"<axis>: <statement>, graded <grade>."*. The RCA document's own tables keep the full
  wording, and reuse readiness, which compares `FactsSha256`, is unaffected.
- **No rank for a single model (B4).** A Root Cause Analysis that shows one model prints no *rank n*,
  no *Rank* column and no tied-rank note; ranks appear from two models up.
- **Small denominators (B5).** Below three incorrect-or-not-attempted answers
  (`BenchmarkComparisonModelProfile.WrongInsteadOfAbstainingMinAnswers`), the run report's *wrong instead
  of abstaining* reads *"too few to rate (I of N)"* instead of a percentage.
- **A heading keeps its first list item (B6).** In the PDFs, a heading followed by a list reserves room
  for the list's first item when that item takes at most a third of a page, so the heading never stays
  alone at the foot of a page (run 125's Executive Summary, *"Where it fell short"*).

#### Information conditions, corpus conditions and gold evidence

- **Information condition (C1).** The launcher's **Tool Access** field (*Production*, *Source code
  only*, *Closed book*; reports call it the information condition) narrows the candidate's tool list through
  `BenchmarkInformationConditions.ResolveAllowedTools`. *Source code only* withholds the wiki,
  knowledge-base and lookup tools and appends a notice that overrides the prompt's instructions to
  consult them first; *Closed book* records `EnableToolUse = false` and offers no tools. The condition is
  stored as `informationCondition` in the prompt options record, omitted for Production so production
  records hash as before. The graders' *Available tools* line names the candidate's resolved list, and
  the run report's *Chat Prompt Under Test*, the tool-call log header and the copied diagnostics print
  the condition, the candidate tools, the corpus condition and the instruction variant.
- **Corpus condition (C2).** A scrubbed wiki declares itself in `.gnollbench-corpus.json` at its root;
  `WikiService` reads it at each index pass and every run stamps `BenchmarkRun.CorpusCondition`
  (`condition:label`, `invalid`, or null for the live wiki). The marker is never indexed.
- **Gold evidence (C3).** A question may carry an `evidence` list in the questions YAML (wiki pages,
  source files with lines or a function, knowledge-base topics, `personal` for the asker's own race or
  role page), stored in `BenchmarkQuestion.EvidenceJson`. Evidence is metadata: an evidence-only import
  bumps no item revision and keeps the assessed difficulty and the review mark.
- **Evidence Reach (C4).** The run report's § 2 gains an *Evidence Reach* section and each question in
  § 3 an *Evidence:* line, computed at render time from the stored tool-call rows against the suite's
  current evidence: *grounded correct*, *ungrounded correct*, *retrieval failure*, *navigation failure*,
  *read but wrong* or *not applicable*, with *unavailable* for pruned rows and *record cut* for a result
  the recorder cut.

#### Instruction variants and experimental tools (E)

- **Variants.** `Overseer/BenchmarkVariants/<name>/variant.json` defines a benchmark-only bundle: a
  prompt appendix, replacement tool-guide texts, experimental tools and experiment switches, with one
  level of `extends`. `BenchmarkInstructionVariantCatalog` loads and validates the folders at startup;
  `GET api/admin/benchmark/instruction-variants` lists them, and the launcher's **Experimental Changes**
  field offers the valid ones. A run stamps `BenchmarkRun.InstructionVariant` as `name:hash12`, and a re-run
  refuses a variant whose hash has changed. Two variants ship: `source-tools-v1` (the experimental
  `get_character_info` and `referenced_by` in the stats tools, no new instruction prose) and
  `asker-profile-v1` (that, plus a generic procedure for questions about the player's own character).
- **Experimental tools.** `IToolHandler.IsExperimental` marks a tool that no request declares unless its
  variant names it, and `ToolExecutor` refuses a call to one the request's variant does not enable.
  Variant guide text is read per request and never written to the shared handler.
  `ToolExecutionContext.Variant` is set only on the benchmark candidate's own requests, so production
  never loads a variant.

> **Variants became experimental changes** (2026-10-24, no `HarnessVersion` or comparability
> `DefinitionVersion` bump: a run without changes sends byte-identical requests, and the key's value is
> still the stamp string). The two variants and their ablations were removed and their texts kept,
> unchanged, as four titled changes that are ticked one by one: `source-tools-v1` is *Race and role
> lookup tool* + *Where the game code uses it*, and `asker-profile-v1` is those two plus *Search with the
> player's race and role* and *Answer from the player's own character*. Built-in changes are folders under
> `Overseer/BenchmarkChanges/`; text-only changes can also be written in Overseer and are stored in
> `BenchmarkExperimentalChanges`. A run stamps `BenchmarkRun.InstructionVariant` as `<spec>:<hash12>`,
> the spec being the change ids joined by `+`; the manifest line reads *Experimental changes*, and the
> *Variant contrast* pair kind below is labeled *Experimental-changes contrast*. No run had used a
> variant. The current description is
> [`ai-benchmark-conditions-and-variants.md`](ai-benchmark-conditions-and-variants.md) § 6.
- **`get_character_info`** returns a race's or a role's allowed roles or races and alignments, its
  intrinsics by experience level and, for a race, the races it is always peaceful or always hostile
  toward, from `src/role.c`, `src/attrib.c` and `src/prop.c`. **`referenced_by`** (the
  `stats_referenced_by` experiment) lists the functions whose code uses an artifact's, monster's or
  item's constant.

**Comparability.** Two Instrument keys are added, `CorpusCondition` (absent reads `live`) and
`InstructionVariant` (absent reads `none`), so no historical pair changes tier, and
`BenchmarkComparabilityKey.DefinitionVersion` moves to **3**: every Multi-Run group persisted under
definition 2 shows *Comparability definition changed* until it is re-analyzed. Two pair kinds are
added: **Condition contrast** (only the information condition differs, with at most the prompt hash and
the corpus condition beside it) and **Variant contrast** (only the variant differs, with at most the
prompt hash beside it); both are compared, never pooled. A pair that differs only in the corpus
condition is a *Verification of a change* pair, Tier C cross-condition in Multi-Run Analysis. Chat
consistency excludes runs with a non-production condition, a non-live corpus or a variant.

### Harness Version 60 Updates

Overseer feedback tool round (2026-10-21). `HarnessVersion` moves to **"60"**; `ScoringMethodVersion`
stays **14**. Migration `AddOverseerFeedback` adds the chat feedback tables and
`BenchmarkRunAnswerSelfReport`. `HarnessImpactLedger` classifies 60 as `CandidateInput`: the candidate is
offered one more tool, so `ToolGuidesSha256` moves (new guide `report_feedback.md`);
`CandidateSystemPromptSha256` does not, because `_policy.md` is unchanged. The production side of the tool
is [`ai-feedback-reports.md`](ai-feedback-reports.md).

- **The candidate is offered `report_feedback`.** Both candidate paths (`ExecuteSingleQuestionAsync` and
  `ReExecuteSingleAnswerAsync`) set `AgentRunRequest.EnableFeedbackTool` and
  `ToolExecutionContext.IsBenchmarkCandidate`. The tool is `ToolCategory.Feedback`, which `ToolRegistry`
  declares in place of the allow-list check, so it is outside `Benchmark:AllowedTools`, outside the
  information condition's candidate tool list and outside the recorded `CandidateAllowedTools`; the
  harness version, with no `feedbackToolWithheld` in the run's candidate prompt options, is the record that
  it was offered. A closed-book candidate (`EnableToolUse = false`) is not offered it. The graders, the
  claim verifier and the rubric-gap author never are, and `AgentLoopRunner.IsDeclared` refuses the call
  from any of them. The chat feedback switch and `Feedback:Enabled` do not govern GnollBench; the
  launcher's Feedback Tool setting is chosen when a run launches and recorded in its candidate prompt
  options as `feedbackToolWithheld` (see *The Feedback Tool launcher setting* below), and no daily cap
  applies.
- **Outside the tool budget.** The tool does not count against the 45-call budget (§ 9), and its
  result carries no `[Tool budget: …]` notice. At most three self-reports per question are accepted
  (`ReportFeedbackTool.MaxReportsPerTurn`); the handler acknowledges without writing.
- **Stored apart from tool calls.** `BenchmarkToolCallRecorder.Build` skips the self-report calls, so
  `SortOrder` stays dense over the recorded calls, and `BenchmarkSelfReports.Extract` writes them as
  `BenchmarkRunAnswerSelfReport` rows (§ 5), parsed and fingerprinted like a chat report and not scrubbed.
  `ToolCallCount` and `ToolCallSummary` exclude them in both paths, so *Budget Pressure*, *Budget
  Saturation*, tool routing, Chat Transfer, Chat Consistency's tool mix, evidence reach and the
  graders' *Completed tool calls* are unchanged by construction. `ToolTimeMs` and `ModelCallCount`
  absorb the handler's few milliseconds and any extra model round a self-report costs.
- **Self-Reports in the run report.** `### Self-Reports` follows *Tool Routing* and closes the *Tool
  Usage Profile* subsection: totals by category, the count not accepted and the number of distinct
  issues; the sentence *"Self-reports are the candidate's own account. The suspected cause is its
  hypothesis, not a finding."*; a table by question and order; and *Repeated issues* when one
  fingerprint appears in more than one question. A run without any reads *"No self-reports in this
  run."*, a run before harness 60 *"The feedback tool was not offered (harness N)."* and a closed-book
  run *"The feedback tool was not offered (closed book: no tools)."*; a run with a tool loop that recorded
  `feedbackToolWithheld` reads *"The feedback tool was not offered (withheld by the run's Feedback Tool
  setting)."*, and the closed-book sentence takes precedence over it. Each question in § 3 lists its
  self-reports under the call table. The PDF and Word renderings follow the Markdown; report packs and
  the AI-written report documents do not show self-reports.

No answer flag is added, and the grading and synthesis prompts are unchanged.

#### The Feedback Tool launcher setting (no harness change)

GnollBench → Run Benchmark holds a **Feedback Tool** field in the *Experiment settings* part of Test Setup,
after Experimental Changes: *Offered — default* or *Withheld — the AI cannot report problems*. The chat's
own switch stays on Admin → Feedback ([`ai-feedback-reports.md`](ai-feedback-reports.md)
§ 3), which points here; until 2026-10-22 that card also held a global GnollBench switch, now retired.

- **Chosen at launch.** The start request carries the choice as `withholdFeedbackTool` (null and false both
  offer the tool), and the run records it in its `CandidatePromptOptionsJson` as `feedbackToolWithheld`,
  written only when the tool was withheld and under every information condition (production, source only,
  closed book). Both candidate paths set `EnableFeedbackTool = !FeedbackToolWithheld` of the recorded
  options, so a re-run of failed questions or of a single answer keeps the run's value. A run recorded
  before the field existed has none and is offered the tool. A closed-book candidate has no tool loop and
  is never offered it, but the field is still recorded.
- **Where it shows.** The Self-Reports sentence above; a *feedback tool withheld* tag in Run History;
  `, feedbackTool=withheld` on the diagnostics `options:` line; `, feedback tool: withheld` in
  `BenchmarkCandidatePromptOptions.Describe()`; and in Chat Consistency a *Prompt options* Overseer event
  reading *feedback tool withheld: not set → on*. The system prompt text does not change. *Repeat this
  run's setup* sets the field from the run's recorded value; a run recommended by Root Cause Analysis or
  the control-run suggestion resets it to *Offered*, so a recommendation made from a withheld run is not
  comparable with that run. The launcher remembers the choice with its other settings.
- **Comparability.** An offered run serializes its prompt options byte for byte as a harness-60 run did and
  stays fully comparable with one. A withheld run differs on the *CandidatePromptOptions* key (a Candidate
  key, battery-wide): Multi-Run grouping reports a mixed set below Tier B, the battery comparability guard
  refuses a mixed composite, and the cross-model comparability signature refuses a mixed comparison.
  Withheld runs are comparable with each other.
- **Pairing.** A condition contrast compares `ComparabilitySignatureWithoutCondition`, which includes the
  prompt options, so two runs launched with the same setting pair across conditions and two launched with
  different settings do not.
- **Orchestrated members inherit it.** The battery, series and model-batch orchestrators store the start
  request as `StartRequestJson` and launch every member from it, so every member carries the same setting.
  A request stored before the field existed offers the tool.

`HarnessVersion` stays **60**, `HarnessImpactLedger` has no entry for the setting, and
`BenchmarkComparabilityKey.DefinitionVersion` does not move: withholding the tool is an instrument change the
existing *CandidatePromptOptions* key records.

### Harness Version 61 Updates

GnollBench runs 126–131 round (2026-10-24). `HarnessVersion` moves to **"61"**; `ScoringMethodVersion`
stays **14**. No migration. `HarnessImpactLedger` classifies 61 as `CandidateInput`: the `name` parameter
description of `get_monster_stats` and its results change. `ToolGuidesSha256` and
`CandidateSystemPromptSha256` do not move (no guide or prompt edit), so a 60- and a 61-stamped run differ on
the harness key alone.

- **Female and common names resolve.** `SourceCodeService.GetMonsterStats` first looks for the entry whose
  base name (slot 0 of its `src/monst.c` macro) equals the request, as before; only when none does, the first
  entry in file order whose female name (slot 3) equals it, then the first whose common name (slot 4) does,
  all case-insensitively. A base name always wins. A female- or common-name resolution returns the base
  entry's stats with the note *"Resolved 'kobold lady' to 'kobold lord': 'kobold lady' is the female name of
  the kobold lord."* in `message`; if the Level 1 parse then fails, the Level 2 message follows the note. The
  names are read from the entry's start line joined with the next two, so an entry whose description wraps
  before the female-name slot (*Baphomet*, *Orcus*, *Baalzebub*, *Demogorgon*) still reads. A run stamped 60
  or earlier missed every such request: `{"name": "kobold lady"}` returned a plain miss on runs 127, 128
  and 131.
- **Near names on a miss.** A miss still opens *"No monster named '…' found in the game data."*, which
  `BenchmarkToolResultClassifier` counts, and then lists *"Did you mean: a; b; c."* — up to five near names,
  at most one per entry, first from entries any of whose three names contains the whole request, then from
  each word of four or more characters of it, in file order. A suggestion is the base name, or
  *"female or common name (base name)"* when only that name matched. The existing pointer to
  `monster_lookup` and `wiki_search` follows, and the message is capped at 600 characters, as
  `get_item_stats` has done since harness 29. A run stamped 60 or earlier stored the same miss with no
  near names.

No answer flag is added, and the grading and synthesis prompts are unchanged.

### Harness Version 62 Updates

Title model fallback follow-up round (2026-10-27). `HarnessVersion` moves to **"62"**;
`ScoringMethodVersion` stays **14**. No migration. `HarnessImpactLedger` classifies 62 as
`ReportingOnly`. `ToolGuidesSha256`, `CandidateSystemPromptSha256`,
`BenchmarkComparabilityKey.DefinitionVersion` and `CallTelemetryVersion` do not move, so a 61- and a
62-stamped run differ on the harness key alone.

- **The sent thinking level is recorded.** `ModelCallTelemetry.ThinkingLevelSent` holds the level the
  request carried (`IAiProvider.EffectiveThinkingLevel`). For an Anthropic configuration with no level,
  that is `AnthropicSettings:ExplicitDefaultEffort` (default `high`); a run stamped 61 or earlier
  recorded the configured level, so its rows for such a configuration are empty.
- **The run report names it.** Each role's *Thinking Level* line, and the *Comparing Speed Indices*
  note, read *Default (sent: high)* for an unset level on a 62-stamped run, or
  *Default (sent: high ×12, medium ×3)* when the calls differ; *Profile Fit* warns on the sent level.
  A run stamped 61 or earlier still reads *Default*.
- **Comparability is unchanged.** `CandidateThinkingLevel` and the grader signatures still compare
  configured levels: an unset and an explicit-`high` configuration are still two candidates, and a
  change of `ExplicitDefaultEffort` between two runs still does not show there. Pin explicit levels.

### Harness Version 63 Updates

GnollBench battery runs 24–26 round (2026-10-28). `HarnessVersion` moves to **"63"**;
`ScoringMethodVersion` stays **14**. No migration. `HarnessImpactLedger` classifies 63 as
`CandidateInput`: the candidate's tool output, its prompt and its streamed text change.
`ToolGuidesSha256` and `CandidateSystemPromptSha256` move against 62 through the `_policy.md` edit
alone; no other guide or prompt text changed.

**The chat system.**

- **Next-line `{` definitions are found (T1).** `search_definitions` and `get_function_definition`
  accept, after their same-line patterns, a head line that is only `[typedef] enum <name>` or
  `[typedef] struct <name>` (a trailing comment allowed) when the next non-blank line starts with `{`.
  The look-ahead is that one line. A prototype, an `enum` parameter and a struct member list do not
  match. A run stamped 62 or earlier missed every such definition: `enum layer_types`
  (`include/layer.h:13-14`) on run 136 Q15, and 87 of 250 named enums in GnollHack are written that way.
- **`get_item_stats` states the weight unit (T2).** Every result whose `weight` is a number carries the
  note *"weight is in ounces (16 to a pound); the game shows N lbs (printweight, …)"*, N formatted as
  `printweight` (`src/do.c:656-731`) prints it with its default options. Silver dragon scale mail's 550
  shows "34 lbs". Minification keeps the note. `get_monster_stats` is unchanged: the game never shows a
  monster's weight.
- **`_policy.md` no longer demands file names and line numbers (T3).** The line *"When citing source
  code, always mention the file name and approximate line number."* is gone. It contradicted the
  disallowed-references branch of `ChatService.BuildSystemPrompt`, the production default, and the
  allowed branch carries its own citation sentence.
- **OpenAI message items are separated (T4).** `OpenAiResponsesProvider` tracks `message` output
  items: when a second or later item starts after visible text, the sanitizer's held tail is flushed
  and the item's first text is preceded by the newlines a paragraph break still needs (none when the
  emitted text already ends in a blank line). A single-item stream is byte-identical to harness 62, and
  a function-call item adds nothing. Run 137 Q11's *"…was complete.**Invoke…"* is the motivating case.

**The benchmarking system.**

- **The synthesis claim totals name the verified subset (H6).** A raised claim is not always verified,
  so each line of the *CLAIM VERIFICATION TOTALS* block now reads *"Claims you raised: N across A
  answer(s), V of them verified: S supported, R refuted, I indeterminate"* (and the same shape for
  *Unverified claims* and *All claims checked in this run*), where V = S + R + I. Member B's synthesis
  on battery run 26 had been handed 116 claims with parts summing to 114.
- **An interrupted admission is an admission (H1).** `FactualErrorsAdmittedRegex` allows one
  comma-delimited interjection of up to three words between *cannot / can not / can't* and *be*, so
  *"The run cannot, however, be described as free of factual error"* no longer raises a false
  *Synthesis Accuracy Divergence*. *"can, however, be described as factually clean"* is not an admission.
- **Knowledge-base under-use is keyed on real topics and names its questions (H2).** The bare keywords
  *glyph* and *identify* are replaced by *map glyph*, *glyphs on the map*, *identify an item*, *identify
  items* and *how do i identify*, so a rendering-internals or scroll-mechanics question is no longer
  counted. The line names the topic questions and the zero-call ones, *"1 of 2
  knowledge-base-topic question(s) (Q1, Q2) made zero `get_knowledge_article` calls (Q1)."*
  (`BenchmarkToolRoutingAnalysis.KnowledgeBaseTopicQuestions`, `KnowledgeBaseTopicZeroCallQuestions`).
- **Model text stays inside its blockquote (H3).** Every claim, quote, evidence and comment string the
  per-answer evaluation blockquote carries has its line breaks turned into spaces
  (`BenchmarkReportBuilder.QuoteLine`); run 132 Q1's claims had broken out of it with 163 bare LFs.
- **The critical-error split sentence follows scoring method 13 (H4).** It reads *"The members disagree
  on whether the answer contains a critical error. Since scoring method 13 a one-member cap enters the
  panel mean only when the claim verifier upholds it; an overturned cap does not."*, and the Panel
  Agreement block adds *"ICC, mean |B − A| and the member-alone indices compare the members' scores as
  graded, caps included."*
- **The battery report names its two claim populations (H5).** The usage section prints *"Answers' own
  claims: N checked — s supported, r refuted, i indeterminate"* and *"Sentences graders accused: M
  checked — s supported, r refuted, i indeterminate; refuted answer sentences, both kinds: K"*, where a
  sentence in both populations counts once (`BenchmarkBatteryAnswerOutcomes.AccusedSentences`). A
  verification that records no roles makes a figure *not countable*. Battery run 26's 3 was right: run
  137 Q1's refuted claim is the same sentence both members accused.
- **A rubric contradiction names who charged what (H7).** Each per-answer *Issues* entry for
  `RubricContradictedBySource` ends with the charging member, the rubric text the grader quoted or
  *"(no rubric text quoted)"*, and the verifier's verdict with its citation. The run-level list already
  carried them.

**The Model Comparison documents and charts.**

- **A cut name says so (D1).** When `BenchmarkPdfFileNames` cuts a comparison name or a covered-models
  join at a hyphen within 40 characters, the slug ends in `-and-more` (outside the 40), and the client's
  `comparisonNameSlug` does the same: Comparison #5's three-model name gives
  `gpt-6-luna-high-vs-gpt-6.1-terra-medium-and-more`.
- **The root-cause engine moves to version 15 (D2–D6, D10, D13).** HQ8 states the direction the data
  shows; HQ9 shares the net narrowing of a gap; HC1 is not raised for one model at two levels on one
  price card; WC2 states what its test checks; HS5 compares waits as printed; in comparison scope WQ6
  is stated once, for the model whose members are furthest apart against its half-width, tie broken by
  the lower panel ICC (`RootCauseModelInput.PanelIcc`, the mean of the entry's runs'). The rules are in
  `ai-benchmark-report-pack.md`'s hypothesis table. A time-of-day replicate's *When* text now ends
  *"…would run them back to back, which this run must not do."*. Stored results keep the engine version
  they were computed with.
- **The documents read as they should (D7–D9, D11, D12).** An established cost pair's *Result* cell in
  the RCA paired-test table names the cheaper model, as speed and intelligence do. The
  `pair.*.reference` and `pair.*.allPairs` facts name both models (*"Model A was faster than Model B on
  the same questions, …"*, *"no cost difference between Model A and Model B established …"*). A battery
  entry's same-provider delta is restated from the member-alone composites the panel table prints, not
  from per-run integers (Comparison #5's Luna: 0.0, not +1). The Executive Summary's reference table
  heads its columns *Time ratio of medians* and *Cost ratio of means*, and the pair ratio facts say
  *paired ratio*; no number changes. In the RCA hypothesis chart, a model label that the label column
  would cut and that shares its leading words with another is shortened from the middle, so the
  distinguishing suffix stays visible; the alt text keeps the full names.
- **The profile chart's cost axis names its unit (G1)**: *Cost (candidate, per battery pass)* or *per
  suite run*. **The provider-error dot plot mentions whiskers only when it draws one (G2)**; a 0/128
  entry with intervals on draws its upper whisker to the Wilson bound.
- **Step 4's note is inset as the Download Center body is (U1)**: 20px 24px, 16px inline under 600px.

No answer flag is added, and the grading prompts are unchanged.

### Harness Version 64 Updates

Chat turn limits round (2026-10-30). `HarnessVersion` moves to **"64"**; `ScoringMethodVersion` stays
**14**. Migration `AddChatTurnLimits` adds the answer columns below. `HarnessImpactLedger` classifies 64
as `CandidateInput | Grading`: the candidate's tools, tool output, request sequence, caps and wiki context
change, and the per-question grader's *Available tools* line and the claim verifier's tool set both read
`Benchmark:AllowedTools`. **`ToolGuidesSha256` moves in every case**: `wiki_overview.md` is new and two
guides changed. **`CandidateSystemPromptSha256` moves for a Source code only run and not for a Production
run**: `_policy.md` is untouched, and only the `SourceOnlyNotice` prose changed. A run compares below Tier B
with earlier runs, and on the chat-consistency timeline this round is one dated event.

**What the candidate receives, identically to the chat.** `AgentRunRequest.ApplyTurnGuidance` is one flag
for both the warnings and the recovery; the chat and both candidate request sites set it.

- **`wiki_overview` is the 17th allowed tool.** It counts and lists the articles of either wiki from the
  statistics published with each index (`server_tool_parameter_reference` § 5). `wiki_search` and
  `nethack_wiki_search` now fail with `Success = false` on a query with no searchable words, such as `*` or
  `the`, and name the new tool; before, that was an ordinary miss. Both search guides say that a search
  cannot count or list.
- **Limit notices.** After a tool batch, the last tool result of the batch can end in a `[Limit notice: …]`
  block: at 3 or fewer rounds left (the rounds left being the lesser of the iterations and the model calls
  remaining), a last-chance notice at 1, at 75 % and 90 % of the time limit, and at 80 % of the cumulative tool
  output. Each is sent once per question. The text reaches the model only: the stored tool result, the event
  and later history do not hold it, so a replay does not reproduce it. The existing `[Tool budget: …]` note
  keeps its own once-per-iteration path and its wording, *for this question*, in a benchmark.
- **One recovery call for an unfinished answer.** A tool-free call after a tool round gets one more call, with
  tools off and `ForcedFinalInstruction`, when its stream closed without a completion marker, it has no visible
  text, or its OpenAI message phase is `commentary`. The visible text moves into a thought. The stream-closed
  check requires that the provider reported `call_meta`, which every production provider does. Neither a
  provider error, a cancellation, nor a used-up model-call budget gets a recovery call.
- **The caps are the chat's own keys** (§ 9): 150 tool calls, 22 rounds, 48 model calls and 1,800 s for every
  band, in place of 45, 22, 28 and 420 / 600 / 720 s. The `Benchmark:ToolCallBudget`, `ToolIterations`,
  `TotalModelCalls` and `QuestionTimeoutSeconds` keys are gone. The speed constants did not change, so an answer
  slower than its band's speed floor (about 615, 828 or 1,041 s) scores 1 on speed.
- **Pre-injected wiki context under Production.** `WithCandidateWikiContext` calls
  `WikiService.GetRelevantContext(questionText)`, as the chat does for a message, and puts the articles in the
  volatile suffix. `HasWikiContext` is recorded true under Production and false under Source code only and
  Closed book, which withhold the wiki by definition, and a re-run follows what its run recorded, so a re-run of
  an earlier run gets none. `CandidateSystemPromptSha256` still hashes the context-free prompt, so it does not
  vary per question.
- **Web search stays off** under every condition, a deliberate, recorded divergence (§ 9). Sub-agents stay off,
  the production default.

**What stays chat-only.** `ReportTurnLimits` (notices, event rows, the graceful timeout and the sanitized
provider errors) is not set for a candidate: a benchmark has no user. GnollBench keeps its own record in
`TerminationReason`, whose four values are unchanged, `ToolBudgetExhausted` and the attempt ledger, and its
answer status and `HttpStatusCode` go on parsing the provider's error text.

**What a run records.** `BenchmarkRunAnswer.UnfinishedAnswerRecovered` and `EndedWithoutFinalAnswer` (`bool?`, null
before this version) and `WikiContextArticles` (the wiki-relative paths of the articles pre-injected for the
question, semicolon-joined). The run report prints *Unfinished answers: N recovered, M ended without an answer*
only when a count is above zero, outside the advisory-flag parenthetical, and *Pre-injected Wiki Articles* per
answer.

**Scoring and comparability.** An answer that still ends on commentary has empty answer text, because its text
moved into a thought, so `IsModelProducedEmptyAnswer` scores it 0 when the finish reason is a normal stop. No answer
flag and no comparability key is added. `PerQuestionBudgets` and `CandidatePromptOptions` move through their recorded
values. `ComparabilitySignatureWithoutCondition` sets `HasWikiContext` true, so runs that differ only in condition
still pair.

### Harness Version 65 Updates

Feedback round, `get_item_stats` exceptionality (2026-10-30). `HarnessVersion` moves to **"65"**;
`ScoringMethodVersion` stays **14**. No migration. `HarnessImpactLedger` classifies 65 as `CandidateInput`: the
results of `get_item_stats` change. `ToolGuidesSha256` and `CandidateSystemPromptSha256` do not move (no guide or
prompt edit), so a 64- and a 65-stamped run differ on the harness key alone.

- **Eligibility follows the game's rule.** `ObjectsMacroResolver.EmitExceptionality` mirrors
  `can_otyp_have_exceptionality` (`include/obj.h:527`): a weapon by `is_otyp_weapon` is eligible unless it carries
  `O4_NON_EXCEPTIONAL`, and `O4_CAN_HAVE_EXCEPTIONALITY` is needed only by a non-weapon. The damage note now reaches
  every eligible weapon, weapon tools and weapons when worn included; the AC note reaches armor and an item with
  `O1_IS_ARMOR_WHEN_WIELDED` (the main-gauche), and states that Celestial, Primordial and Infernal count as 3; a wand
  gets a note of its own instead of the AC note, and any other item gets no note. A run stamped 64 or earlier reported
  `false` for nearly every ordinary weapon, the feedback report's trident among them.
- **The `ac_bonus` note follows how the entry stores the value.** An entry with `base_ac` keeps the `10 - ac`
  wording. Other armor and the main-gauche, which store the value directly (`WEAPONSHIELD`, `WEAPONBOOTS`,
  `WEAPONGLOVES`, `O1_IS_ARMOR_WHEN_WIELDED`), get a note saying so. A plain weapon gets no note, because
  `ARM_AC_BONUS` does not read its slot unless the item has mythic defense. A run stamped 64 or earlier told every
  `WEAPON_CLASS` entry that armor stores the value as `10 - ac` and that `base_ac` is its argument, a field those
  entries do not have.

No answer flag is added, and the grading and synthesis prompts are unchanged.

### Harness Version 67 Updates

OpenAI cache-write pricing (2026-12-11). `HarnessVersion` moves to **"67"**; `ScoringMethodVersion` stays **14**.
No migration. `HarnessImpactLedger` classifies 67 as `CandidateAccounting` alone. `ToolGuidesSha256` and
`CandidateSystemPromptSha256` do not move: nothing any model is sent changed.

- **OpenAI cache writes are counted.** `OpenAiResponsesProvider` reads `usage.input_tokens_details.cache_write_tokens`
  into `CacheCreationTokens`, and costing bills them at the catalog's cache-write rate, the 30-minute rate (1.25× input
  on GPT-5.6 and later). A run stamped 66 or earlier billed the same tokens at the input rate. The 30-minute and
  12-hour split is shown on the debug usage line; Overseer requests no 12-hour retention and costs every write at the
  30-minute rate.
- **A card with no write rate costs written tokens at its input rate**, where they cost nothing before. No catalog
  entry has written tokens without a write rate; custom price overrides do, so stored runs whose pricing snapshot
  holds a custom card recost upward by that amount.
- **Only accounting moved.** OpenAI cost figures on GPT-5.6 and later are not comparable across 66 and 67, and no
  repricing bridges them, because runs before 67 hold 0 written tokens. Quality, speed and availability stay
  comparable.
- **Cache creation `n/a`.** The run report and the run detail dialog print `n/a *(not reported by this provider)*`
  for an OpenAI run with cache reads and no cache creation only when the run is stamped before 67; from 67 a zero is
  a recorded zero. This supersedes the statement in the Harness Version 6 notes that OpenAI reports cache reads only.

### Harness Version 68 Updates

Append-only Anthropic requests (2026-12-21). `HarnessVersion` moves to **"68"**; `ScoringMethodVersion` stays **14**.
No migration. `HarnessImpactLedger` classifies 68 as `CandidateInput | Grading`: a Claude candidate is sent different
requests, and so is a Claude claim verifier. `ToolGuidesSha256` and `CandidateSystemPromptSha256` do not move. OpenAI
and Google requests are the same as under 67.

A Claude thinking block is signed together with everything before it: the system prompt, the tools and every earlier
message. Newer Claude models answer a replayed block whose prefix has changed with a 400
(`https://platform.claude.com/docs/en/build-with-claude/preserved-thinking/prefix-checks`), so every request of a turn
now extends the one before it. `IAiProvider.RequiresAppendOnlyHistory` states the requirement, and only
`AnthropicProvider` sets it, for every Claude model.

- **The turn has one tool list.** The first request's list is repeated in every later request, also when the
  configuration or the client connection changes in the middle of the turn. The forced final call and the recovery
  call add `tool_choice: {"type": "none"}`; up to harness 67 they carried no tools.
- **An earlier `refresh_snapshot` result stays in the history.** The other providers still replace it with a marker
  when a second result of at least `PromptCacheSettings:SupersessionMinChars` characters arrives. The Production
  tool list of a run has no client tools, so this changes the chat, not a run.
- **Every block of a response is replayed as it arrived**, in order: server tool calls, their results, and the
  citations of a text block included. Up to harness 67 these were dropped, so after a web search beside another tool
  the model answered without the search results. Web search is off in GnollBench, so this too changes only the chat.
- **A response that cannot be replayed exactly is rebuilt** from its answer text and tool calls, without its thinking.
  That is a response with a web search still pending beside one of Overseer's tools, a `fallback` block, an unsigned
  thinking block, tool input that is not valid JSON, or a delta the parser does not know. The debug log names the
  cause. Up to harness 67 the rebuilt text also held the response's thinking.

**Comparability.** Chat Consistency treats native quality as not comparable across 67 and 68, also for a run whose claim
verifier is not a Claude model, because the ledger classifies versions, not runs. For a Claude candidate the difference
is confined to answers that reached a forced final or recovery call, or in which a response had to be rebuilt.
A Claude answer that failed there with a 400 under
an earlier harness is a provider failure of that run, not a wrong answer.

### Harness Version 69 Updates

Confirmation before a retraction (2026-12-22). `HarnessVersion` moves to **"69"**; `ScoringMethodVersion` stays **14**.
No migration. `HarnessImpactLedger` classifies 69 as `CandidateInput`, as it does 60 and 66, which also changed this guide.
`ToolGuidesSha256` moves with the guide; `CandidateSystemPromptSha256` does not move.

The `report_feedback` guide asks the model to confirm, with a result about the exact fact, that an earlier statement was
wrong before it calls it wrong. A statement that nothing settles is described to the user as unconfirmed and is not
reported as an `own_mistake`.

**Comparability.** Chat Consistency treats native quality as not comparable across 68 and 69, because the candidate's
input changed. GnollBench questions are single-turn, so no effect on scores is expected.

---

## 3. Assessor Strategy

Cross-model comparison is valid only when every candidate was graded by the **same** assessor —
otherwise the models are measured with different instruments and the indices are not comparable. The
benchmark's own recorded purpose is *operational model selection*, which is a cross-family choice, so
this constraint is binding rather than academic.

Runs 43–46 (2026-09-12) are the worked example. Four runs of suite 6 at identical item revisions,
assessed difficulties, prompt options and instrument SHAs scored 70 / 68 / 72 under GPT-5.6 Sol @
`medium` and **97** under Gemini 3.7 Flash @ `high`, with the blind second reader's signed delta
flipping from about +30 on the three Sol-graded runs to −13.3 on the Gemini-graded one — a grader
effect five to ten times the spread between the candidates themselves. The comparison view's
comparability index enforced the rule automatically, putting run 46 in its own condition and
excluding it from the figures, because `AssessorConfiguration`, `SecondOpinionConfiguration` and
`ClaimVerifierConfiguration` are `Instrument` keys. From key definition version 2 each of the three
carries the grader's full recorded settings, the output cap its calls actually sent and its endpoint
(see **Model Configuration Snapshots**).

### The roster today, and why Anthropic is primary

Status as of 2026-09-26, the roster of runs 66 and 67, with the co-assessor of the panel runs from
2026-09-27:

| Role | Model | Since |
|---|---|---|
| **Primary assessor** (scores) | Claude 5.5 Opus @ `medium` | Run 66. Claude 5 Opus @ `medium` graded runs 52–65 and, as panel member A, runs 68–72, whose set included Claude 5.5 Opus as a candidate; Claude 5 Opus @ `low` graded runs 39–42 |
| **Co-assessor** (panel member B, scores) | GPT-6 Sol @ `medium` | 2026-09-27, when panels became the standard configuration. A set whose candidates include GPT-6 Sol takes the previous Sol version, GPT-5.6 Sol, for every run of the set, as runs 68–72 did; it is a different instrument |
| **Second reader** (advisory, blind), or **reference reader** in a panel run | Gemini 3.8 Flash @ `medium` | Runs 57 and 59; the user's deliberate roster from runs 60 and 61 on |
| **Claim verifier** (advisory) | Gemini 3.8 Flash @ `medium` | The same |
| **Candidates** | GPT-5.6 Luna, GPT-6 Luna, GPT-6 Sol, GPT-6 Astra, Claude 5.5 Opus, Gemini 3.7 Flash | — |

By provider:

| Provider | Role today | Earlier roles |
|---|---|---|
| **Anthropic** | Primary assessor (panel member A); candidate in panel runs (Claude 5.5 Opus on run 68); also other benchmark work such as suite authoring | Candidate: Claude 5 Sonnet @ `high` on runs 28–35 and 43, Claude 5 Opus @ `low` on run 44. Second reader and claim verifier in stage 1 (runs 36–38) |
| **Google** | Candidate (Gemini 3.7 Flash); second or reference reader and claim verifier (Gemini 3.8 Flash) | Primary assessor (Gemini 3.7 Flash) until the promotion at run 39, and again on run 46 |
| **OpenAI** | Candidate; co-assessor (GPT-6 Sol) in panel runs from 2026-09-27 | Second reader and claim verifier: GPT-5.6 Luna on runs 28–35 and 52–56, GPT-5.6 Sol on run 39. Primary assessor: GPT-5.6 Sol @ `medium` on runs 43–45. The GPT-5.6 Luna grader roster was retired at runs 60 and 61 and is not to be re-proposed |

**Why Anthropic scores.** The constraint that chose it still holds:

- **OpenAI and Google** are both candidate providers, so neither can be the permanent primary: same-family
  self-preference bias would land on the grader whose verdict *scores*.
- **Anthropic** was not a candidate from run 44 (2026-09-12) until run 68 (2026-09-27), so it was the
  only provider eligible for every candidate of that period. An Anthropic candidate is now graded by the
  two-family panel below.

**What the 2026-09-03 position got wrong.** It recorded Anthropic as *"not planned as a model under
test"*, and therefore assessor-eligible in every configuration. Anthropic was a candidate on ten runs:
runs 28–35, graded by Gemini 3.7 Flash @ `high` with GPT-5.6 Luna as second reader and verifier, and
runs 43–44, graded by GPT-5.6 Sol @ `medium`. So **no provider is assessor-eligible for all three
candidate families.** An Anthropic candidate under today's roster trips the same-provider gate — the
launch returns 409 until the administrator acknowledges the notice, and the acknowledgment is stored in
`SameProviderAcknowledged` and disclosed in the report — while grading it with any other assessor puts
it on another grader's scale, which the comparison view keeps out of the figures and which runs 43–46
show can be larger than the spread between candidates. No decision is recorded on which of the two an
Anthropic candidate run takes; make it before launching one, not after.

### The Two-Family Assessor Panel

From harness 40 a run can be graded by a **panel** of two assessors from two providers, and this is the
arrangement for grading OpenAI and Anthropic candidates on one scale. The mechanics are in **Harness
Version 40 Updates**; this section is the strategy.

**Why a panel.** No single provider is assessor-eligible for both candidate families: any one assessor
is a same-family judge for one of them. The panel does not look for a neutral judge; it balances two
partial ones. If member A inflates its own family's candidates by $\gamma_A$ and member B its own by
$\gamma_B$, the gap each reads between the two families is off by $+\gamma_A$ and $-\gamma_B$, and the
panel mean's gap by $(\gamma_A - \gamma_B)/2$: zero when the two preferences are equal, halved when they
are not. Every index, statistic and chart reads the panel score; each member's own index is kept as a
diagnostic.

**Roster rules.** "Family" means provider, compared as `BenchmarkComplianceGuard.IsSameProvider`
compares it — not `BenchmarkRubricGapDetector.ModelFamilyOf`, which splits one vendor's model lines, while
family preference spans them.

| Role | Rule | How it is held |
|---|---|---|
| **Member A** (assessor) and **member B** (co-assessor) — the only roles that score | Two different providers | Launch refused (400) |
| | Neither is the model under test: take an older, or otherwise non-candidate, model of each family | Launch refused (400) when provider and model id equal the candidate's |
| | Fixed across every run you intend to compare | The panel is part of the `AssessorConfiguration` key; the diagnostics refuse runs graded by different panels |
| **Reference reader** (the second reader's slot, stored in the `SecondOpinion*` fields) | From a third family, neither a candidate nor a member; grades every answer, blind; never scores | Mode forced to `All` and blind; a start-dialog advisory, not a block, when it shares a provider with the candidate or a member |
| **Claim verifier** | From a third family, neither a candidate nor a member; checks the union of both members' charges once; sets no level, and from scoring method 13 its ruling on a critical-error quote settles a split between the two members | The same advisory |
| **Google** models | Non-scoring roles only: reference reader and claim verifier | Roster choice. Nothing in code names a vendor; the report's *Panel Disclosure* states which roles scored |

An older same-family member removes **self**-preference; **family** preference remains, and the panel's
balance is what handles it. The acknowledgeable same-provider gate applies to single-assessor runs only:
a panel run is balanced by construction and records no acknowledgment. If Google models become
candidates, the verifier and the reference reader move to another non-candidate family.

**Anchors instead of human calibration.** Overseer has no human-calibration feature, and the panel does
not add one. Three machine anchors, none of which scores, stand in its place:

1. **The third-family reference reader.** The asymmetry estimate, GapPanel − GapRef in the Model
   Comparison diagnostics, estimates the panel's residual bias on the gap between the members' two
   families. It is valid **only if the reference reader is neutral between those two families**; a reader
   with a preference of its own shifts the estimate by that preference.
2. **The verifier accusation audit.** How often each member's charges are overturned by tool-grounded
   verification, split by candidate family. A member whose charges against the other family fail more
   often than against its own shows family bias, measured by a neutral verifier on a narrower task than
   grading. It assumes the verifier is neutral, counts only charges the verifier could check, and is
   withheld below 10 ruled charges on either side.
3. **Structural safeguards.** A family-balanced panel, no self-grading, per-member indices, and a flag on
   every pair of entries whose ranking depends on which member graded (a judge-dependent pair).

Together they replace the assumption "both families self-prefer equally" with the weaker and checkable
"a third family is neutral between OpenAI and Anthropic". They cannot remove every assumption, and the
diagnostics' caveats say so. The interaction contrast, GapA − GapB, is the members' **total** same-family
preference; it does not measure the bias of the panel mean.

**Panels are the standard configuration.** From 2026-09-27, by the user's decision, future benchmark runs
are panel runs: two assessors from two families score, and the reference reader and the claim verifier
check them (the models and effort are in **Choosing grader models and effort**). What the reference reader
contributes then depends on which families are compared:

- **Anthropic candidates against OpenAI ones.** The reference reader's asymmetry estimate, GapPanel − GapRef,
  is the balance check, as described above.
- **OpenAI against Google, with no Anthropic candidate.** The panel mean carries about half of member B's
  OpenAI same-family preference. Member A (Anthropic) is itself neutral between the two families here, so the
  family gap table's GapB − GapA for that pair estimates that preference directly. The reader's GapRef is
  not neutral for this pair, because the reader is a Google model.

The reader stays worth selecting on every panel run anyway. It keeps the `SecondOpinionConfiguration` key
identical across the whole comparison set, including later runs with Anthropic candidates, and it still
catches answers both members got wrong the same way: a reader more than 15 points from the panel score, or
opposite to a critical-error verdict both members agree on, marks the answer DISPUTED.

**Limits of the reference reader.** It is an anchor resting on assumptions, and four of them are open:

1. **Neutrality is assumed.** The reader is a Google model, and Gemini 3.7 Flash is a candidate.
2. **Scale.** If the reader compresses score differences compared with the panel — a lenient reader bunched
   near the top — GapRef shrinks, and the asymmetry estimate absorbs part of the real capability gap as well
   as the panel's bias. The Model Comparison caveats say so; compare the reader's index spread with the
   panel's before reading the estimate.
3. **Sample size.** About 18 paired questions per suite give wide intervals. The estimate becomes
   informative over several suites.
4. **The two anchors are correlated.** The reader and the claim verifier are one model, and the blind reader
   sees the verifier's rulings.

A slope-corrected asymmetry estimate would address item 2. It is deferred, because it changes a published
diagnostic.

**The first runs.** Two panel runs under one panel — one OpenAI candidate and one Anthropic candidate —
produce the whole judge × candidate matrix directly; no preliminary grading phase is needed.

**Calibration keeps one job: judge succession.** A calibration of a panel run can compare against member
A, member B or the panel. When a member model is retired or replaced, calibrate the incoming model
against the member it replaces on stored runs before any new run uses it; with older-model judges this
is a recurring need.

**Comparability.** The panel is folded into the `AssessorConfiguration` Instrument key: member B's grader
fields are appended only when a co-assessor graded, so every single-assessor run's value is unchanged and
the key definition stays at version 2. Moving from one assessor to a panel is therefore **one**
instrument difference (Tier C), not two — but only when the earlier run already used the same reader in
`All` mode, blind. Because a panel run forces its reader to `All` and blind, a single-assessor run with a
`Flagged` reader, or an anchored one, also differs in `SecondOpinionConfiguration`, and two differing
instrument keys make the pair NotComparable. Two panel runs under the same panel and reader are
comparable on every grader key. In Model Comparison `AssessorConfiguration` must match, so an entry
graded by a different panel is excluded before the diagnostics run; the diagnostics' own gate — the same
member A, member B and, where present, reference reader across every run — covers what remains.

**Cost.** Two grader calls per answer and a second synthesis, accepted by design; the verifier stays one
pass over the union. The report prices member B's grading and synthesis as their own roles.

### What the staged migration completed

The 2026-09-03 plan had two stages: stage 1 kept Google as the primary through the remaining
OpenAI-candidate runs, with Anthropic as a blind second reader to measure it before it scored anything;
stage 2 promoted Anthropic to primary from the first Google-candidate run and rotated the second reader
to whichever of OpenAI and Google was not the candidate, so that every row held three distinct
providers. What happened:

1. **Stage 1 ran on runs 36–38** — GPT-5.6 Sol candidate, Gemini 3.7 Flash assessor, Claude as second
   reader and claim verifier: the first three-provider roster of the plan.
2. **The promotion happened on schedule.** Run 39 (2026-09-12), the first Google candidate, was graded
   by Claude 5 Opus @ `low` with GPT-5.6 Sol @ `medium` as second reader and verifier. Claude 5 Opus
   stayed primary at `low` through run 42.
3. **Runs 43–46 interrupted it deliberately.** The cross-model set included Anthropic candidates, so it
   was graded by GPT-5.6 Sol (runs 43–45) and Gemini 3.7 Flash @ `high` (run 46) — the grader-effect
   example above.
4. **The rotating second reader was followed and then replaced.** Runs 52–56 had GPT-5.6 Luna @
   `xhigh` or `high` as second reader and verifier for Gemini candidates, as stage 2 prescribed. From
   runs 57 and 59 a single fixed second reader and verifier, Gemini 3.8 Flash @ `medium`, grades every
   candidate; from runs 60 and 61 it is the user's deliberate roster, chosen because it is a different
   model from every candidate, the Google one included.
5. **The primary was strengthened twice**: Claude 5 Opus from `low` to `medium` by run 52, and Claude 5
   Opus to Claude 5.5 Opus at run 66. `AssessorConfiguration` is an `Instrument` key, so each move
   separates the runs after it from the runs before it in the comparison view.

**What the fixed second reader changes.**

- **It removes the stated cost of rotation.** While it stays unchanged, the agreement metric is
  comparable across candidate providers, not only within one.
- **On a Google candidate, the second reader and the verifier share the candidate's provider.** The
  report prints this for the verifier as *"the weakest available pairing"*. Both roles are advisory and
  nothing they produce is read by a scoring path, so the bias reaches the agreement metric and the claim
  counts, not the Intelligence Index.
- **The second reader and the verifier are one model.** The report says so too: under blind mode the
  second reader receives the verification findings, so a refuted claim and a harsh second reading on
  the same answer are one finding, not two independent ones.

**What stage 1 bought.** Claude graded answers on this suite beside Gemini before it scored any, so the
promotion was from a model whose behavior on the suite was already measured — per answer, under the
same rubrics, with `SecondOpinionMeanAbsDelta` and the disagreement list accumulating run by run. The
method still applies to any future assessor change: measure the prospective grader before promoting it,
and use a calibration run, which previews the comparison against any stored run at the cost of one
assessor pass and no candidate calls.

**What stage 1 cost.** Gemini 3.7 Flash — the grader that produced the Q1 "unverified" deduction and the
Q10 "hallucinates 'adamantium'" verdict that harness version 7 exists to fix — kept scoring through
stage 1. The exposure was smaller than run 7's, because the prompt fix applies to whichever model grades
and the new triggers fire on exactly those two shapes, but it was not zero. It ended at run 39.

**The staging rationale was the agreement data, not continuity.** An earlier draft argued for keeping
Gemini partly to preserve comparability with the seven existing Gemini-graded runs. That argument did
not hold: the `ScoringMethodVersion` bump to 6 already separated runs 1–7 from everything after on any
answer containing an out-of-rubric claim, and the item-analysis `ScoringMethodMixed` flag says so.
Continuity with older runs is not a reason to keep a grader.

### Use the strongest grader in the slot that scores

The stage-1 rule *"do not hop to a stronger Gemini in the interim"* kept the migration at one
comparability break instead of two, and is spent. Its general half — put the strongest grader available
in the primary slot, not in an advisory one — is what the moves to Claude 5 Opus @ `medium` and to
Claude 5.5 Opus applied.

Its cost argument has not survived. The 2026-09-03 figures — assessment at roughly 2% of a run's token
cost, a few seconds per answer, fully hidden inside the pipeline — were measured with a Flash-tier
assessor and no longer hold: **grading is now most of a run's cost.** On run 66 the candidate was 25%
of US$2.7247 and the grading roles took the rest, and on runs 62–67 the claim verifier alone took 38–56%
of each run's cost. Grading has been pipelined per question since the run-31 round, but a slow grader
can still be the critical path: run 52's second reader, GPT-5.6 Luna @ `xhigh`, took 21 m 17 s of the
run's 23 m 18 s. The advice stands; weigh it against these figures rather than the old ones.

### Choosing grader models and effort

Every grading role needs a model and a thinking or reasoning effort. The levels the model catalogs
(`Overseer/Services/ModelCatalogs/*.json`) offer differ by provider — Anthropic `low`–`max`, OpenAI
`none`–`max`, Google's fast models `low`/`medium`/`high` and some `minimal` — and `medium` exists for all
three. What the benchmark's record says about each role:

- **Roles that score need a strong model at moderate effort.** This is the rule of **Use the strongest
  grader in the slot that scores**. The assessor moved from Claude 5 Opus `low` to `medium`, then to Claude
  5.5 Opus. The grader effect can exceed the spread between candidates: runs 43–46 scored 70 / 68 / 72 under
  one grader and 97 under a Flash-tier assessor at `high`. That Flash-tier assessor produced the Q1 and Q10
  grading errors, and flagged 13 unverified claims where a stronger grader flagged 57–63, which starved the
  verifier.
- **The co-assessor must be a peer of the assessor.** A panel balances two judges. A weaker member adds its
  own noise and bias to half of every score, so the panel's balance assumes matched tier and effort.
- **An advisory reader can be cheaper**, because it never scores. A reader of comparable tier gives the most
  meaningful agreement figure (**The second reader is an independent reader, not an adjudicator**). A much
  weaker reader may also compress its scores, which weakens the panel balance check (**Limits of the
  reference reader**, item 2).
- **The verifier needs reliable tool use and careful reading**, and dominates cost. An economy tier at
  `medium` is the cost-sensible default. The verifier errors on run 36 came at `low`. The recorded wrong
  verdicts are the signal to move up a tier or to `high`.
- **Very high effort hurts graders.** Run 32 lost 3 of 5 second readings at `max` to JSON parsing, and the
  stage took 26 m 33 s; the roster moved to `high`. On run 52 a second reader at `xhigh` took 21 m 17 s of a
  23 m 18 s run. No documented case shows a benefit from `xhigh` or `max` for a grader.
- **The final synthesis runs on the assessor's configuration** and needs no choice of its own.

**The user's decision (2026-09-27).** Where the score is decided, a strong model, but **not the provider's
most expensive tier**; for the checking roles, Gemini Flash. In the model catalogs, with list prices per
1M tokens (input/output) on 2026-09-27:

| Provider | Top tier: **not recommended** for grading | Recommended grading tier | Cheaper tiers |
|---|---|---|---|
| Anthropic | Claude Fable ($10/$50) | **Claude Opus** (5.5 Opus $4/$20) | Sonnet |
| OpenAI | GPT Astra (GPT-6 Astra $10/$50) | **GPT Sol** (GPT-6 Sol $2/$10) | Luna |
| Google | Gemini Pro | — | **Gemini Flash** (3.8 Flash $0.75/$3.75), Flash-Lite |

The top tiers cost 2.5 times (Fable against Opus) and 5 times (Astra against Sol) as much. Nothing in the
benchmark's record shows that grading needs them, and the Opus and Sol tiers already carry the documented
improvements above.

**Recommendations.** They are given by **model family**, not version: a version changes with every
release, while a family name lasts.

| Role | Model | Effort | Also |
|---|---|---|---|
| Assessor | **Claude Opus**, not Claude Fable | `medium` | Not the model under test. When a set's candidates include the newest Claude Opus, use the previous Claude Opus version for every run of the set. In a single-assessor run with an Anthropic candidate, see the provider rule in **The roster today, and why Anthropic is primary** |
| Co-Assessor | **GPT Sol**, not GPT Astra | `medium` (the same as the assessor) | Never the model under test. When a set's candidates include the newest GPT Sol, use the previous GPT Sol version for every run of the set |
| Second Reader | **Gemini Flash** (not Flash-Lite) | `medium` | A different provider from the assessor. When the candidate is a Gemini Flash model, use a different Flash version, and expect the weaker same-family pairing the launcher warns about |
| Reference Reader | **Gemini Flash** (not Flash-Lite) | `medium` | The same model on every run you compare. Google is the third family beside the Anthropic and OpenAI members |
| Claim Verifier | **Gemini Flash** (not Flash-Lite) | `medium` (`high` if its rulings are often wrong; never `low`) | The same as the reader. The report already notes that one model in both roles makes their findings correlated |
| Report writer | **Claude Opus** or **GPT Sol**, from a family other than the model under report; not Claude Fable or GPT Astra, and not an economy tier (Flash, Flash-Lite) | `medium` (`high` if its documents often need the repair turn or lose items to validation; never `low`) | Never the model under report: it is refused, and a writer from the same provider needs a warning acknowledged. Chosen on the Model Comparison wizard's Write step, in the launcher's optional **Report Writer** field for a run's own two documents (the Executive Summary and the Root Cause Analysis), and in the run report's **AI Reports** tab; for a run's documents a writer from the candidate's provider is allowed after a warning and an explicit confirmation, but prefer another provider — the assessor's model is a good choice, and one sharing a family with neither panel member is better where the roster allows. The Executive Summary is short prose, the Root Cause Analysis long and number-dense, so give the latter the model you trust most with exact figures (`high` if it often needs repair); each document can have a different writer. Not a comparability key. It scores nothing and writes from computed figures; its documents go to readers outside the team, and one to three calls per document (the first, a repair turn, a headline rescue) keep the cost small. See `ai-benchmark-report-pack.md` |

All roles avoid `xhigh` and `max`. Today's roster matches — Claude 5.5 Opus, GPT-6 Sol and Gemini 3.8
Flash, all at `medium` — for a set whose candidates include neither Claude 5.5 Opus nor GPT-6 Sol. A set
that includes either takes the previous version of **both** members, Claude 5 Opus and GPT-5.6 Sol, for
every run of the set, so the whole set shares one panel; runs 68–72 were graded that way.

**Where the recommendations appear.** The launcher's grader info popups, the *How the graders work*
guide (its section *Choosing grader models*) and the Model Comparison Write step's writer info tip name the same
**families** — Claude Opus, GPT Sol, Gemini Flash — and the top tiers not to use, Claude Fable and GPT
Astra, with price ratios but no versions or prices. The run report's **AI Reports** tab has a report
writer info tip with per-document advice — the Executive Summary short, for a strong writing model at
medium; the Root Cause Analysis long and number-dense, for the strongest scoring-tier model trusted
with numbers, at medium or high, at several times the cost — naming Claude
Opus and GPT Sol, the economy tiers (Flash, Flash-Lite) and the top tiers to avoid. The launcher's **Report
Writer** info tip names no family: it asks for a strong model from another provider than the model under
test, such as the one used as an assessor. The table in **The roster today, and why Anthropic is primary**
names the exact versions. The project skills name no model or family at all and point here. When a
provider renames or re-prices a line, this subsection, the roster table, the popups in
`benchmark.component.html` and `run-tab/benchmark-run-tab.component.html` (the Report Writer tip included), the guide component, the shared writer
advice behind the two wizards' Write steps' and the AI Reports tab's info tips
(`run-ai-reports/report-writer-advice.ts`) and the AI Reports tab's info tip
(`run-ai-reports.component.html`) are the places to update.

**Two consequences of the co-assessor rule.**

- GPT-6 Sol has also been a candidate. A run whose candidate is GPT-6 Sol is refused with GPT-6 Sol as
  co-assessor, and the launcher shows this before Start. Such a run uses the previous Sol version, GPT-5.6
  Sol ($4/$20), which is a different instrument, so it is not comparable with runs graded by GPT-6 Sol.
- The co-assessor shares a family with the other OpenAI candidates. That is the panel design; **Panels are
  the standard configuration** in **The Two-Family Assessor Panel** covers it.

### Model batches

A **model batch** (Run Benchmark → *Models* → *Model batch*) runs several candidates one after another
under **one** roster, profile, prompt option set, target and build, which is what a model-selection set
needs. Its guardrails, evaluated on the server and shown in the launcher's *Batch Readiness* card, put the
rules of this section into the launcher, for the whole set at once instead of run by run:

| Rule here | Guardrail |
|---|---|
| A scoring grader is never a model under test | **MB-B03**, a blocker: the assessor or co-assessor is a candidate (and the picker offers neither as a candidate, *Grades this batch*) |
| The report writer is never the model under report | **MB-B04**, a blocker (*Writes its reports*) |
| A panel's members come from two providers | **MB-B05**, the launcher's own refusal |
| Candidates of several providers need a two-family panel | **MB-W01**, a warning to acknowledge |
| The reference reader and the claim verifier are neutral anchors | **MB-W02** (one of them is a candidate), a warning; **MB-A03** (it shares a provider with a candidate or a panel member), advice |
| Every role avoids `xhigh` and `max` | **MB-W04**, a warning |
| A claim verifier is configured | **MB-W03**, a warning |
| The co-assessor is a peer of the assessor | **MB-A05**, advice, when their effort differs |
| A reference reader is configured | **MB-A04**, advice |
| A same-provider assessor or writer is acknowledged | **MB-W10** and **MB-W08**, asked once for the batch and passed to each affected member as its acknowledgment |
| One roster for the whole set | **MB-A10**, advice, when the roster differs from the target's most recent completed run; held fixed inside the batch by construction, and an edit of a grader's configuration mid-batch stops it (**MB-R2**) |

The guardrails name configured models only; the families and efforts to choose are the recommendations
above. The batch's settings, guardrail catalog, run-limit calculation, execution, progress dialog,
alerts and API are in [`ai-benchmark-model-batches.md`](ai-benchmark-model-batches.md).

### The second reader is an independent reader, not an adjudicator

| Role | Model choice | Why it does or does not work |
|---|---|---|
| **Adjudicator** — meant to be *more right* | A stronger model | **Does not work as designed.** The first verdict stays authoritative for scoring, so the better model's verdict is recorded and then ignored. If you trust a model more, make it the primary assessor |
| **Independent reader** — meant to detect *fragile verdicts* and measure agreement | Comparable tier, **different provider** | **This is what the feature is for.** Disagreement means two competent, independently-biased readers reached different conclusions |

Stage 1 deliberately placed the *stronger* model in the second-reader slot, which the table warns
against as a permanent arrangement. That was acceptable because it was temporary and its purpose was
measurement rather than adjudication — observing the prospective primary before promoting it — and it
ended with the promotion at run 39.

Today's arrangement is the other way round: a Flash-tier second reader beside an Opus-tier primary, from
a different provider on every OpenAI candidate but not on a Google one. It is not the *comparable tier*
the table describes, and it is not an adjudicator either — its verdict does not score. Read a
disagreement as a reason to open the answer, not as evidence that the primary was wrong.

The Intelligence Index comes from the primary assessor alone, so neither the rotation of stage 2 nor
its replacement affected it. Changing the second reader moves the `SecondOpinionConfiguration`
`Instrument` key and starts a new agreement population.

### Names

Until 2026-09-27 this role was called the **second opinion**. The name suggested an adjudicator whose
view can prevail, and the role never prevails: the subsection above says so. In a panel run the
co-assessor is the second grader, so *"second"* was wrong there too. The role now has one name per kind
of run:

| Run | Name | Why |
|---|---|---|
| Single-assessor | **Second Reader** | An independent reading of the same answer that never scores. This document already used "second reader" throughout |
| Panel | **Reference Reader** | A third, non-scoring reading that anchors the panel. The run view already used this name |

Rejected: *Second Assessor* (confusable with *Co-Assessor*, and implies that it scores); *Auditor* and
*Adjudicator* (imply an authority the role lacks); one name for both runs (the jobs differ).

**The boundary of the rename.** "Second opinion", in any capitalization or hyphenation, was replaced
**wherever a person reads it**. Where the run is known, the text says *Reference Reader* for a panel run
and *Second Reader* otherwise; where no run is known, it says *second reader or reference reader*.

| Renamed | Where |
|---|---|
| Admin UI | Every label, hint, popup, notice, badge title, status chip, stage text and cost-panel role in `Overseer/ClientApp/src/app` |
| Copied diagnostics text | The diagnostics builders in `benchmark.component.ts` (`runDiagnosticsTextFor` and its helpers, reading the run state of `state/benchmark-active-run.monitor.ts`), and the *Board delivered — …* line on both ends (`BenchmarkReportBuilder.cs`) |
| Markdown run report | Every heading and sentence in `BenchmarkReportBuilder.cs`: `### Second Opinion Assessor` is now `### Second Reader` or `### Reference Reader`, `**Second Opinion (model):**` is now `**Second Reader (model):**`, and `**Second Opinion Tokens:**` is now `**Second Reader Tokens:**` or `**Reference Reader Tokens:**` |
| Multi-run cost role | `BenchmarkGroupAnalysisService.SecondOpinionRole`'s value, *Second reader*, and `ReferenceReaderRole`, *Reference reader*, for panel runs |
| Server messages reaching the UI | `BenchmarkRunLauncher`, `BenchmarkService`, `AdminBenchmarkController`, `SystemConfigUsageGuard` |
| Comparability key **label** | The display text is *Second reader configuration*. The key **name** `SecondOpinionConfiguration` stays |
| Log message templates | The `_logger.Log*` calls in `BenchmarkService.cs` |
| Documentation and project skills | Current-state text |

| **Not** renamed | Why |
|---|---|
| **Text sent to a grading model**: the second-reading prompt in `BenchmarkAssessmentPrompt.BuildSecondOpinionBody` (including `--- SECOND OPINION ---` and *"for a second reading"*) and the synthesis prompt's *second-opinion verdicts* lines | It is what the graders read. Changing it changes their input and moves comparability between runs, which is reserved for a deliberate round. `BenchmarkAssessmentPromptTests` and `PromptSegmentationTests` guard it |
| Code identifiers: `SecondOpinion*` properties, methods, DTO fields, TypeScript members, element ids, CSS classes | Identifiers are the wire and schema contract. Renaming them would mean an EF Core migration of 35 columns and changes to both API ends, for no reader-visible gain |
| Database columns, stored enum and trigger values (`All`, `Manual`, the `SecondOpinion` row status, the `secondopinion` stage), `localStorage` keys and fields, the comparability key **name** | Persisted or wire values, which change only in a plan that migrates both ends |
| Stored rows written before the change: an old `SecondOpinionError` text, a stored multi-run analysis's role key *Second opinion* | History is not rewritten. The multi-run view maps the legacy role key to *Second reader* for display |
| Code comments | They describe the `SecondOpinion*` identifiers they sit beside |
| History: the *Harness Version N Updates* sections and dated rounds of this document, and reports exported before the change | Records of what was true at the time. The naming note at the top of this document covers them |

Reports are generated from the database when they are exported, so re-exporting an old run's report uses
the new names. Only files already exported keep the old wording.

### Blind vs. Anchored Second Readers

From Harness Version 11, the second reader is **blind by default** (`SecondOpinionBlind = true`). In earlier versions (Harness 4–10), the second reader received the first assessor's score, critical error flag, and full commentary, preceded by the notice that the first verdict was "severe enough".

> **Harness 11 Migration Note & Harness 12 Backfill:** While Harness 11 added the `SecondOpinionBlind` property defaulting to `true` in code and the seeder, the original database migration set `defaultValue: false` without backfilling existing rows. Consequently, the existing default scoring profile in production remained anchored, and benchmark run 11 executed anchored. Harness 12 resolved this via migration `20260904214142_AddBenchmarkAgreementDirection`, which explicitly backfilled `SecondOpinionBlind = 1 WHERE IsDefault = 1`. Runs starting from Harness 12 truly grade blind under the default profile.

Anchored second readers suffer from anchoring bias: models instructed to review an existing score systematically regress toward the anchor rather than evaluating independently. While anchored evaluations can be useful for human-style appeals or error reviews, they do not produce an authentic inter-rater agreement metric. Under blind mode, the second reader receives only the question, rubric, answer, and any objective claim verification findings, ensuring `SecondOpinionMeanAbsDelta` and `SecondOpinionMeanSignedDelta` represent true inter-rater variation and direction. Agreement statistics between blind and anchored runs are **not comparable**.

### Grade everything twice

Best practice for rated evaluation — in ML evaluation and in the psychometrics it borrows from — is **two
independent raters over the whole set, with inter-rater agreement reported**. Selective re-grading is the
compromise for when that is unaffordable, and it is not unaffordable here.

Full double grading buys three things selective re-grading cannot:

- **An unbiased agreement rate.** Under selective re-grading the disagreement rate is conditioned on the
  first grader's own uncertainty, so it measures nothing about the instrument. Stage 1's value rested on
  this, and every agreement figure since does too.
- **Symmetric coverage of the failure mode that matters most.** A first grader that is *confidently
  wrong* produces no trigger at all — no critical error, no fabrication vocabulary, no low score. That
  answer is invisible to every trigger, and it is exactly the one a second reader catches.
- **Less machinery.** No median, so no post-scoring pass, no third execution stage, no cap.

**Recommendation: `SecondOpinionMode = All`**, with `Flagged` and `FlaggedAndOutliers` held in reserve for
a large suite where assessor cost becomes binding.

**In a panel run** the two members are the double grading. Both grade every answer, blind to each other,
and their agreement is measured by `PanelMeanAbsDelta` and `PanelIntraclassCorrelation`, with *MEMBERS
DISAGREE* on each answer they split on. The recommendation of `All` above, and the *Recommended* badge on
*Every answer (double grading)* in the launcher, apply to single-assessor runs. A panel run's reference
reader reads every answer, blind, whatever the mode, and has a different job (**The Two-Family Assessor
Panel**).

### Choosing second-reader and reference-reader settings

**No second-reader or reference-reader setting changes any score, index, chart or item statistic.** Each
setting changes only how much of the grading is checked, what the agreement figures mean, cost, wall time
and comparability. The launcher's *How the graders work* guide carries the same text in plain language
(its sections *Choosing coverage*, *Turning the second reader off*, *The Reference Reader* and
*Recommended settings*), and fills in the selected scoring profile's own threshold, outlier delta, minimum
sample and Blind setting where this subsection gives the Standard profile's defaults. The two are kept in
step: a change to the triggers (`BenchmarkService.ResolveSecondOpinionTrigger`) or to the 15-point
disagreement threshold (`BenchmarkService.SecondOpinionDisagreementPoints`) updates both.

**Coverage in a single-assessor run.** The launcher's *Coverage* setting (`SecondOpinionMode`, defaulted
from the scoring profile and overridable per run) decides which answers the second reader reads:

| Setting (single-assessor) | Answers read | Agreement figure | Extra cost | Wall time |
|---|---|---|---|---|
| *None* or *Never* | none | none; the report states how many answers a trigger would have picked | none | none |
| *Only flagged answers* | answers that raised a flag (list below) | conditioned on the assessor's own doubts: agreement on suspicious verdicts only. Zero coverage when the candidate does well | lowest | none (runs inside the per-answer pipeline) |
| *Flagged answers and statistical outliers* | flagged, plus answers more than the profile's outlier delta (default 25) below the run median | conditioned | low | **adds a final stage** after scoring |
| *Flagged answers plus a sample* | flagged, topped up to the profile's minimum sample (Standard: 4), lowest scores first, deterministically | conditioned plus a low-score sample; always some figure | low, bounded | none |
| *Every answer (double grading)* | all | **unbiased** inter-rater reliability. Also catches a confidently wrong assessor that raises no flag | one call per answer | small (pipelined) |

*Flagged answers plus a sample* is the Standard profile's default, and *Every answer (double grading)*
is the recommendation for runs used to compare or select models (**Grade everything twice**). *Blind*
(a scoring profile setting, on by default) is the only setting that gives true inter-rater agreement:
anchored readers regress toward the anchor (**Blind vs. Anchored Second Readers**).

**The flags.** An answer is flagged, in this order, when:

1. the assessor found a critical error;
2. the claim verifier refuted one of its claims (needs a claim verifier);
3. the assessor's comment describes a defect its verdict does not reflect;
4. accuracy was docked on the assessor's own knowledge ("not in rubric") or on a claim it could not
   verify;
5. accuracy was docked with no defect named;
6. an omission was docked as an accuracy error;
7. one dimension collapsed while the others are high, with no reason given;
8. unverifiable claims come with low accuracy;
9. the quality score is below the profile's threshold (Standard: 50; 0 turns this trigger off and leaves
   flagging to the others).

**Turning the second reader off.** Choosing *None*, or coverage *Never*, leaves every score, index and
chart exactly as it would otherwise be. It gives up the DISPUTED marks, the agreement figures, and the only
check that catches an assessor that is confidently wrong. The report still counts how many answers would
have been read, and a run without a second reader differs from one with it in one instrument key,
`SecondOpinionConfiguration`.

**The reference reader in a panel run.** With a co-assessor, two graders already score every answer and
their agreement is measured, so a second reader for agreement would only repeat it. The slot becomes the
reference reader, whose question is whether the panel is balanced between its members' own families. Its
coverage is fixed: every answer, blind, whatever the mode or the profile says (the launcher shows the fixed
line *Every answer, blind — a third reading. Fixed in a panel run.* in place of the Coverage selector). It
never scores. It costs about one extra call per answer; from current list prices (a reader at
$0.75/$3.75 against members at $4/$20 and $2/$10 per 1M tokens) that is roughly **a tenth of the
per-answer grading cost**, not yet measured on a real run. Choose a family that is neither a panel member
nor, ideally, a candidate, and keep the same model and settings on every panel run you intend to compare.
Selecting *None* changes no score, and gives up:

- the balance check (the asymmetry estimate and the reference-dependent pairs);
- the reader's index;
- the reader's DISPUTED marks.

**Recommended settings.**

| Scenario | Graders | Second or Reference Reader | Coverage | Claim Verifier |
|---|---|---|---|---|
| **Standard: comparing or selecting models (panel)** | Assessor **Claude Opus** and Co-Assessor **GPT Sol**, both `medium`; neither is the model under test | Reference Reader **Gemini Flash**, `medium`, on **every** panel run, the same model each time | Fixed: every answer, blind | **Yes**, Gemini Flash, `medium` |
| Single-assessor comparison or model selection | Assessor **Claude Opus**, `medium` | Second Reader **Gemini Flash**, `medium` | **Every answer**, blind | **Yes**, Gemini Flash |
| Single-assessor routine or diagnostic run (for example checking the chat after a fix) | As above | Second Reader | Flagged answers plus a sample | Yes, if the run's findings will be analyzed; otherwise optional |
| Quick smoke test, or checking a speed, cost or UI change | As above | Optional | Only flagged answers | **No** |
| Large suite on a tight budget, single-assessor | As above | Second Reader | Only flagged answers, or with outliers | Optional: it is the largest grading cost |
| Trying out a prospective new assessor | — | Not a reader job: use a **Calibration** or *Try another assessor* on a stored run | — | — |

In every scenario, keep all grader choices the same across the runs you intend to compare: each is part of
the run's instrument. The model choices are explained in **Choosing grader models and effort**.

### The claim verifier: what it changes, and when to run it

The claim verifier sets no level, and it is usually the most expensive grading role, so whether to run it
is a real choice. This subsection states what it does from the code (line numbers as of 2026-09-27). The
guide's section *The Claim Verifier* is its plain-language form, and the launcher's Claim Verifier popup
summarizes it.

**When it runs.** Once per answer, right after the assessor — and in a panel run the co-assessor — has
graded it, and before the second-reader triggers (`BenchmarkService.cs` ~2482–2515). It runs only when a
grader raised something checkable (`NeedsClaimVerification` ~7963, `NeedsClaimVerificationOrAccusation`
~8401):

- an unverified claim;
- a critical-error quote;
- an out-of-rubric basis for an accuracy deduction;
- a sentence the grader accused of being false (`Benchmark:ClaimVerification:AccusedQuotesEnabled`).

**An answer with no charge costs nothing.** A run-level backfill (~3317–3399) also checks contested and
disputed answers. In a panel run it is one pass over the union of both members' charges, and each item
records which member raised it.

**What it has.** The read-only game tools of `Benchmark:AllowedTools`: the GnollHack and NetHack wikis,
the knowledge base, source code search and view, and the monster, item and artifact lookups. Its budget
is 15 tool calls, 8 iterations, 12 model calls, 300 s and a 16,000-token output cap (`appsettings.json`
~289–296). It sees:

- the question and rubric, as context only;
- the game board;
- the disputed items, with the answer text around each quote;
- the grader's evidence, as a counter-claim under adjudication;
- the candidate's own tool calls, as untrusted leads.

**What it outputs.** For each item, *Supported*, *Refuted* or *Indeterminate*, with a citation and a
basis. A ruling without a citation, or with a dead one, counts as Indeterminate.

**Effect on scores.** It changes no level. From scoring method 13, its ruling on a critical-error quote
settles a split between the two panel members.

- **Scoring method 12 and earlier: none.** A rescore recomputes from the stored levels and
  critical-error flag only (`BenchmarkService.cs` ~6972–6989). No path lifts the critical-error cap,
  and the report calls the role *"Advisory throughout"*.
- **Scoring method 13, panel runs: one-member critical-error splits only.** When only one member flags
  a critical error, the verifier's effective verdict on that member's quote decides the panel score:
  Refuted upholds the cap for both members, Supported lifts it, and Indeterminate or no ruling keeps the
  average of the two members' scores (`BenchmarkCriticalErrorResolver`). It never overrides two
  agreeing members, and it never moves a level. A single-assessor run's score is unchanged. See
  *Harness Version 45 & Scoring Method Version 13 Updates* (§ 2).

**What it changes around the scores:**

- **Marks on the answer.**
  - *Refuted claim*: the answer contains a false fact. This is the second-highest second-reader trigger.
  - *Contested critical error*: the quote the grader called wrong is actually true.
  - *Contested accuracy deduction*: a deduction rested on something false, or on a sentence that is
    actually true.
- **The evidence-informed re-grade** (single-assessor runs only). For a contested answer, the assessor
  grades once more with the evidence in hand. The result is stored beside the original and shown in the
  report as how far the index *would* move. It never replaces the score.
- **Report figures.** The *Evidence-informed* and *Verification-cleared* sensitivity lines, and the *Claim
  Verification Yield* line (claims checked, supported, refuted, cost per claim, share of run cost).
- **The blind second reader** (and the reference reader) receives its rulings.
- **Panel runs.** The **accusation audit**: how often each member's charges were overturned, split by
  candidate family. It is the panel's second balance check, beside the reference reader.
- **Suite Health.** Refuted claims become knowledge-base topic candidates. Supported claims outside the
  rubric become rubric-gap candidates.
- **Synthesis.** The run synthesis is told what was supported and refuted, so it does not call a true
  statement a fabrication.

**Why it is worth using.** Graders make factual mistakes, and without a verifier a wrong deduction is
invisible: the score is quietly too low, and nothing marks it. Documented cases:

- 3 of 5 published critical errors on one series were grader mistakes (runs 28, 31, 35). The blind second
  reader agreed with one of the false ones.
- On run 53 the assessor called true facts "fabricated" on 7 of 18 answers.
- On runs 40 and 41 the assessor docked statements that the source confirmed verbatim, on 7 of 18 and 8 of
  10 docked questions.

The verifier is what tells the administrator which answers to re-assess, which rubrics are missing facts,
and which facts the chat assistant gets wrong. The last feeds knowledge-base and chat improvements, the
benchmark's first purpose.

**Its limits.** It is a model too. 43 wrong verifier verdicts are recorded to date (in the
`server_benchmark_to_chat_transfer` skill), some of which drove wrong re-grades. A ruling is evidence for a
human decision, not a verdict.

**Cost.** It is the most expensive grading role on recent runs: 38–56 % of each run's cost on runs 62–67,
even at economy-tier prices, because each check makes several tool calls. On run 14 it took 67 % and
refuted nothing.

**Without it.** Scores are unchanged, except that from scoring method 13 every one-member critical-error
split on a panel run stays averaged (*Unresolved*). The report prints *None selected* with the count of unchecked claims.
Every item listed above is lost, and the `ClaimVerifierConfiguration` instrument key differs.

**When to use it, and when not.**

- **Use it** on runs you will analyze, publish, or use to choose models; on runs whose findings feed chat
  or knowledge-base fixes; on every panel run (the accusation audit needs it); and on a new suite or
  rewritten rubrics.
- **Skip it** on quick smoke tests, re-runs that check a speed, cost or UI change, and large suites on a
  tight budget where only the score matters.

### Two gaps the gating does not close

1. **Nothing checks whether the assessor and the second reader share a provider.** The same-provider
   gate covers *candidate versus assessor* only. The start dialog carries an advisory and the report a
   disclosure. **Advisory, not a block.**
2. **A suite's assessor changing between runs is advisory too.** The start dialog warns when the selected
   assessor differs from the most recent completed run of the same suite. That is meant for exactly such
   a moment — the stage-2 promotion at run 39, or a change of assessor model such as the one at run 66.

### Keep suite authoring separate from grading

Anthropic is used for other benchmark work, including suite authoring, as well as being the primary
assessor. Keep the authoring configuration distinct from the grading one: a model that wrote a rubric is
not a neutral reader of answers against it, and the two roles drifting onto one System AI Configuration
would make that impossible to see.

---

## 4. Suite Health and Item Analysis

A benchmark measures models, and after a while it also needs measuring. This section is about the
second thing: which items no longer discriminate, which carry a difficulty weight that does not
match how they behave, whether a rubric's own citations still resolve, and where the suite is
silent about the game.

**Every finding here is read-only.** The Suite Health panel's only outward action is "open this
question for editing", and there is deliberately no endpoint behind any of these reports that
writes a question, a rubric, or a difficulty rating.

### Stable item identity, and the reorder bug it fixes

Before harness version 7, a stored answer was tied to its question by `OrderIndex` alone.
`ReorderQuestions` rewrites `BenchmarkQuestion.OrderIndex` and touches no stored answer, so after
any reorder every earlier run displayed its answers **against the wrong questions** — silently,
with no error and no flag. That was a correctness bug in the existing screens, independent of any
analysis built on top.

- **`BenchmarkRunAnswer.BenchmarkQuestionId`** (nullable FK, `DeleteBehavior.SetNull`) is the
  stable link. `SetNull` rather than `Cascade` because a run is a historical record: deleting a
  question from a suite is suite maintenance, not history revision, and a null FK renders as
  "question deleted".
- **`BenchmarkQuestion.ItemRevision`** (int, default 1) is bumped at exactly the point that
  already clears the difficulty snapshot — a change to the question text, its band, or its rubric.
  An edited question is a **different item**, and its statistics must not straddle the rewrite.
- **`BenchmarkRunAnswer.ItemRevisionUsed`** records the revision an answer was produced against.

The `AddBenchmarkQuestionIdentity` migration backfills the link where it is unambiguous: the
answer's run belongs to the suite, and the suite holds exactly one question at that order index
with that exact text. Everything else is left null, and **everything downstream excludes an
unlinked answer rather than guessing** — a wrong link would corrupt every figure built on it, and
unlike a missing one, invisibly. `ItemRevisionUsed` is deliberately *not* backfilled: a historical
answer was produced against whatever the question said at the time, which is unknowable from the
migration. Null means "unknown revision", is reported per item as `UnknownRevisionCount`, and is
included in the statistics — dropping it would empty the table for every suite that already has
runs, and assuming it matches the current revision would be a claim the data does not support.

Anything that merges questions with answers now prefers the FK and falls back to the order index
only where there is none.

**Suite Health reads the live questions; everything about runs reads the runs** (2026-09-24). Suite
Health's subject is today's question, so it keeps passing the live suite. Group statistics, Multi-Run
analysis and Model Comparison compute over `BenchmarkRunExam.Build(runs)`: one question per
`BenchmarkItemAnalysis.QuestionKey` (`BenchmarkQuestionIdUsed ?? BenchmarkQuestionId`), with the text,
order, rubric, revision and weight the runs recorded. A question deleted since stays in that exam
through `BenchmarkQuestionIdUsed`; one added since is not part of it. The run progress dialog lists a
run's own answers under their stored order index and text. Re-grading reads each answer's recorded
rubric and the run's recorded board. See § *Runs Are Independent of Later Suite Changes*.

### Item statistics

`BenchmarkItemAnalysis` — pure computation over stored runs, no AI calls, no writes.

| Statistic | Definition |
|---|---|
| `RunCount`, `DistinctModelCount`, `DistinctAssessorCount`, `DistinctScoringMethodVersionCount` | Sample size and its confounds. All four are shown everywhere the statistics are, because a mean over three runs by one model says something quite different from the same mean over twelve runs by four models, and neither is visible from the mean |
| `MeanQuality`, `MinQuality`, `MaxQuality`, `StdDev` | Over `Ok`, scored answers |
| `EmpiricalDifficulty` | `100 − MeanQuality` |
| `AssessedDifficulty`, `DifficultyDelta` | The a priori rating and its gap from the empirical one |
| `Discrimination` | Mean quality among runs in the top half by Intelligence Index, minus the bottom half. **Suppressed below 4 runs**, where the split is one run against one run |
| `MeanToolCalls`, `BudgetBoundFraction` | Fraction of runs at or above 90% of the question's tool budget |

Flags, all advisory:

- **`Saturated`** — mean ≥ 97 with a spread ≤ 3. The item carries little information and inflates
  every index equally.
- **`Miscalibrated`** — `|DifficultyDelta| ≥ 25`. The weight this item contributes to the
  Intelligence Index does not match what models actually score on it.
- **`Unstable`** — spread ≥ 30. Either a genuinely discriminating item or an ambiguous one; a
  human decides which.
- **`BudgetBound`** — at least half the runs were at or above 90% of the budget. The cap, not the
  model, may be setting the score.
- **`AssessorConfounded`** — more than one assessor graded the item's runs, so its spread mixes
  candidate ability with grader severity. Fires on suite 5 from the stage-2 assessor promotion
  onward.
- **`ScoringMethodMixed`** — more than one scoring method version. A run graded under method 5 and
  one under method 6 grade accuracy by different rules — method 6 forbids the unverified-claim
  deduction method 5 permitted — so their scores are not the same measurement. Fires on suite 5 as
  soon as harness version 7 ships, which is precisely when a reader needs to be told.

When either confound flag fires, **every other statistic on the row is confounded** rather than a
measurement, and the row is presented that way. Below 4 runs the whole row is marked
`InsufficientData`; the row is still shown, because seeing it is how an operator learns the suite
needs more runs.

> **The non-writeback rule.** `EmpiricalDifficulty` is **never** written into
> `BenchmarkQuestion.AssessedDifficulty` — not automatically, and not by a one-click action,
> because no such action exists anywhere in the API or the UI. `AssessedDifficulty` weights the
> Intelligence Index, so deriving it from the scores it weights is circular: a model that does
> badly on an item would retroactively reduce that item's weight, flattering the very run that
> produced the number. The delta is *reported* so a human can re-author the question or re-rate it
> deliberately.

### Rubric gaps from recurring unverified claims

`BenchmarkRubricGapDetector` consumes the `UnverifiedClaimsJson` that harness version 7 records,
grouped by question **and revision**. No AI calls, no embedding service.

- **Clustering**: lowercase alphanumeric tokens, a short stopword list, Jaccard similarity ≥ 0.6.
  Deliberately simple and explainable — a human reads every cluster anyway, so the cost of a
  slightly loose cluster is a moment's reading, while the cost of an opaque similarity model is
  that nobody can say why two claims were grouped.
- **Model family**: `provider` plus the first two hyphen-separated segments of the model id, so
  `gpt-5.6-luna` and `gpt-5.6` are one family and `gpt-5.6` and `gemini-3.7-flash` are two. The
  provider is part of the key because the verdict rests on the families being *independent*.
- **Verdict**: a cluster raised by **two or more distinct families** is `LikelyRubricGap` and is
  surfaced for a human to fold into the rubric. A cluster from one family is `LikelyHallucination`
  and is **not** presented as a suite issue — it is a finding about that model, already visible on
  its own run.

This is the defensible form of "let the models under evaluation improve the benchmark". The
indefensible form — asking a candidate what the answer key should say — lets a model argue its own
score up. What happens here is narrow: a claim becomes evidence about the *rubric* only when
independent families raise the same one, and even then it is surfaced rather than applied.

### Rubric source-citation validation

`BenchmarkRubricCitationValidator` parses the `**SOURCE**` convention and resolves what it finds
against the running indexes. No AI calls.

- **File paths** (`src/o_init.c`, `include/objclass.h`) — resolved through `SourceCodeService`.
- **Backticked symbols** (`` `MH_GNOLL` ``) — resolved through `FindDefinition`. A backticked span
  that is prose rather than an identifier is skipped, so it does not become unresolvable noise.
- **Line numbers are parsed and reported but never validated.** They drift with every commit, and
  permanent false alarms train an operator to ignore the whole panel.
- **Wiki titles** — resolved where a title lookup exists; otherwise reported as `NotValidated`,
  explicitly. "We did not check" and "we checked and it is fine" are different facts, and a panel
  that conflates them is worse than one that omits the row. The report also states whether the
  source index had finished building, because an unresolved citation means little if it had not.

### Coverage gap analysis

The **only** AI-using part of this section: an explicit admin action with an explicitly selected
model, exactly like the existing difficulty-rating action, and gated by the same spend caps.

Guardrails, all requirements rather than guidance:

- The model receives the suite's **question texts only** — no rubrics, no answers, no scores, no
  item statistics. Withholding the scores is the point: a model shown which questions models did
  badly on would report gaps that flatter or punish particular runs, and the resulting suite would
  encode last run's outcome rather than the domain.
- The result is a **read-only report**. Nothing is written into the suite, and no endpoint exists
  that would write one.
- No generated question or rubric may be inserted without human editing and approval.
- **A gap with no source location is discarded by the parser.** A draft rubric that cannot cite a
  source is not usable as an answer key.
- The analysing model is **disclosed on the report** — display name, provider, model id, thinking
  level, and its token cost — as a difficulty rating discloses its assessor. It is not snapshotted
  onto the suite, because the report is not persisted either.
- **Keep the authoring configuration distinct from both graders'.** Under the staged assessor
  migration Anthropic occupies the second-reader slot from the next run onward, so an Anthropic
  authoring configuration must not be the same one used to grade: a model that helped author a
  suite is not a neutral reader of answers against it.

`MaxQuestionsPerSuite` (50) and the compliance section's growth-cap argument are unaffected,
because nothing is auto-inserted and the endpoint adds one bounded call per invocation.

### The Suite Health panel

The **Suite Health** button on a suite card opens a **full-screen modal dialog** — dismissed with
Escape, the header close button, or the footer Close button. It is full-screen because it has to be:
the item analysis is an eleven-column table, and the suite cards it used to render inside are 560px
wide, which forced the question text to truncate and every other column to stop wrapping. There is
one dialog for all suite cards, re-created per opening so the reports always reload rather than
showing the previous suite's figures. It carries four tabs following the shared `.gh-tabs` /
`.gh-tab` widget conventions: **Items**, **Rubric gaps**, **Citations** and **Coverage**. Each tab is
its own scroll container, with the item table's header row and its question column pinned.

The Items tab also shows a row of summary tiles below the banner: questions, items with runs, items
below the run floor, flagged items, confounded items. These are **counts only, never a mean or any
other derived measurement** — a large legible average would be read before the caveat that says it is
not a measurement, whereas a count of items in a state is true at any sample size. The **Refresh**
control beside the tabs re-fetches the Items and Rubric gaps reports only; Citations and Coverage
keep their own explicit buttons, because one scans an index and the other spends AI tokens.

Statistical honesty is a UI requirement here, not a nicety. The Items tab's banner comes *before*
the table and states the suite-level sample size, the assessor mix, the scoring-method mix, how
many answers were excluded for having no question link, and the non-writeback rule. Every row
carries its own `n runs / n models / n assessors / n scoring methods`; `Discrimination` reads
"insufficient data" below 4 runs; a confounded row is marked as such. Every action in the panel is
"open this question for editing".

---

## 5. Data Model & Relationships

```
BenchmarkScoringProfile (1)
       │
       └───< (N) BenchmarkRun (1) ───< (N) BenchmarkRunAnswer
                       ▲
                       │
BenchmarkSuite (1) ────┴───< (N) BenchmarkQuestion
```

- **`BenchmarkScoringProfile`**: Name, `IsDefault`, dimensional weights, `LevelScoresJson`, `CriticalErrorCeiling`, `SpeedTargetMs`, `SpeedDecayK`, `MaxParallelQuestions`, `SecondOpinionQualityThreshold`, `SecondOpinionMode`, `SecondOpinionOutlierDeltaPoints`.
- **`BenchmarkSuite`**: Unique suite name, description (accepts Markdown, rendered as sanitized HTML), timestamps, and questions.
- **`BenchmarkQuestion`**: Order index, `ItemRevision` (bumped whenever the question text, band or rubric changes — an edited question is a different item), question text, difficulty tier, `AssessedDifficulty` ($1\text{--}100$), `AssessedDifficultyAtUtc`, expected rubric points, and the assessing model: `AssessedDifficultyModelSnapshotId` (its recorded settings, display name included) and `AssessedDifficultyModelConfigurationId` (attribution only).
- **`BenchmarkRun`**: The five model roles, each as a settings snapshot (`TestedModelSnapshotId` and `AssessorModelSnapshotId`, required; `CoAssessorModelSnapshotId`, `SecondOpinionAssessorModelSnapshotId` and `ClaimVerifierModelSnapshotId`, null for an absent role) beside an attribution-only `…ModelConfigurationId`, the effective grader output caps (`AssessorEffectiveMaxOutputTokens`, `CoAssessorEffectiveMaxOutputTokens`, `SecondOpinionEffectiveMaxOutputTokens`, `ClaimVerifierEffectiveMaxOutputTokens`), run status, `QualityIndex`, `UnweightedQualityIndex`, `SpeedIndex`, `TotalAnswerDurationMs`, `ScoringProfileId`, `ScoringProfileSnapshotJson`, `ScoringMethodVersion`, `HarnessVersion`, the instrument fingerprint (`CandidateSystemPromptSha256`, `CandidateSystemPromptText`, `ToolGuidesSha256`) and the corpus fingerprints (`KnowledgeBaseHeadSha`, and from harness 16 `WikiHeadSha` and `SourceCodeHeadSha` — Git HEAD SHAs of the GnollHack wiki and source corpora, where null means "not recorded", never "no corpus"), `DifficultyFallbackUsed` (set when a scored answer carries no assessed difficulty and is therefore weighted by its authored band's fallback — from scoring method 10 that is how an unanswered question is weighted), `SpeedMeasurementDegraded`, `MaxParallelQuestionsUsed`, `AnsweredQuestionCount` and `UnansweredQuestionCount` (questions the model failed to answer — not the complement of the former, since a provider error and a question that never ran are neither), the integrity counts (`TransportDefectAnswerCount`, `RecoveredAnswerCount`, `AdvisoryFlagAnswerCount`, `ContestedVerdictAnswerCount`, `ReassessedAnswerCount`), the second-reader record (`SecondOpinionModeUsed`, `SecondOpinionGradedAnswerCount`, `SecondOpinionMeanAbsDelta`), token accounting, and assessment synthesis.
- **`BenchmarkRunAnswer`**: Order index, question text, sanitized visible answer text, thought text (reasoning), dimensional levels (0–6), dimensional scores, `QualityScore`, `SpeedScore`, `CriticalError`, `AssessedDifficulty`, `AssessmentStatus`, assessor comment, token/duration metrics, the assessor's evidence (`AssessmentEvidenceJson`, `CriticalErrorQuote`, `UnverifiedClaimCount`, `UnverifiedClaimsJson`), the second-reader (or reference-reader) verdict and its `SecondOpinionTrigger`, re-assessment provenance (`PreviousQualityScore`, `ReassessedAtUtc`, `ReassessmentCount`), and the snapshot of every model that graded it (`AssessedByModelSnapshotId`, `SecondOpinionByModelSnapshotId`, `ClaimVerificationByModelSnapshotId`, `ReassessedByModelSnapshotId`, `EvidenceInformedByModelSnapshotId`).
- **`BenchmarkRunAnswer` termination provenance**: `TerminationReason` describes what the harness loop did (canceled, budget exhausted, iteration limit, completed); `ProviderFinishReason` is the provider's own verbatim reason for ending the response, unmapped. Read together they separate an empty answer the model produced — a normal stop with no text, scored 0 from scoring method 10 — from one a transport defect destroyed, which stays unscored. Null means "not recorded" and never "stopped normally".
- **`BenchmarkRunAnswer` item identity**: `BenchmarkQuestionId` (nullable FK, `DeleteBehavior.SetNull`) and `ItemRevisionUsed`. The stable link between an answer and the question it answers; before it existed, `OrderIndex` was the only link and a suite reorder silently re-attached every earlier run's answers to the wrong questions. Null means "unlinked" and is excluded from item analysis rather than guessed at.
- **`BenchmarkRunAnswer` rubric record**: `ExpectedPointsUsed` (nvarchar(max), null) and `ExpectedPointsRecorded` (bit). The rubric the answer is graded against, copied when the answer row is created; every re-grade reads it, never the live question. `ExpectedPointsRecorded = false` means the rubric is not known, and any re-grade of that answer is refused; with it true, a null `ExpectedPointsUsed` means the question had no rubric points.
- **`BenchmarkRun` assessor panel** (from harness 40; null, zero or false on every single-assessor run): the co-assessor, panel member B — `CoAssessorModelConfigurationId` (attribution only, and what makes a run a panel run), `CoAssessorModelSnapshotId` (FK to `SystemAiConfigurationSnapshot`, `Restrict`, auto-included) and `CoAssessorEffectiveMaxOutputTokens`; member B's synthesis — `CoAssessorFinalScore`, `CoAssessorSynthesisJson`, `CoAssessorSynthesisText`, `CoAssessorSynthesisParseFailed` (bit, default false), beside member A's in the existing synthesis columns; member B's usage — `TotalCoAssessmentInputTokens`, `…OutputTokens`, `…CacheReadTokens`, `…CacheCreationTokens` and `…DurationMs`, recomputed from the answer rows, and the five matching `TotalCoSynthesis…` recorded at run level, all non-null `bigint` defaulting to 0 like their `TotalAssessment…` and `TotalSynthesis…` counterparts; the panel statistics — `PanelGradedAnswerCount`, `PanelMeanAbsDelta`, `PanelMeanSignedDelta` (B − A), `PanelCriticalErrorSplitCount`, `PanelDisagreementCount`, `PanelIntraclassCorrelation`; and the member-alone indices `AssessorOnlyQualityIndex` and `CoAssessorOnlyQualityIndex` (see **Aggregation Formulas**).
- **`BenchmarkRunAnswer` assessor panel** (from harness 40): `PanelQualityScore` (float, the mean of both members' quality scores and the answer's published score in a panel run) and `PanelDisagreed` (bit), both null unless both members scored; member B's verdict — `CoAssessmentStatus` (null on a single-assessor run, `Pending` from creation on a panel run), `CoAssessmentError`, `CoAssessmentQualityScore`, `CoAssessmentRawQualityScore`, `CoAssessmentCriticalError`, and `CoAssessmentJson`, the whole verdict (levels, critical error and its quote, quality scores, comment, evidence, unverified claims and advisory flags; member A's stay in the primary columns and `AnswerFlags`); its provenance — `CoAssessmentRawText` (first 8,000 characters), `CoAssessedByModelSnapshotId` (FK, `Restrict`, auto-included), `CoAssessedAtUtc`, `CoAssessorBoardChars`; and its usage — `CoAssessmentInputTokens`, `…OutputTokens`, `…CacheReadTokens`, `…CacheCreationTokens`, `CoAssessmentDurationMs`. A claim verification item of a panel run records in `raisedBy` which member raised it, inside the existing `ClaimVerificationJson`.
- **`BenchmarkRun` exam record**: `BoardSnapshotId` (nullable FK to `BenchmarkRunBoardSnapshot`, `Restrict`) — the board text and digest the run was asked and graded with, null when the run had no board; a non-null `GameSnapshotSha256Used` with a null `BoardSnapshotId` means the board is unknown. `DefaultSuiteVersionUsed` (int, null) — the default-suite version at launch, which the report prints after the key.
- **`BenchmarkRunBoardSnapshot`**: `Sha256` (`char(64)`, unique), `SanitizedText`, `DigestText`, `CharCount`, `CreatedAtUtc`. Append-only and content-addressed: the key is the lower-case hex SHA-256 of the UTF-16LE `SanitizedText + "\0" + (DigestText ?? "")`, so a digest change is a new row. No suite operation edits or deletes a row; written through `BenchmarkRunBoardSnapshotStore.GetOrCreateAsync` at launch.
- **`BenchmarkAssessorCalibration`**: One non-destructive re-grading of a run by an alternative assessor — the assessor's settings snapshot (`AssessorModelSnapshotId`), `AnswerCount`, `SkippedAnswerCount`, `MeanAbsDelta`, `DisagreementCount`, token and duration cost, `VerdictsJson`, and `ComparedAgainst` (`Assessor`, `CoAssessor` or `Panel`, max length 16; the last two exist only on panel runs, and null means `Assessor`). Admin-UI only: it never appears in the Markdown report, because a calibration is an experiment about graders rather than a property of the run.
- **`BenchmarkRunAnswerToolCall`** (from harness 17): One row per tool call **attempted** during an answer's turn — `SortOrder`, `IterationIndex`, `Name`, `ToolCallId`, `Status`, `ArgsText`, `Result`, `Error`, `QueueWaitMs`, `ExecutionMs`, `Depth`, `AgentName`, `ArgsTruncated`, `ResultTruncated`, `ResultLengthChars` — cascade-deleted with `BenchmarkRunAnswer` and indexed on `(BenchmarkRunAnswerId, SortOrder)`. `ArgsText` and `Result` are pruned by age; every other field survives the prune. See **Harness Version 17 Updates**.
- **`BenchmarkRunAnswerSelfReport`** (from harness 60): One row per `report_feedback` call of the candidate, which is never a `BenchmarkRunAnswerToolCall` row — `SortOrder` (dense from 0 over the answer's self-reports, in emission order), `IterationIndex`, `Accepted` (the call completed), `Error` (the refusal or validation message, at most 500), `Fingerprint` and `Category` (null when the arguments did not parse), `Subject`, `Summary`, `Details`, `SearchedFor`, `ExpectedLocation`, `RelatedToolsJson`, `NoticedVia`, `SuspectedCause`, `SuspectedCauseNote`, `Truncated` — reached through `BenchmarkRunAnswer.SelfReports`, cascade-deleted with `BenchmarkRunAnswer` and indexed on `(BenchmarkRunAnswerId, SortOrder)` and on `Fingerprint`. The age prune does not touch them, no user id is stored, and the text is not scrubbed. A re-run replaces an answer's rows. See **Harness Version 60 Updates** and [`ai-feedback-reports.md`](ai-feedback-reports.md).
- **`BenchmarkRun` call telemetry**: `CallTelemetryVersion` (int, null) — the version of the per-call telemetry the run recorded, stamped at launch with `BenchmarkService.CurrentCallTelemetryVersion` (currently 1); null means the run recorded none. It is **not a harness version**: nothing any model is sent depends on it, so a run with and a run without it can share one `HarnessVersion`. `ServedModelIdsJson` (nvarchar(1024), null) — the model ids the provider reported serving the candidate's calls, as a JSON object of id to call count, recomputed from the saved candidate rows when the run finishes or is aborted and after failed or single questions are re-run (a rescore leaves it as it is); null without telemetry or when no call reported a model. `IsConsistencyAnchor` (bit) — the run is a chat consistency grader anchor (see [`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md)).
- **`BenchmarkRunAnswer` turn timing** (null on a run without call telemetry, meaning "not recorded"): `StartedAtUtc` and `CompletedAtUtc`, the wall-clock bounds of the candidate's turn; `PermitWaitMs` and `BackoffWaitMs`, the time inside `DurationMs` spent waiting for Overseer's own request-governor permit (its cooldown included) and sleeping between retries — Overseer's waits, never the provider's; `RetryAttemptCount`, failed attempts retried across the turn's model calls; `ServedModelId`, the model id the provider reported serving, null when the calls disagree or none reported one; and `ModelCalls`, the answer's `ModelCallTelemetry` rows.
- **`ModelCallTelemetry`**: One row per model call of an answer, candidate (`Source = BenchmarkCandidate`) or grader (`BenchmarkGrader`, with `GraderRole` `Assessor`, `CoAssessor`, `SecondOpinion`, `ClaimVerifier` or `Synthesis`), cascade-deleted with its answer; a synthesis call has no answer and carries only `BenchmarkRunId`. It records what was requested (`Provider`, `RequestedModelId`, `ThinkingLevelSent` (the level the request carried, from harness 62; the configured level before), `ReasoningSummarySent`, `ServiceTierRequested`, `MaxOutputTokensSent`, `EndpointKind`), what the provider reported serving (`ServedModelId`, `ResponseId`, `RequestId`, `ServedServiceTier`, `ServedSpeed`, `FinishReason`, `IsRefusal`, `FallbackModelId`, `HttpVersion`), the waits and attempts before the successful send (`PermitWaitMs`, `BackoffWaitMs`, `FailedAttemptMs`, `AttemptCount`, `Http429Count`, `Http5xxCount`, `StreamErrorRetryCount`, `FinalHttpStatus`), the stream marks relative to that send (`HeadersMs`, `ServerProcessingMs`, `FirstEventMs`, `FirstReasoningMs`, `FirstOutputMs`, `FirstToolCallMs`, `LastDeltaMs`, `CompletedMs`, `StreamEndMs`), the visible output (`OutputDeltaCount`, `VisibleOutputChars`, `Last80DecodeSpanMs`, `Last80VisibleChars`), the call's usage (`InputTokens`, `CachedInputTokens`, `CacheWriteTokens`, `OutputTokens`, `ReasoningTokens`), the successful attempt's rate-limit headers (`RateLimitJson`) and, for a call that failed for good, `ErrorKind`. Indexed on `BenchmarkRunAnswerId` and on `(Source, Provider, RequestedModelId, StartedAtUtc)`. See **Per-Call Telemetry and the Timing Decomposition** below.
- **`BenchmarkProviderAttempt`** (from harness 56, recorded runs only): the append-only provider attempt ledger, one row per provider attempt of a candidate or grader call — `BenchmarkRunId` (FK, cascade), `BenchmarkRunAnswerId` (plain and indexed, no FK), `QuestionId`, `Source`, `GraderRole`, `Provider`, `RequestedModelId`, `SystemAiApiConfigurationId` (plain), `EndpointKind`, `Pass`, `CallIndex`, `AttemptIndex`, `StartedAtUtc`, `DurationMs`, `Outcome` (`ProviderAttemptOutcome`), `HttpStatus`, `ProviderErrorCode`, `Retried`, `RetryAfterMs`. Indexed on `(BenchmarkRunId, Source)`, `BenchmarkRunAnswerId` and `StartedAtUtc`. No message text, header or secret is stored. See **Per-Call Telemetry and the Timing Decomposition** below and [`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md).
- **`BenchmarkRun` provider availability** (from harness 56; null on an earlier run, meaning "not recorded"): `ProviderLedgerVersion` (`byte`, 1 on a recorded run, stamped at launch; a run started before harness 56 never gets one, even when repaired), the candidate rollups `CandidateValidAttemptCount`, `CandidateProviderErrorCount`, `CandidateUnattributedErrorCount` and `CandidateOurSideFailureCount`, the repair counters `RepairPassCount` and `ProviderRepairPassCount`, and the lineage `ReplacesRunId` (a plain indexed `long?`, no FK) with its `ReplacementCause` (`Unknown`, `ProviderFailure`, `OurFailure`, `InstrumentChange`, `OperatorRequest`).
- **`BenchmarkRunAnswer` failure attribution** (from harness 56; null on an earlier answer): `FailureOrigin` (`None`, `Provider`, `Unattributed`, `Ours`), `FailureKind` (the outcome class of the attempt that ended the answer, or `question_budget`, at most 32 characters) and `ReExecutionCount`.
- **`ChatConsistencyAnalysis`** and **`ChatConsistencyAnnotation`**: a saved chat consistency analysis (immutable; runs referenced by id without foreign keys) and a dated admin note on its timeline. Both are specified in [`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md).

### Per-Call Telemetry and the Timing Decomposition

From `CallTelemetryVersion` 1 every candidate and grader model call of a GnollBench run writes one
`ModelCallTelemetry` row. The agent loop keeps each call as a `ModelCallRecord` on
`AgentRunResult.ModelCalls`; only GnollBench persists them — the production chat records the same
marks in memory and stores nothing. The marks come from two sources:

- **Ours** — measured by Overseer in `AgentLoopRunner`, on the monotonic `Stopwatch` clock except the
  wall-clock `StartedAtUtc` of the call and of the turn: the permit wait, retry backoff, failed
  attempts, attempt and HTTP 429 / 5xx counts, the final HTTP status and version, `HeadersMs` and
  `StreamEndMs`.
  `ProviderCallMeta` stamps the stream milestones (first event, first reasoning, first visible text
  or tool-call delta, last delta, completion, and each visible-text delta for the last-80 % decode
  span) right after the provider adapter reads each line and before any sanitizer; the loop converts
  them to milliseconds from the successful attempt's send.
- **The provider's** — what the provider reported about itself: the served model id, response and
  request ids (`x-request-id`, `request-id` or `x-goog-request-id`), the served service tier and
  speed (Anthropic `usage.speed`), refusal, fallback model, finish reason, usage, OpenAI's
  `openai-processing-ms` (`ServerProcessingMs`), and the `x-ratelimit-*`, `anthropic-ratelimit-*` and
  `retry-after` headers (`ProviderResponseHeaders`; no other header is read or stored).

**Which rows a re-grade keeps.** A new verdict of the assessor, the co-assessor or the claim
verifier, and a new synthesis, **replaces** that role's earlier rows on the answer (on the run, for
synthesis), as the verdict replaces its cost columns; a contested-verdict re-grade and the second
reader's calls are **appended**. A re-executed answer deletes every row of the replaced attempt,
candidate and grader, before its new candidate rows are written. An answer re-executed on a run that
started without telemetry records its rows, but the run's `CallTelemetryVersion` stays null, so such a
run is never read as one whose every answer carries them. An assessor calibration — and with it the
chat consistency common-grader re-grade, which runs one — writes no telemetry rows.

**The provider attempt ledger** (from harness 56). Beside each call's telemetry row, a recorded run
(`ProviderLedgerVersion = 1`) writes one `BenchmarkProviderAttempt` row per attempt of the call —
including the failed attempts the telemetry row only counts, and a governor refusal that sent nothing —
in the same `SaveChanges`. Unlike the telemetry rows, the ledger is **append-only**: a re-executed
answer, a re-assessment and a re-synthesis replace telemetry rows as above but delete no ledger row, so
every attempt of every pass stays on record; each row carries its `Pass` (0 for the initial execution,
*n* for the *n*-th repair pass). Each attempt's `Outcome` says whose failure it was — the provider's,
unattributed or ours — and only the candidate rows feed the reported figures. The classes, the 429 rule,
the statistics and every place the figures appear are in
[`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md). The Timing
Decomposition's **Own Waits** line splits the HTTP 429 count into our own rate limit and unattributed
429s on a recorded run.

**Derived measures** (`Overseer/Services/Telemetry/CallTelemetryMeasures.cs`, read alike by the run
report and the chat consistency analysis; each is null when a mark it needs was not recorded):

| Measure | Definition |
|---------|------------|
| Time to first answer text | From the turn's start to the **final** candidate call's first visible output, minus every permit and retry-backoff wait of the turn, floored at 0. Failed attempts are provider time and stay in. |
| Answer streaming rate | The final candidate call's visible tokens over the last 80 % of its visible deltas, per second. Visible tokens are `OutputTokens − ReasoningTokens`, scaled by the window's share of the visible characters; for Anthropic, which counts thinking inside its output tokens, they are estimated at 4 characters per token and the rate is marked estimated. From harness 54 the rate is **not measurable** (null), for every provider, when the decode span is under 500 ms (`MinMeasurableDecodeSpanMs`) or the rate is over 1,000 tokens/s (`MaxPlausibleTokensPerSecond`): the visible text arrived in one burst after thinking (`IsStreamingRateUnmeasurable`). |
| Net model time | `ModelTimeMs` minus the turn's permit and backoff waits. |
| Own-wait share | (permit + backoff) ÷ model time, over the answers with candidate telemetry. |

**The run report's Timing Decomposition.** On a run with call telemetry, the timing block of the run
report's *§ 2 Results Summary*, under the speed headline — after *Turn Duration Percentiles*, the
tool-overhead and model-time lines and *Time to First Token*, before *Total Input Tokens* — adds a
**Timing Decomposition** item: *call telemetry version N, recorded on k of n answers* (n counts every
answer, failed ones included), then, over the answers that carry candidate rows:

- **Time to First Answer Text** — P50 and P90, net of Overseer's own waits;
- **Answer Streaming Rate** — the median in tokens per second, with the estimation note when any rate
  was estimated, and *not measurable on k* for the answers outside the bounds above (*Not measurable —
  on k of n answers …* when none has a rate);
- **Own Waits** — total permit wait, total retry backoff, retried attempts, HTTP 429 and 5xx counts;
- **Served Model IDs** and **Served Tiers** — each with its call count;
- an interpretation line giving own waits as a share of model time, which says *the rate limit, not the
  provider, dominated* above 25 % (`OwnWaitDominanceShare`).

A measure some covered answers could not produce says *over m of k answers*. A run without telemetry
prints no Timing Decomposition.

**What uses it.** The GnollBench Chat Consistency analysis — whether the Overseer chat with one
model stays as good, fast and cheap over time — reads these rows and columns; its method is in
[`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md).

### Model Configuration Snapshots

Benchmark history never depends on a `SystemAiApiConfiguration` row. Every model a benchmark used is
recorded as a row of **`SystemAiConfigurationSnapshot`**, an append-only, content-addressed table: one
row per distinct combination of settings ever used, keyed by `Sha256`. Only the recorded-names sync
(`chat-data-retention.md`, *Model Name Sync*) renames a row, recomputes its hash and merges a duplicate.

- **Fields.** `Provider`, `ModelId`, `DisplayName`, `ThinkingLevel`, `ReasoningMode`,
  `ReasoningSummary`, `ServiceTier`, `MaxOutputTokens` (the configuration's own value),
  `ParallelExecutionMode`, and the endpoint — `BaseUrl`, `ApiVersion`, `CustomHeadersJson`, where null
  means the provider's official endpoint. The API key, the chat-only `MaxInputTokens`, pricing (frozen
  per role in `BenchmarkRun.PricingSnapshotJson`), posture, rate limits and notes are deliberately not
  stored.
- **Hash.** The SHA-256 of the UTF-16LE canonical text `SystemAiConfigurationSnapshot/1\n` followed by
  one `Name=value\n` line per **non-null** field in ordinal name order, as lower-case hex
  (`SystemAiConfigurationSnapshotStore.ComputeSha256`). Null fields are omitted, so adding a nullable
  field later moves no existing hash.
- **`IsComplete`.** False only for rows backfilled from the legacy inline columns
  (`DecoupleHistoryFromSystemAiConfigurations`), which did not record every setting. On such a row a
  null field means **not recorded**; the comparability keys render it `(not recorded)`, never `(none)`.
  Legacy candidate rows recorded everything and are complete. Every legacy call went to the official
  endpoint, so their null endpoint fields are true.
- **References.** Sixteen foreign keys point here, all `Restrict` and all auto-included: the five run
  roles, the six per-answer graders, the difficulty assessor, the calibration assessor, the rubric
  author, a report document's writer and the GnollBench baseline model
  (`BenchmarkBaselineModelSetting`). The `…ModelConfigurationId` columns beside them are plain attribution ids, not foreign keys:
  they keep "the run had a second reader" and "graded by a different assessor" answerable, and default
  the re-run dialogs, but deleting a configuration never touches them.

**A run executes with the settings it recorded.** Launch captures a snapshot for each role and the
output cap each grader's calls will send (`AssessorEffectiveMaxOutputTokens` and its three siblings,
harness fallbacks included). Every later model call of the run — candidate, assessor, co-assessor, second or reference reader,
claim verifier, re-runs and re-assessments — takes its settings **and endpoint** from the role's
snapshot and only its key from the live configuration (`SystemAiConfigurationSnapshotStore.Bind`). A
mid-run edit therefore changes nothing. If the live configuration's provider or endpoint no longer
matches the snapshot, the key cannot call the recorded model and the call fails with *"The
configuration's provider or endpoint changed since this run was launched; its key cannot call the
recorded model."* A retry, re-assess or calibration with an **override** configuration captures that
configuration's snapshot at that moment and records it on the answer or run. Difficulty and rubric-gap
jobs capture at job start.

**Endpoints.** Benchmark calls use the configuration's custom endpoint, resolved strictly through
`EndpointPolicy.TryResolveStrict`: a stored endpoint the policy no longer accepts fails the call and is
never replaced by the official endpoint, because a benchmark that silently called somewhere other than
where it records would be worse than one that fails. Launch validates each role's endpoint in full,
DNS included. Reports and the run view show the endpoint as *official* or *custom (…; fingerprint …)*,
never its hostname; the comparability keys carry it as `official` or `custom-<12 hex>`.

**Deleting a configuration.** Always possible unless something is calling its model right now — a
running run, an active series, or a difficulty, question-generation, rubric-check or rubric-gap job.
`GET /api/admin/systemconfigs/{id}/deletion-check` reports the blockers and what a delete removes (user
and group assignments, users' confidentiality decisions) and keeps (benchmark history, usage and error
logs); `DELETE` re-checks and answers `409` with the blockers. A stopped series is not a blocker, but
resuming it after the delete is refused because its configuration no longer exists.

**Comparability key definition version 2.** `BenchmarkComparabilityKey.DefinitionVersion` is stored
beside every persisted group key hash in `BenchmarkRunGroup.ComparabilityKeyVersion`; a group whose
stored version differs is flagged *Comparability definition changed* until re-analysed. Version 2 reads
the candidate keys from the tested snapshot, adds `CandidateEndpoint` (a model-axis key), and gives all
three grader signatures one shape:
`provider;model;thinking;reasoningMode;reasoningSummary;serviceTier;maxOutputTokens=<effective cap>;endpoint`,
the second reader adding its `mode`, `blind` and `minimumSample`. `parallelMode` left the grader
signature: it shapes only the candidate's system prompt. Runs recorded before version 2 read as a
different grader instrument from later runs, which is the truth.

### Difficulty Assessment Lifecycle
1. **Explicit Assessor Selection**: Question and suite difficulty ratings are explicit actions where the administrator chooses any benchmark-capable System AI Configuration via a modal selector dialog.
2. **Clear on Edit**: When a question's text, author difficulty tier, or expected criteria rubric is modified, any existing assessed difficulty and assessor snapshot are automatically cleared.
3. **Suite Completion Tracking**: Each suite card displays a completion badge indicating progress (`Difficulty n/total Assessed`), styled green at full completion, amber when partial, and neutral at zero.
4. **Run Gating**: Benchmark runs require every question in the suite to be assessed before execution. Starting a run with unassessed questions is rejected with HTTP 400 BadRequest. The legacy pre-run silent auto-rating step has been removed.

### Content Rendering & Security Principles
Rendering policy strictly depends on content author:
- **Administrator-Authored Content** (Suite descriptions, names, and question expected answer criteria/rubrics): Authored as Markdown and rendered as sanitized HTML via `MarkdownPipe` (`marked` + `DOMPurify`) inside `CollapsibleMarkdownComponent`. Note that `MarkdownPipe` also defangs images from other origins, replacing them with a `.blocked-external-image` badge — so an administrator embedding a remote image in a suite description will see the badge rather than the image. See `docs/overseer/data-privacy-framework.md` § 3.11.
- **Rubric Authoring Conventions**: Rubrics should use bold section labels (`**REQUIRED**`, `**CRITICAL ERROR**`, `**SCOPE**`, `**FORM**`, `**SOURCE**`), bulleted lists (`- `), and inline code backticks (`` `symbol` ``). ATX headings (`#`, `##`, `###`) are avoided to prevent collisions with the prompt's outer sectioning hierarchy. In prompts, rubrics are safely fenced between `--- BEGIN RUBRIC ---` and `--- END RUBRIC ---` delimiters on separate lines.
  - **A `**FORM**` section must not name a presentation the graded response style cannot produce.** The suite grades the production chat system prompt, which asks for concise prose, so a rubric demanding a comparison table or a multi-section layout asks the candidate to disobey the very prompt under test. Since scoring method version 9 the assessor records such a suggestion under a `FORM:` marker and does not deduct Readability for it, so the criterion no longer costs the candidate points — but it also no longer means anything, and a `**FORM**` section is worth writing only when the requested shape is one a concise answer could plausibly take.
- **AI-Generated Content** (Candidate model answers, thought reasoning text, assessor evaluations): Untrusted external completions rendered strictly as **plain text** within `<pre>` containers, never through `[innerHTML]`.

### Default Suites

From harness 24, default suites are discovered rather than hardcoded. Each is one file under
`Overseer/Data/DefaultSuites/<key>.json` (configurable via `Benchmark:DefaultSuitesPath`; empty
resolves to `<AppBase>/Data/DefaultSuites`), carrying top-level `key` (a lowercase slug, 1–64
characters) and `version` (an integer) fields alongside the existing `name`, `description` and
`questions` array. `DefaultSuiteCatalogService` parses every `*.json` file in the directory into a
catalog entry; an entry whose file fails validation (missing `key`, a `key` that collides with
another file, missing `name`, or a question with no `questionText`) is listed with its `error` and
cannot be imported, never thrown. A missing directory yields an empty catalog.

Importing a key copies its questions into a new `BenchmarkSuite` — unassessed, `ItemRevision` 1 per
question — and stamps `BenchmarkSuite.DefaultSuiteKey` and `BenchmarkSuite.DefaultSuiteVersion` from
the file. **Import never overwrites an existing row**: re-importing a key already in the database
creates a second suite, with a name-collision suffix (`"<name> (2)"`, `(3)`, …) exactly as
`POST suites/{id}/duplicate` already does. Updating a default-suite file therefore does **not**
retroactively change previously imported rows — to reflect an edited default suite, re-import it or
edit the existing suite manually. This is also why the seed-mirror rule in `server_rubric_handoff`
§ 3a exists: a rubric repair applied only to the database is undone the next time someone re-imports
that key.

A run stamps `BenchmarkRun.DefaultSuiteKeyUsed` from the suite it ran against at launch, so a run
records which default suite (if any) produced its questions independently of whether that suite row
still exists. The exported report's Run Manifest carries this as a **Suite origin** line: `default
suite `<key>` (v<N>)` when the suite row is loaded and its `DefaultSuiteKey` still matches the run's
own, `default suite `<key>`` alone when the version cannot be read back, `custom suite` when no
default-suite key was recorded, and `not recorded (run before harness 24)` for a run from before this
column existed. A suite imported before harness 24 carries `DefaultSuiteKey = null` and is not
backfilled — its runs read as *not recorded*, and the catalog dialog can only offer a *possibly
imported earlier (matched by name)* hint for it, never a definite count.

### YAML Import and Export

Questions and whole suites can be exported to, and imported from, a YAML document that a human or an
AI can edit. YAML is used because a rubric is arbitrary Markdown: a `|` block scalar holds any
content verbatim — headings, code fences, `---` lines — delimited only by indentation.

**The source of truth for the format is
`Overseer/ClientApp/src/app/admin/benchmark/question-yaml/question-yaml-format.ts`**; the rules
below mirror it. Parsing and serializing both happen in the client: the parser is `js-yaml`,
loaded lazily on the first Validate, followed by a schema pass; the serializer is hand-written so
that every multi-line value is a block scalar. The server receives structured requests.

```yaml
# Overseer benchmark questions. Edit freely; keep every `id` you were given.
format: overseer-benchmark-questions
version: 1

suite:
  name: "GnollHack Player Assistance Benchmark Suite"
  description: |
    Eighteen questions across three tiers.
  snapshot:
    name: "Valkyrie dlvl 12"            # optional; defaults to the suite name
    gnollhack_version: "4.2.0 Build 47" # optional, at most 64 characters
    captured_at: "2026-09-16T18:04:11Z" # optional, ISO 8601 UTC
    notes: |                            # optional
      Exported from the developer menu.
    sha256: "9f2c…"                     # optional; written by every export, checked on import
    text: |                             # required inside `snapshot`
      GnollHack 4.2.0 …

questions:
  - id: 42
    difficulty: Simple
    question: |
      What is the Gnoll race?
    rubric: |
      **REQUIRED** (accuracy + completeness)
      - The Gnoll is a GnollHack-original playable race.

  - difficulty: Advanced
    question: |
      Which source file implements ...?
```

| Rule | Requirement |
|---|---|
| H1 | A mapping with `format: overseer-benchmark-questions` and `version: 1`; only the keys `format`, `version`, `suite`, `questions`. |
| H2 | `suite` is optional: `name` (1–128 characters), `description`, `suggested_description`, `snapshot`; no other keys. `suggested_description` is Markdown read only by the Snapshot Suite Wizard's add-questions route; no export writes it. `snapshot` is a **mapping**, whose keys are only `name` (1–128), `gnollhack_version` (≤ 64), `captured_at` (a parseable date, normalized to ISO 8601), `notes`, `sha256` (64 hexadecimal characters) and `text` (required, non-blank). A **string** `snapshot`, or a `snapshot_text` key, gets the old-shape error: *"`suite.snapshot` is now a mapping with `name` and `text`; `suite.snapshot_text` is no longer a key."* |
| Q1 | `questions` is a non-empty list of mappings. |
| Q2 | Question keys are only `id`, `difficulty`, `question`, `rubric`, `evidence`. |
| Q3 | `id`, when present, is a positive integer, unique in the document. |
| Q4 | `difficulty` is Simple, Intermediate or Advanced (case-insensitive) or 1–3. |
| Q5 | `question` and `rubric` are text. An absent key keeps the current value on a replace. |
| Q6 | A blank `question` on a replace is an error; `rubric: \|` with nothing under it clears the rubric. |
| M1 | Single-question import (a question's *Import from YAML*): exactly one question, whose `id`, if present, is the target's. |
| M2 | Questions import (Manage Questions toolbar): every `id` belongs to the open suite; a question without `id` is created and needs `question`; `suite` is ignored with a notice. When the open suite's name is passed and the file's `suite.name` differs, a second notice says *"This file names suite "X", but you are importing into "Y"."* — the Snapshot Suite Wizard passes no name and reports the difference as a route check instead. |
| M3 | Suite import (Manage Suites toolbar): `suite.name` is required; every question is created and needs `question`; ids are ignored with a notice, and so is a `suite.suggested_description` (*"`suite.suggested_description` is ignored: a suite import uses `suite.description`."*). The snapshot gets no notice here — what happens to it is reported on the review step, from the server's preflight. In `single` and `questions` mode a document that carries a snapshot gets the notice *"The game snapshot in the file is ignored: this import changes questions only."* |
| L1 | Created questions must not push the suite past `Benchmark:Compliance:MaxQuestionsPerSuite`; the server enforces it and the dialog shows its message. |

Syntax errors are reported as *Line N, column M: reason*; schema errors name the location, as in
*questions[3] (id 42): unknown key `tier`*. Block scalars lose their trailing newline and trailing
whitespace on parse; a BOM and CRLF are accepted. A file written for the Snapshot Suite Wizard
follows the export — UTF-8 without a BOM, LF line endings, never mixed. Export writes UTF-8 without a BOM, LF line endings,
the `|2` indentation indicator where a value's first line starts with whitespace, a `# Question N`
comment (the question's `OrderIndex`, as a run report prints it) before each item, and omits
`rubric` for an empty rubric. Every multi-question export of a snapshot suite (*Download All as
YAML* and its copy button on the Manage Questions toolbar, *Download Suite as YAML* and *Copy Suite
as YAML to Clipboard*) also carries the board as the `suite.snapshot` mapping — text, hash and
metadata from one `GET snapshots/{id}?includeText=true` — so the file alone is enough to check a
BOARD FACT **and** to recreate the suite together with its board. If that fetch fails the export is
written with **no `snapshot` key at all** (an incomplete mapping would not import) and the status
line says so. A single-question export never carries it. File names are `overseer-questions-export-<suite-slug>.yaml`,
`overseer-question-export-<orderIndex>-id-<id>.yaml` and `overseer-suite-export-<suite-slug>.yaml`.

**Which suites export.** A suite card's *Download Suite as YAML* and *Copy Suite as YAML to
Clipboard* are live whenever `canExportSuite` holds — the suite has questions **or** a game
snapshot — and `aria-disabled` otherwise. A snapshot suite with no questions skips the questions
request and writes `questions: []`, because a bare `questions:` would read back as YAML null. That
file is the input of the Snapshot Suite Wizard's add-to-suite route; it does **not** re-import as
is, since Q1 requires a non-empty list.

**Replace and create.** A replace changes only the keys present. When the question text, difficulty
or rubric differs after trimming, the question gets exactly what `PUT questions/{id}` does: a new
`ItemRevision` and a cleared AI-assessed difficulty; an identical re-import changes nothing. A
create is appended after the highest `OrderIndex`, `IsGenerated = false`, difficulty Simple unless
given.

- **`evidence`** lists a question's gold evidence (wiki pages, source files with `lines` or a
  `function`, knowledge-base topics, `personal: true` for the asker's own race or role page). It is
  metadata: an evidence-only change bumps no `ItemRevision`, keeps the assessed difficulty and the review
  mark, and shows an **evidence** badge on the review card; a missing key keeps the stored evidence and
  `evidence: []` clears it. The format and what reads it are in
  [`ai-benchmark-conditions-and-variants.md`](ai-benchmark-conditions-and-variants.md) § 3.

**What an import never does**: delete or reorder questions, touch runs, assessments or reviews,
change an **existing** game snapshot, or write anything before the whole document has validated. The dialog's steps are
*Provide YAML* (paste or upload a file of at most 2 MB, then Validate), *Review* (one card per
question — *Replace #N* or *Create new question* — with *Side by side* and *Diff* views), and
*Done*. The server validates the whole batch again before its single save.

**Panel and shell.** The import itself is `app-question-yaml-import-panel`
(`question-yaml-import-panel.component.ts`): the source radios, paste and file inputs, validation,
the review cards, the suite card with the snapshot preflight, `apply()` and the done summary. It
renders **no stepper and no footer**. Two hosts own those: `QuestionYamlImportDialogComponent`, the
standalone dialog, which keeps its three modes, its `.gh-steps` stepper and its footer bound to the
panel through a `ViewChild`; and the Snapshot Suite Wizard. Every element id and the radio group
name derive from the panel's `idPrefix` (`questionYamlImport` in the dialog, `snapshot-wizard-import`
in the wizard), so two panels share one document. `stateChange` tells an `OnPush` host to redraw its
footer.

**Route checks with an expectation.** The standalone dialog passes no `expectation`, and the panel
behaves exactly as described above. The wizard passes an `ImportExpectation` (`import-expectation.ts`),
and the review step then opens with an **outcome statement** in a bordered callout, a **Checks** list
grouped *Blocking* / *Warning* / *Confirmed* (each with a text label and a glyph), and a required
confirmation checkbox whose label counts the warnings. The apply button reads *Add N Questions to
{suite}* or *Create Suite {name}*, and stays inert while a blocking check exists or the box is
unticked. Route A calls `POST snapshots/match` once per validated document to compare the file's
board with the suite's; a failed call is a warning, never a block. Route B does not offer the
*Attach the game snapshot* checkbox and always attaches.

| Route | Level | Code | Trigger |
|---|---|---|---|
| A (add) | blocking | `replaces-questions` | An item carries an `id`: it would replace an existing question. The way out is *Import Questions from YAML* in Manage Questions. |
| A | warning | `other-suite-name` | The file's `suite.name` differs from the target suite's. |
| A | warning | `board-other-suite`, `board-not-stored` | The file's board is stored on another suite, or nowhere: its BOARD FACTS will fail *Snapshot facts*. |
| A | warning | `board-none-in-file`, `board-unchecked` | The file carries no board, or the preflight failed. |
| A | confirmed | `board-matches` | The file's board is the one stored on the suite. |
| A | warning | `over-cap` | Existing plus new questions exceed `MaxQuestionsPerSuite`. |
| A | confirmed | `all-new` | No item carries an id. |
| B (create) | blocking | `no-board` | No `suite.snapshot`. A board-less suite still imports with *Import Suite from YAML*. |
| B | warning | `name-differs`, `name-taken`, `ids-ignored` | The name differs from the one the prompt asked for; a suite of that name exists (*(Imported)*); items carry ids. |
| both | warning / confirmed | `counts-differ` / `counts-match` | The prompt set per-band counts and the file's differ, or match. |
| both | warning | `no-difficulty`, `no-rubric`, `rubric-lint` | Items without a difficulty or rubric; `lintRubric` codes aggregated with counts. |

A route-A document whose `questions` list is empty but which carries a board adds the hint *"This
looks like the file you downloaded for the agent, not the file the agent wrote."* After apply the
result is **checked against the intent** — route A expects `createdCount === N` and
`replacedCount === 0`, route B a suite with `N` questions and a snapshot — and the done step shows
the match as a confirmation or the mismatch, with the numbers, as a warning.

**Suite import always creates a new suite**, named `<name> (Imported)`, `(Imported 2)`, … when the
name is taken, with no `DefaultSuiteKey`.

**The snapshot the document carries is attached.** `ImportSuite` takes an optional
`snapshot: { name?, text, sourceGnollHackVersion?, capturedAtUtc?, notes? }`. Text or HTML is
decided by `LooksLikeHtml`, the same rule an upload uses; HTML is flattened by `DumpHtmlSanitizer`.
The board is capped at 60,000 characters and the request's text at
`MaxSuiteSnapshotUploadChars` (4,000,000). A blank text, an over-long text, a snapshot name over
128 characters or a version over 64 is `400`, checked before anything is added to the context. The
capture method is **`YamlImport`**; a blank snapshot name defaults to the *requested* suite name,
before any "(Imported)" suffix; `notes` defaults to *"Imported with suite YAML."*.

**Matching is by the SHA-256 of the stored form** — after flattening, `NormalizeFlattenedText` and
the cap — so the server, never the client, decides whether two boards are the same.
`BenchmarkSnapshotImporter.StoredForm` computes it, and `CreateForSuiteAsync` normalizes through
the same private helper, so the preflight and the import cannot disagree.

| Identical snapshot found… | What the import does |
|---|---|
| …attached to **no** suite | **Reuses it.** No new row; its name, version, notes and capture method are left as they are, so the file's are dropped. |
| …attached to **another** suite | **Creates a copy**, with the `(2)` name suffix, and the review step says so. |

Why a copy: `BenchmarkSuite.GameSnapshotId` has a unique index and the rest of the system is built
on one board having one owner — the Snapshot Viewer edits the text in place, *Upload Snapshot* with
replace **deletes** the old board, the snapshot DTO names one owning suite. De-duplication suits
immutable content; a snapshot is a mutable, suite-owned record. A run records the snapshot's
SHA-256 **by value**, so two identical copies stay fully comparable, and a copy costs at most
~60 KB.

The suite, its questions and the board land in **one save**. An `ArgumentException` from the
importer — text that flattens to nothing — is `400`; the race in which two imports grab the same
free board at once trips the unique index and returns `409` *"The snapshot was attached to another
suite a moment ago. Import again."* In both cases nothing is persisted.

**The preflight.** `POST snapshots/match` takes `{ text }` and returns
`{ sha256, charCount, truncated, isHtml, match }`, where `match` is `null` or
`{ id, name, suiteId, suiteName }` for a stored snapshot with that hash — an unattached one
preferred when several exist. It writes nothing. The import dialog calls it once per validated
document when the review step opens in suite mode, and the review step reports which of the three
outcomes applies, plus *"cut at 60,000 characters"* when `truncated`. A failed preflight says the
check could not be made and the import still works, because the server applies the same rule
itself. Unticking the checkbox imports the suite without a snapshot. A *"different board"* result
for a file whose `suite` block is the export verbatim means the stored board predates line-ending
normalization and still holds carriage returns; repair it with the Snapshot Viewer's **Normalize
line endings** (see Sanitizer Convergence), and the file needs no change.

**The `sha256` warning.** Every export writes the stored board's hash. On import the server
recomputes it from `text`, and a difference is a **warning** on the review step — *"the text
differs from the snapshot this file was exported from — it was edited, or damaged in transit"* —
never an error, because editing the board in the file is legitimate. An agent-authored file simply
omits the key.

**Difficulty travels.** `difficulty` is parsed per Q4, carried through `toImportItems` in every
mode, and stored as `item.Difficulty ?? BenchmarkDifficulty.Simple` — so an omitted `difficulty`
becomes **Simple**, silently. That is the **authored** band only: the AI-assessed difficulty
(1–100) is what weights the Intelligence Index, the assessor is never shown the authored band, and
the launcher refuses the suite until **Assess Difficulty** has rated every question.

**Rubric notices.** For every question whose imported rubric is present and changed, the review
card lists advisory *Rubric:* notices from `lintRubric`; they never block the import:

| Code | Trigger |
|---|---|
| `no-required` | No line starting `**REQUIRED**`. |
| `form-readability` | A line starting `**FORM** (readability)`, a FORM label that asserts a grading link. |
| `bold-parenthetical` | A heading with its parenthetical inside the bold markers, as `**FORM (…)**`, which breaks `BenchmarkRubricCitationValidator`'s bold-heading look-ahead. |
| `no-board-facts` | The open suite has a snapshot and the rubric has no `**BOARD FACTS**` line. |

Endpoints: `POST suites/{suiteId}/questions/import`, `POST suites/import` and
`POST snapshots/match` (§ 6).

**Two help dialogs, one component.** `QuestionYamlHelpDialogComponent` takes a
`variant` input and is instantiated twice on the benchmark page: `#questionYamlHelpDialog`
(`variant` defaults to `questions`) and `#suiteYamlHelpDialog` (`variant="suite"`). Because both
live in one document, every element id carries the variant's `idPrefix` — `yaml-help` and
`suite-yaml-help` — since a duplicated id silently breaks `aria-labelledby`, `aria-controls`, the
tooltip anchors and the exclusive accordion. The import dialog's *Open the format help* link routes
to whichever matches the open import's mode. The **suite** variant is titled *Suite YAML Import and
Export*, opens from the help icon on the Manage Suites toolbar, and has the tabs *Workflow*,
*Format*, *From a Snapshot*, *Examples* and *AI Prompt*. It makes **no server call**: its guide
text is static, in `suite-yaml-guide.ts`. Its *AI Prompt* tab holds an explanation, an **Open the
Snapshot Suite Wizard** button (Feather `compass`) and the step-by-step instructions of both routes
(`buildSuiteWorkflowInstructions('both')`, downloadable as `overseer-snapshot-suite-steps.md`); the
*From a Snapshot* tab carries the same button (`GuideTab.action: 'wizard'`). The button emits
`(wizardRequested)`, and the page closes the help before it opens the wizard, so the two never
stack. The prompt builder lives only in the wizard. Every tab of both variants opens with a
plain-text ingress saying what the tab is for (`GuideTab.ingress`).

**Code samples.** Every code sample in both variants is an `app-code-block`
(`shared/code-block/code-block.component.ts`): the exact text in `<pre><code>`, never injected as
HTML, with a Copy icon button in its top-right corner — a Feather check for two seconds and a
polite *Copied* announcement on success, a visible line under the block on failure. With a
`caption` it draws a header bar holding the file name and the buttons **Download, Copy**. A guide
tab's Markdown is split by `splitGuideMarkdown` (`guide-segments.ts`) into prose, rendered through
the Markdown pipe as before, and column-0 fenced code, rendered as caption-less code blocks — the
pipe's sanitized `innerHTML` cannot hold a component. On the *Examples* tab each disclosure reads
title, divider, description, then a captioned code card; the questions variant's AI instructions
are a captioned code block too.

The **questions** variant (*Import/Export Help* on the Manage Questions toolbar, also reachable
from the import dialog) is full height with five tabs: *Workflow*, *Replace or Create*, *Format*, *Examples* (six copyable,
downloadable YAML documents in an exclusive `<details name>` accordion, each spec-checked to parse
and validate), and *AI Prompt*, the last holding a copyable, downloadable set of instructions for an
AI. The guide text lives in `HUMAN_GUIDE_TABS` in
`question-yaml-format.ts`. The *AI Prompt* text is assembled by `buildAiInstructions`: the YAML
shape comes from the client, and the *Writing a rubric* section (section rules, grading semantics,
worked example) and the *Difficulty bands* section come from `BenchmarkRubricAuthoringGuidance`
through `GET rubric-authoring-guidance` — the same class `BenchmarkGenerationPrompt` reads, so the
instructions and the generation prompt cannot drift apart. The dialog fetches it on first open; if
the fetch fails, the tab says so and the instructions carry a line telling the AI to ask for the
rubric guidance before editing rubrics.

---

## 6. API Endpoints

All benchmark endpoints require the `AdminOnly` authorization policy:

### Scoring Profiles
- `GET /api/admin/benchmark/scoring-profiles`: List all scoring profiles.
- `POST /api/admin/benchmark/scoring-profiles`: Create a new profile.
- `PUT /api/admin/benchmark/scoring-profiles/{id}`: Update profile configuration.
- `POST /api/admin/benchmark/scoring-profiles/{id}/default`: Mark profile as system default.
- `DELETE /api/admin/benchmark/scoring-profiles/{id}`: Delete profile (default cannot be deleted).

### Rubric Authoring Guidance
- `GET /api/admin/benchmark/rubric-authoring-guidance`: The rubric section rules, grading semantics, worked example, FORM label and the three difficulty bands (`name`, `range`, `description`) from `BenchmarkRubricAuthoringGuidance`, for the YAML help dialog's *AI Prompt* instructions. No database access.

### Difficulty Rating
- `POST /api/admin/benchmark/suites/{id}/rate-difficulty`: Auto-rate difficulty for all questions in a suite with an explicitly selected assessor model; returns `{ ratedCount, suite }`.
- `POST /api/admin/benchmark/questions/{id}/rate-difficulty`: Auto-rate difficulty for a single question with an explicitly selected assessor model; returns `{ difficulty }`.

### Suites & Questions
- `GET /api/admin/benchmark/suites`: List all suites with question counts and assessed question progress. No longer seeds a default suite when the list is empty — an empty database returns an empty list; see *Default Suites* below.
- `POST /api/admin/benchmark/suites`: Create a new suite.
- `PUT /api/admin/benchmark/suites/{id}`: Update suite name and description.
- `DELETE /api/admin/benchmark/suites/{id}`: Delete suite.
- `POST /api/admin/benchmark/suites/{id}/duplicate`: Clone a suite, its questions, and their assessment snapshots.
- `GET /api/admin/benchmark/suites/default-catalog`: List every default suite file found on disk (`DefaultSuiteCatalogEntryDto[]`: key, version, name, description, question count, per-band counts, file name, `error` when the file does not parse, `alreadyImportedCount` and `alreadyImportedNames`). No AI calls; cached per file `LastWriteTimeUtc`.
- `POST /api/admin/benchmark/suites/import-default`: Import one or more default suites by key (body `{ keys: string[] }`, 1–20; 400 when empty). Returns `{ imported: BenchmarkSuiteDto[], skipped: { key, reason }[] }` — imported suites arrive unassessed; import never overwrites an existing row, and a name collision is imported as `"<name> (2)"`, `(3)`, etc.
- `GET /api/admin/benchmark/suites/{id}/item-analysis`: Per-item statistics over the suite's stored runs, with the suite-level sample size, assessor mix and scoring-method mix. Pure arithmetic; no AI calls, no spend gate.
- `GET /api/admin/benchmark/suites/{id}/rubric-gaps`: Clustered unverified claims with a `LikelyRubricGap` / `LikelyHallucination` verdict per cluster. No AI calls.
- `POST /api/admin/benchmark/suites/{id}/validate-citations`: Resolves the rubrics' `**SOURCE**` citations against the running source and wiki indexes. A POST rather than a GET because it walks the whole index. No AI calls.
- `POST /api/admin/benchmark/suites/{id}/coverage-analysis`: Asks an explicitly selected model which subsystems the suite does not test (gated by spend caps). Returns a **read-only report**; nothing is written into the suite, and no endpoint exists that would.
- `POST /api/admin/benchmark/suites/{id}/description-generation`: Drafts a suite description with an explicitly selected model (body `{ generatorModelConfigurationId, instructions?, includeSnapshot, includeDebugText }`; gated by spend caps). 400 for a missing or unusable configuration, 404 for an unknown suite. Returns `SuiteDescriptionGenerationResultDto` with the text, timing, tokens, cost and log; nothing is saved. See *AI-Generated Suite Descriptions*.
- `GET /api/admin/benchmark/suites/{id}/questions`: List questions by order index with assessor snapshot properties.
- `POST /api/admin/benchmark/suites/{id}/questions`: Add a question to a suite.
- `PUT /api/admin/benchmark/questions/{id}`: Update a question (clears assessment snapshot if content changed).
- `DELETE /api/admin/benchmark/questions/{id}`: Delete a question.
- `PUT /api/admin/benchmark/suites/{id}/questions/reorder`: Reorder questions via ID array.
- `POST /api/admin/benchmark/suites/{suiteId}/questions/import`: YAML questions import (body `{ items: [{ questionId?, questionText?, difficulty?, expectedPoints?, replaceExpectedPoints }] }`). Items with `questionId` replace, the rest are created; 404 for an unknown suite, 400 for a foreign or duplicate id, a create without text, or the question cap — all before any write. Returns `{ createdCount, replacedCount, unchangedCount, questions }`. See *YAML Import and Export*.
- `POST /api/admin/benchmark/suites/import`: Create a new suite from a YAML import (body `{ name, description?, questions: [...], snapshot? }`). 400 for a blank or over-128-character name, no questions, a question without text, or the question cap; a taken name becomes `"<name> (Imported)"`. The optional `snapshot` is `{ name?, text, sourceGnollHackVersion?, capturedAtUtc?, notes? }`: 400 for blank text, text over 4,000,000 characters, a snapshot name over 128 or a version over 64; 409 when the board this import meant to reuse was attached elsewhere a moment earlier. The suite, its questions and the board are one save. Returns `BenchmarkSuiteDto`. See *YAML Import and Export*.
- `POST /api/admin/benchmark/snapshots/match`: Read-only preflight for a suite import (body `{ text }`). Returns `{ sha256, charCount, truncated, isHtml, match }`, where `match` is `null` or `{ id, name, suiteId, suiteName }` for a stored snapshot with the same stored-form hash, preferring one no suite owns. 400 for blank text, text over 4,000,000 characters, or text that flattens to nothing. Writes nothing.
- `POST /api/admin/benchmark/suites/{id}/snapshot`: Attach a board built from uploaded snapshot text or an HTML dump to this suite (body `{ name, content, contentKind, notes?, sourceGnollHackVersion?, replaceExisting }`). 409 when the suite already has a snapshot and `replaceExisting` is false. Returns `{ board, suite }`. See *Game Snapshots*.

### Runs & Scoring
- `POST /api/admin/benchmark/runs`: Start a benchmark run (gated by hourly/daily caps and same-provider acknowledgement). An optional `reportWriterModelConfigurationId` names the run's report writer (§ *Harness Version 42 Updates*); a writer from the candidate's provider needs `acknowledgeSameProviderReportWriter`, and without it the start answers 409 with a `SameProviderWarningDto` of role `reportWriter`, after the assessor's own same-provider check.
- `GET /api/admin/benchmark/runs`: List historical runs, newest first; optional `?suiteId=` and `?take=` (default 50, at most 1,000, which Run History asks for).
- `GET /api/admin/benchmark/runs/{id}`: Full run detail with question answers, compliance purpose statement, and assessment.
- `GET /api/admin/benchmark/runs/active`: Return `{ runId }` for the run currently executing, or 204 when idle. Lets a client that reloaded mid-run reattach to it; the client then calls `GET .../runs/{id}` for the detail.
- `POST /api/admin/benchmark/runs/{id}/rescore`: Recompute indices for an existing run from its stored levels under the run's own scoring profile (ungated arithmetic). A `scoringProfileId` in the request is accepted for compatibility and ignored.
- `POST /api/admin/benchmark/runs/{id}/answers/{answerId}/reassess`: Re-assess a single question's answer (gated by spend caps). `trial: true` records the verdict in the second-reader slot (the reference-reader slot in a panel run) and changes **no** score, level, flag or index — including the run's `Status` and `CompletedAtUtc`; overwriting an existing automatic second-reader verdict additionally requires `replaceExistingSecondOpinion: true`.
- `POST /api/admin/benchmark/runs/{id}/calibrate`: Re-grade every answer of a finished run with another assessor and store the agreement statistics only (gated by spend caps). Writes no `BenchmarkRunAnswer` field.
- `GET /api/admin/benchmark/runs/{id}/calibrations`: List prior calibrations for a run, newest first.
- `GET /api/admin/benchmark/suites/{id}/last-assessor`: The assessor of the suite's most recent completed run, for the start dialog's assessor-change advisory. Returns an empty object for a suite with no completed run.
- `POST /api/admin/benchmark/runs/{id}/cancel`: Cancel an active run. The live run's own abort path records what it consumed — the totals over the answers that completed, and the wall clock up to the stop — and publishes no index. When there is no live run to cancel the row is orphaned and its abort path will never run, so the endpoint records those totals itself, deriving the elapsed figure from the two timestamps. When the row's answer rows already cover its suite — a cancelled retry of a finished run — it is restored to the status those answers describe rather than set to `Canceled`, with `Canceled by operator.` as the reason, so the cancel does not lock the run out of later re-runs.
- `POST /api/admin/benchmark/runs/{id}/rerun-failed`: Re-run every question whose answer failed, hit a provider error, or came back empty (`BenchmarkRunFinalizer.NeedsReExecution`) (gated by spend caps). On a recorded run (harness 56 and later) each such re-run, and each single-answer re-run, is one **repair pass**: it increments `RepairPassCount`, and `ProviderRepairPassCount` when a re-executed answer had failed at the provider, and every re-executed answer's `ReExecutionCount`. The provider attempt ledger keeps every attempt of the replaced answers; only their `ModelCallTelemetry` rows are replaced ([`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md) §§ 2 and 7). Cancelling it restores the run to the status its answers describe. After this and every other run-level repair (rerun answer, retry failed assessments, retry claim verification, rerun synthesis, reassess without `trial`, rescore), each `Stopped` or `CompletedWithErrors` battery run holding the run as a member is reconciled, and finished when every slot is then usable (§ *Harness Version 52 Updates*).

> A run that stopped before finishing its suite is refused by **rescore**, **rerun-failed**, **reassess**, **rerun answer**, **rerun synthesis**, **retry failed assessments** and **retry claim verification**: each ends in a full finalisation, which would publish an Intelligence Index and a Speed Index computed over only the questions that completed, into the same columns a complete run uses. The test is `BenchmarkRunFinalizer.IsAbortedRun` — `Canceled` or `Failed` **and** fewer answer rows than `TotalQuestionCount` — so a `Canceled` run whose answers cover its suite is accepted, and its re-run is finalised over the whole suite. Reading, reporting, calibrating, cancelling and deleting such a run are unaffected, and a `CompletedWithErrors` run — which did reach the end of its suite — is not refused. The run summary and detail DTOs carry the verdict as `isAborted`.
- `GET /api/admin/benchmark/runs/{id}/report`: Download server-rendered Markdown report with compliance manifest.
- `DELETE /api/admin/benchmark/runs/{id}`: Delete a single run.
- `GET /api/admin/benchmark/suites/{id}/runs/footprint`: Return stored run count and total answer character footprint for a suite.
- `DELETE /api/admin/benchmark/suites/{id}/runs`: Bulk delete all stored benchmark runs for a suite.

#### Multi-Run: Limits, Series, Groups and Analysis
- `GET /api/admin/benchmark/runs/limits`: The caps and the live **rolling-window** counts — `maxRunsPerHour`, `maxRunsPerDay`, `runsInLastHour`, `runsInLast24Hours`, `remainingDailyHeadroom` (never negative), `maxRunCountPerSeries` and `maxMembersPerBattery` (`Benchmark:Battery:MaxMembers`). The Number of runs field binds its `max` to this rather than to a literal, so raising the configured cap raises the field with it; in battery mode it is Runs per Suite and binds to `floor(maxMembersPerBattery / K)`.
- `POST /api/admin/benchmark/runs/series`: Start a series of `RunCount` identical runs. `POST .../runs` with `runCount > 1` routes here too, so the two cannot diverge.
- `GET /api/admin/benchmark/runs/series/{id}`: Series status, stop reason, per-member rows, and **both** the member-1 and current instrument hashes — which is what makes a refused resume self-explaining.
- `GET /api/admin/benchmark/runs/series/active`: The series being driven, or the most recent resumable one; 204 when there is none.
- `POST /api/admin/benchmark/runs/series/{id}/cancel`: Cancel the in-flight member and the series. Terminal, and not resumable.
- `POST /api/admin/benchmark/runs/series/{id}/resume`: Continue from `CompletedRunCount + 1`. Answers **409** naming the moved hash when the instrument changed since member 1; `acknowledgeInstrumentChange` proceeds and forces the resulting group to Tier C.
- `GET /api/admin/benchmark/runs/groups`, `GET .../groups/{id}`: Analysis groups, with tier, member rows and member run ids, `nameIsGenerated`, latest-analysis id with its headline index, half-width, speed index and cost per run, a staleness flag (membership changed, or a member re-run after the analysis), and the tested model's identity (display name, provider, model id, thinking level, reasoning mode) taken from the newest member run.
- `GET /api/admin/benchmark/runs/groups/suggestions?suiteId=`: Clusters of the suite's settled runs that share a full comparability key hash, resolve Tier A and are not already a group or inside one; newest first, at most 20. Read-only.
- `POST /api/admin/benchmark/runs/groups/preview`: The tier a set of runs *would* resolve to, without creating anything, and `duplicateOfGroupId` when a group of the suite already holds exactly these runs. This is what the group builder shows while runs are still being selected.
- `POST /api/admin/benchmark/runs/groups`, `PUT .../groups/{id}`, `DELETE .../groups/{id}`: Group CRUD. Creation and membership edits **refuse below Tier B** with the differing keys named, and permit Tier C only with an explicit `crossCondition`. Creation also refuses a set a group of the same suite already holds exactly (`duplicateOfGroupId`), takes an optional name of at most 256 characters (a blank one is generated), and analyzes a Tier A or Tier B group at once.
- `POST /api/admin/benchmark/runs/groups/{id}/analysis`: Compute and persist the statistics (statistics method 2); an optional `compareWithGroupId` adds the paired comparison, refused for the group itself and for a group of another suite. Refuses a Tier C set: such a set is two conditions, and a pooled index over it would describe neither.
- `GET /api/admin/benchmark/runs/groups/{id}/analysis`: The most recent stored analysis, or 204.
- `GET /api/admin/benchmark/runs/groups/{id}/report`: Download the multi-run Markdown report, built from the **persisted** analysis so it stays reproducible after a run is deleted.

#### Multi-Suite Batteries
All under `/api/admin/benchmark/batteries`; the full table, with bodies and status codes, is [`ai-benchmark-multi-suite.md`](ai-benchmark-multi-suite.md) § 5.
- `GET …/batteries`, `POST …/batteries`, `GET`/`PUT`/`DELETE …/batteries/{id}`: Battery definitions. An edit to the scheme, suites, order or weights increments `Revision`; the definition hash ignores the order. Delete answers 409 while one of the battery's runs is active.
- `POST …/batteries/{id}/archive`: Hide a battery from the launcher, or show it again with `{ "archived": false }`.
- `GET …/batteries/runs` (`?batteryId=&take=`, `take` at most 1,000), `GET …/batteries/runs/{id}`, `GET …/batteries/runs/active` (204 when none): Battery runs with their suite × round member grid.
- `POST …/batteries/runs`: Start a battery run. 202 `{ batteryRunId }`; 409 for a conflict or an unacknowledged same-provider grader or report writer; 404 for an unknown battery; 429 at the spend guard, except that with *Allow cap wait* an hourly or daily cap denial starts the battery run in `WaitingForCap`; 400 for an invalid request, a refused report writer or more launches than `Benchmark:Battery:MaxMembers` (or than the daily cap without *Allow cap wait*).
- `POST …/batteries/runs/{id}/cancel`: Cancel; 400 for a battery run already Completed, Cancelled or Failed. `POST …/batteries/runs/{id}/resume` with `{ mode: "Continue" | "RerunUnderCurrentInstrument" }`; 409 with the moved hashes when the instrument changed (a kept member graded under another scoring method included), and 409 while a member run is being re-run.
- `DELETE …/batteries/runs/{id}?deleteMembers=false`: Delete a battery run with its analyses and battery-completion documents; with `deleteMembers=true`, its member runs too, through the single-run delete. 204; 409 while it is driven or live.
- `POST …/batteries/runs/{id}/report-documents` (and `…/estimate`, `GET …/job`, `POST …/cancel`, `DELETE …/{documentId}`): The battery run's AI-written battery-completion documents, shaped like a run's run-completion endpoints below; see `ai-benchmark-report-pack.md` §§ 9 and 14.
- `POST …/batteries/runs/reuse-preview`, `POST …/batteries/runs/{id}/members`, `GET …/batteries/runs/{id}/members/candidates?suiteIndex=&round=`: Preview which earlier runs a start would reuse, attach a run to a slot, and list the candidates for one slot.
- `POST …/batteries/runs/{id}/analysis` (optional `{ compareWithBatteryRunId }`), `GET …/batteries/runs/{id}/analysis` (204 when none), `GET …/batteries/runs/{id}/report`: The composite analysis, the paired comparison, and the Markdown report from the persisted analysis. The `POST` first reconciles a `Stopped` or `CompletedWithErrors` battery run, and afterwards schedules its battery-completion documents when they are due.
- `GET …/batteries/leaderboard?definitionSha256=`: The latest analysis of every battery run of one definition, ranked within each comparability class.

> While a series or a battery is running it holds the orchestrator claim, and `POST runs`, `reassess`, `calibrate`, `answers/{answerId}/rerun`, `rerun-synthesis`, `retry-failed-assessments`, `retry-claim-verification` and `rerun-failed` all answer **409** with *"A benchmark series is running; wait for it or cancel it."* or *"A battery is running; wait for it or cancel it."*

#### Model Comparison and Paired Tests
- `GET /api/admin/benchmark/model-comparison?runIds=&groupIds=&batteryRunIds=&pricingBasis=`: The comparison (one point per entry). `batteryRunIds` may not be combined with runs or groups (400, *"A comparison holds either battery results or runs and analysis groups."*); the response carries `subjectKind` (`Runs` or `Batteries`) and `baselineBatteryName`.
- `GET` or `POST /api/admin/benchmark/model-comparison/comparability`: The comparability index for a picker, the same body either way; the client uses POST, since several hundred ids do not fit in a query string. At most 1,000 runs and 500 groups.
- `POST /api/admin/benchmark/model-comparison/paired`: The wizard's paired tests (*Paired Tests* above). Body `{ runIds, groupIds, batteryRunIds, pricingBasis, mode: "Reference" | "AllPairs", referenceKey?, recompute? }`; the comparison is recomputed from the same sources, so the entries and degrade flags are the wizard's. Returns `{ computedAtUtc, subjectKind, pricingBasis, mode, referenceKey, entryKeys, allPairsLimit, singleRunCaveat, measuresNote, measures[] }`, each measure a family with its pairs. 400 for a mixed request, for fewer than two comparable entries (*"Comparing needs two comparable entries."*) and for *All pairs* above 12. Cached for 10 minutes; `recompute: true` bypasses the cache.
- `POST /api/admin/benchmark/model-comparison/paired/battery`: The Battery Run Report's Paired Test rows, body `{ batteryRunId, baselineBatteryRunId, pricingBasis }`, judged by M7's eligibility rule. 404 for an unknown battery run; 400 *Not comparable: …*.
- `POST /api/admin/benchmark/runs/{id}/paired-comparison`: The run report's Paired Test tab, body `{ baselineRunId, pricingBasis }`; this run is the treatment. Returns the kind (`ModelComparison`, `Verification` or `Replicate`), its explanation, the changed keys, every differing key, the degrade flags, the single-run caveat and the measures as one unadjusted pair. 400 when the runs are not comparable, a run has not finished, or the suites differ; 404 for an unknown run.
- `POST /api/admin/benchmark/runs/{id}/paired-comparison/kinds`: Body `{ runIds }`, at most 1,000: the kind each candidate baseline would make with this run, in request order, so the tab can group its select. Reads no answer text.
- `POST /api/admin/benchmark/model-comparisons/identify`: Body `{ runIds, groupIds, batteryRunIds }`. The numbered comparison of the selection (*Comparison #N*), created and named when the entry set is new, else returned as it is: `{ id, name, customName, defaultName, entryCount, subjectKind, entryKeys, createdAtUtc, renamedAtUtc }`. 400 for no body, an empty selection, battery results mixed with runs or groups, or an entry that does not exist. Makes no model call.
- `PATCH /api/admin/benchmark/model-comparisons/{id}`: Body `{ name }`: renames the comparison, trimmed; an empty or null name restores its default name. 400 for a name over 160 characters; 404 for an unknown comparison.
- `GET /api/admin/benchmark/model-comparisons`: Every numbered comparison, newest first, with its display, custom and default names, entry count, subject kind, document count, last document time and creation time.
- `GET /api/admin/benchmark/baseline-model`: The GnollBench baseline model `{ snapshotId, displayName, provider, modelId, thinkingLevel, reasoningMode, serviceTier, maxOutputTokens, sourceConfigurationId, setAtUtc }`; 204 when none is set.
- `PUT /api/admin/benchmark/baseline-model`: Body `{ configurationId }`: sets the baseline model to that configuration's current settings and returns it, or clears it for a null id (204). Appends a history row either way. 400 for a missing configuration or one without the Benchmark role. The model comparison response carries `baselineModel`, `baselineModelEntryKey` and `baselineModelState` (§ *Baseline Model*).

#### Rubric Gap Author
- `POST /api/admin/benchmark/rubric-gap-author`, `GET .../{jobId}`, `GET .../active`, `POST .../{jobId}/cancel`: An AI job that **drafts** proposed rubric additions from verified claim clusters, using read-only tools to confirm each citation. It writes nothing.
- `POST /api/admin/benchmark/questions/{id}/rubric-additions/accept`: Apply **one** operator-approved draft and bump that question's item revision. The request carries the **final text the human submits**, which may be the draft edited or replaced outright; the acceptance record stores the drafting model, the cluster, the citation, and whether the text was taken **verbatim or edited**.

  > There is deliberately **no accept-all endpoint**. § 7 rung 1 of `server_benchmark_to_chat_transfer` requires human authorship of curated knowledge, and `BenchmarkRubricGapDetector`'s own documentation says a gap is *"surfaced for a human to fold into the rubric — never applied automatically"*. One endpoint, one draft, one click, one item-revision bump. Editing before accepting strengthens the authorship claim rather than weakening it.

#### Report Packs and Documents
- `POST /api/admin/benchmark/report-packs/preview`: The fact sheets and writer prompts for a report pack, without a model call (body as for the start). Per-model scope: the first subject, the lettered peers, `writtenDocuments` (the Report Pack documents already stored for this comparison and that subject, the newest per audience) and each subject's per-model documents. Comparison scope: the covered models with their letters, the covered set's `writtenDocuments` and `otherModelSets`. Both: the numbered comparison once identified (`comparisonId`, `comparisonName`; never created here), the estimated tokens, cost and share of the writer's context window per document, the same-provider warning and any refusal. A subject with no peer is answered with the peerless refusal and no estimate.
- `POST /api/admin/benchmark/report-packs`: Start a report-pack job. Body `{ runIds, groupIds, batteryRunIds, pricingBasis, scope, subjectKey, subjectKeys, coveredEntryKeys, audiences[], writerModelConfigurationId, acknowledgeSameProvider, replaceDocumentIds }`: `scope` 1 writes per-model documents for each of `subjectKeys` (else `subjectKey`), `scope` 2 comparison-wide documents over `coveredEntryKeys` (empty means every entry that is not Excluded); audiences 1 Executive Summary and 5 Root Cause Analysis (each scope refuses an audience it does not write, the retired 2 and 3 included); `replaceDocumentIds` names written documents to replace once the new ones are stored. Returns 202 `{ jobId }`; the comparison is numbered before the job starts. Per-model refusals, in order: 400 for battery results mixed with runs or groups; 400 for an unknown entry or an Excluded subject; 400 for a subject with no peer (*"A comparison report compares one model with at least one other. …"*); 400 for a writer that is invalid, disabled, keyless, not Benchmark role or refused by the endpoint policy; 400 when the writer is a subject's own model; 400 for no audience, or one the scope does not write; 400 for a prompt above 90 % of the writer's context window; 400 for a `replaceDocumentIds` entry the job does not write again; 409 `{ error }` when a requested document is already written for this comparison and subject and not replaced (*"The <document name> about <subject> is already written for this comparison. Delete it in step 4 to write it again."*); 429 at the spend cap (`BenchmarkComplianceGuard.CanSpendAsync`); 409 for a same-provider writer without `acknowledgeSameProvider`; 409 with the running job while another job runs. Comparison scope adds 400 for a covered entry outside the comparison or Excluded, 409 for fewer than 2 or more than 12 covered models, and 400 for a writer that is a covered model's configuration; its full order is in `ai-benchmark-report-pack.md` § 9.
- `POST /api/admin/benchmark/report-packs/layout-preview`: Multipart: a `request` field (a preview request with `audience`, `paper`, `naming`, `layout` and `charts`) and up to 12 files `<figureKey>.png`, at most 40,000,000 bytes. Returns one document as `application/pdf`, rendered by the real PDF renderer with placeholder text in the writer's slots, the real tables and the given charts and layout; no model call, nothing stored. 400 for an invalid request or chart, 409 for a covered set outside 2 to 12, 413 for a document too large. See `ai-benchmark-report-pack.md` § 15.
- `POST /api/admin/benchmark/runs/{runId}/report-documents`: Write a finished run's missing run-completion documents (Executive Summary and Root Cause Analysis) with the writer in the body, `{ writerModelConfigurationId, audiences?, acknowledgeSameProvider, replaceDocumentIds? }`, which is recorded on the run as its report writer; `audiences` names the documents to write, and null or empty writes every missing one; `replaceDocumentIds` names the run's Root Cause Analysis a **Rewrite with controls** replaces once the new one is stored. Returns 202 with the run's Pending status and the documents the job will write. 400 when the run has no final synthesis, an audience is not a run-completion document, or the writer is refused (unusable, the model under test, the endpoint policy); 404 for an unknown run; 409 when a requested document is already written (or, with none requested, every one is), when a job for the run is Pending or Writing, or, with a `SameProviderWarningDto` of role `reportWriter`, for a writer of the candidate's provider without `acknowledgeSameProvider`; 429 at the spend cap. See `ai-benchmark-report-pack.md` § 11.
- `GET /api/admin/benchmark/runs/{runId}/report-documents/job`: The run's current or last run-completion job: phase (Queued, Preparing, Writing, Finished), queue position and blocking job, writer, per-document times, tokens and cost, the log, the persisted status and message, and the server's time. 204 when this process knows no job for the run (none since a restart, or a finished job older than 6 hours); 404 for an unknown run.
- `POST /api/admin/benchmark/runs/{runId}/report-documents/cancel`: Cancel the run's job, queued or writing; documents already written are kept and the run's status becomes Canceled. 202 with the job view; 409 when nothing is in progress; 404 for an unknown run.
- `POST /api/admin/benchmark/runs/{runId}/report-documents/estimate`: Per-document and total cost estimates for writing the run's documents with a writer (body `{ writerModelConfigurationId, audiences? }`), each as a range — the first call only (`estimatedCostUsd`, `estimatedTotalCostUsd`) to one repair turn per document (`estimatedCostWithRepairUsd`, `estimatedTotalCostWithRepairUsd`) — with its refusal or same-provider warning. No model call.
- `DELETE /api/admin/benchmark/runs/{runId}/report-documents/{documentId}`: Delete one of the run's own run-completion documents; the run's status returns to NotRequested. 204; 404 when it is not this run's run-completion document; 409 while the run's documents are being written.
- `GET /api/admin/benchmark/runs/{runId}/root-cause-controls` (and `GET …/batteries/runs/{id}/root-cause-controls`): The controls a Root Cause Analysis of the run or battery run would use, as `RootCauseControlsDto { controls: [{ modelLabel, provider, runId, batteryRunId, completedAtUtc, sharedQuestions }], controlLimit: "None" | "Moderate" | "Low", controlRun }` — at most three earlier runs of other models on the same exam under the same graders, the cap they leave, and, when fewer than two qualify, the `control` run from the same preparation the Root Cause Analysis uses; the same lookup the document's preparation makes. No model call; 404 for an unknown run or battery run. See `ai-benchmark-report-pack.md` § 17.
- `GET /api/admin/benchmark/report-packs/jobs/{jobId}`: Job progress, per document.
- `GET /api/admin/benchmark/report-packs/jobs/active`: The running report-pack job, or 204.
- `POST /api/admin/benchmark/report-packs/jobs/{jobId}/cancel`: Cancel a report-pack job.
- `GET /api/admin/benchmark/report-documents?suiteId=&runId=&comparison=&comparisonId=&origin=&subject=&take=`: List stored documents without rendered text, each with `runChangedSinceGeneration` and `peersChangedSinceGeneration` from its runs' scoring fingerprints, its comparison key, peer count, pricing basis and peer letters, its numbered comparison (`comparisonId`, `comparisonName`), `scope`, `coversAllEntries`, `coveredSetKey`, `comparisonModelCount` and `coveredModels`, and its charts' `chartCount`, `chartFigureKeys` and `chartSettingsHash` read from the chart manifest. `origin` takes `reportPack`, `runCompletion` or `batteryCompletion`, `comparison` takes `run:`/`group:` keys or `battery:` keys, `comparisonId` a comparison number, and `subject` one `run:`, `group:` or `battery:` key matched exactly. The filters are in `ai-benchmark-report-pack.md` § 9.
- `GET /api/admin/benchmark/report-documents/{id}`: Document detail: metadata, validation notes and the facts JSON; a Root Cause Analysis also returns its `recommendedRuns` and `checks`, and a run- or battery-completion one the `controls` it used.
- `GET /api/admin/benchmark/report-documents/{id}/render?disclosure=summary|detailed|full&peers=named|anonymized`: Render a stored document as `text/markdown; charset=utf-8`, deterministically and with no model call. 400 for a refused combination (the Root Cause Analysis renders at `full` only).
- `DELETE /api/admin/benchmark/report-documents/{id}`: Delete a document; its `BenchmarkReportDocumentRuns` rows cascade and its chart folder is removed. Deleting a run never deletes a document. Deleting a run's run-completion document returns the run's status to NotRequested when no job is in progress.
- `PUT /api/admin/benchmark/report-documents/{id}/charts`: Replace a document's whole chart set with the PNGs the browser drew (at most 24 images, 4 MB each, 40,000,000 bytes per request), and its layout: an optional `layout` `{ version: 1, figures: [{ key, widthShare, rowGroup }], maxHeightShare }` stored in the chart manifest, absent meaning every figure full width on its own row under a 60 % height cap. 400 for a stand-alone document, for chart storage that is not configured, for any chart refused and for an invalid layout; 404 for an unknown document. A Root Cause Analysis's server-drawn charts are kept.
- `DELETE /api/admin/benchmark/report-documents/{id}/charts`: Remove a document's charts. 204; 404 for an unknown document.
- `POST /api/admin/benchmark/report-documents/{id}/charts/redraw`: Redraw a stored Root Cause Analysis's four server-drawn charts from its facts JSON. No model call.

The PDF and Word renderings of a document (`…/render/pdf`, `…/render/docx`, and `inline=true` on the PDF for viewing in a browser tab), with its charts drawn in them, and the chart endpoints' bodies and limits are in `ai-benchmark-report-pack.md` §§ 9 and 13. Clearing every chart image is a Database tab maintenance action, `POST /api/admin/maintenance/clear-report-charts` (`chat-data-retention.md`).

### Chat Consistency

`AdminChatConsistencyController`, `/api/admin/benchmark/chat-consistency` (`AdminOnly`): the model
axes, timeline and run table, the analyses and their report documents, the common-grader re-grade,
grader anchors and annotations. Every route, with its responses, is listed in
[`ai-benchmark-chat-consistency.md`](ai-benchmark-chat-consistency.md) § 19.

### Model Batches

`AdminBenchmarkModelBatchesController`, `/api/admin/benchmark/model-batches` (`AdminOnly`): `POST
preflight` (the guardrail findings and the projection, spending nothing), `POST runs` (start), `GET
runs/active`, `GET runs`, `GET runs/{id}`, `GET runs/{id}/diagnostics`, `POST runs/{id}/cancel`, `POST
runs/{id}/resume`, `POST runs/{id}/members/{memberId}/skip` and `DELETE runs/{id}`. Every route, with its
responses, is listed in [`ai-benchmark-model-batches.md`](ai-benchmark-model-batches.md) § 11.
`GET /api/admin/benchmark/runs/limits` carries `maxModelsPerBatch`, and a run's detail and a series carry
`modelBatchRunId`; a series resume of a member of a batch that is not final answers **409**.

---

## 7. AI Provider Terms Compliance Controls

The AI Intelligence Benchmark subsystem incorporates technical controls and auditable intent records to ensure operations represent internal model evaluation rather than data extraction, distillation, or training dataset harvesting.

### Summary of Applicable Provider Terms (Snapshot: 2026-09-01)
- **Anthropic** (Commercial Terms §D.4): Prohibits accessing services to train competing AI models or reverse engineer services. Prohibits Anthropic from training on Customer Content.
- **Google** (Gemini API Terms): Prohibits using services to develop competing models or reverse engineering/replicating components or parameter weights.
- **OpenAI** (Terms of Use): Prohibits using model output to develop competing models.

### Evaluation vs. Distillation Analysis
The benchmark performs domain evaluation:
- Outputs are not used to train, fine-tune, distill, or develop any AI model.
- Model completions are scored using an assessor model and formatted as Markdown reports for human administrator review to configure model selection in Overseer.
- Queries are ordinary single-turn requests evaluating domain understanding (NetHack/GnollHack mechanics and C source code).

### Technical Controls Enforced in Code
1. **Structural Growth Caps**:
   - `MaxQuestionsPerSuite` (Default: 50): Prevents question suites from expanding into scraping/harvesting pipelines. Enforced on manual question creation, suite duplication, and default suite import.
   - `MaxRunsPerHour` (Default: 5) & `MaxRunsPerDay` (Default: 20): Evaluated across all suites and models. Reaching either cap returns `HTTP 429 Too Many Requests` with a clear explanation naming the hit cap and configured limit.
   - Bounded store: Daily maximum data ingestion cannot exceed $20 \text{ runs} \times 50 \text{ questions} = 1,000 \text{ answers/day}$ even under continuous utilization.
2. **Same-Provider Evaluation Gate**:
   - When the tested model and assessor model share an AI provider (e.g., Google assessing Google, or Anthropic assessing Anthropic), `POST /api/admin/benchmark/runs` returns `HTTP 409 Conflict` with provider details.
   - The administrator must review and explicitly acknowledge the same-provider methodological notice (`acknowledgeSameProvider: true`).
   - Acknowledged status is persisted on `BenchmarkRun.SameProviderAcknowledged` and disclosed in generated reports.
3. **Auditable Purpose Statement**:
   - `Benchmark:Compliance:PurposeStatement` is recorded at execution time on `BenchmarkRun.PurposeStatementUsed` and included in every exportable Markdown report. The Executive Summary carries it, with the distillation prohibition, in its *Evaluation terms* block (`ai-benchmark-report-pack.md` § 1).
4. **Visible Footprint & Manual Bulk Deletion**:
   - Retention is indefinite by design to maintain historical evaluation records without automated purges.
   - To keep storage visible and actionable, each suite displays its stored footprint (run count and total answer character count) alongside a bulk deletion control (`DELETE /api/admin/benchmark/suites/{id}/runs`).

### Limits of Assessment
- Snapshot date: 2026-09-01. Click-through terms change over time.
- Enterprise agreements: Negotiated enterprise agreements override standard click-through terms.
- Engineering risk reduction: Automated abuse detection systems trigger on traffic shapes; rate caps and low concurrency protect API accounts from false-positive flags.

### Re-evaluation Triggers
Compliance review must be revisited if:
1. Benchmark results or comparisons are published externally as competitive claims.
2. Benchmark completions are used for automated ingestion, distillation, or downstream model tuning.
3. Daily run volumes or suite question sizes are increased by orders of magnitude.
4. AI providers update commercial use or evaluation terms.

### Sharing Reports with AI Providers
Report Pack documents (see [`ai-benchmark-report-pack.md`](ai-benchmark-report-pack.md)) can be sent to a model's provider. A provider copy is an Executive Summary rendered at **Summary** or **Detailed** disclosure, with **anonymized peers** by default; the Root Cause Analysis and every Full rendering are internal only.
- **Suite text never reaches a provider below Detailed, and rubrics never do.** Summary describes questions by topic; Detailed quotes every question, with answer excerpts, and carries a *do not publish* stamp. A rubric is the suite's answer key: once it leaves the team, the questions it grades can no longer measure any model that may have seen it.
- **Peers are anonymized by default** because a document naming competing models beside ranked results reads as a comparison between them. Sent to one provider privately it is not a publication, but a copy that is forwarded or quoted becomes one, and publishing benchmark results or comparisons externally as competitive claims is re-evaluation trigger 1 above. Naming peers in a provider copy is an explicit option with a warning, and an operator who uses it should treat the copy as potentially public.
- The documents state interval overlap descriptively and make no significance claim, and each states, in its own frozen wording (`BenchmarkReportFacts.NoSignificanceStatement`), that no pair of models was tested for significance, so a quoted sentence cannot be read as a claim the benchmark did not test. Since 2026-10-03 that wording no longer copies the Model Comparison wizard's *Pairwise significance* text, which now points to the wizard's Paired tests view; documents do not yet cite those tests.

---

## 8. Thinking Level Configuration & Output Limits

- **Pin Explicit Thinking Levels**: Benchmark and assessor System AI Configurations should pin an explicit **Thinking Level** (e.g. `high`, `medium`, or `none`). Leaving it on `Default` makes a run's reasoning behavior depend on the model and on `AnthropicSettings:ExplicitDefaultEffort`, which can compromise run-to-run comparability over time. From harness 62 the run report names the level an unset configuration sent, but comparability still compares configured levels.
- **Assessor Token Limits (`AssessorMaxOutputTokens`)**: Assessor completions share their `max_tokens` budget with internal reasoning/thinking output. The default fallback limit (`Benchmark:AssessorMaxOutputTokens`) is set to `32000` to prevent assessor evaluation JSON completions from being prematurely truncated when thinking is enabled. Individual assessor configurations can override this fallback using their per-configuration `MaxOutputTokens` setting.

---

## 9. Keeping Chat Limits in Step with the Benchmark

The benchmark measures what the Overseer chat can do, so a candidate runs under the limits a user's chat runs under. **From harness 64 the per-question caps are the chat's own keys**, read by `BenchmarkService.ResolveChatCap` with the chat's compiled defaults as fallbacks, so the two cannot drift apart. There are no `Benchmark:*` cap keys, and `BenchmarkChatParityTests` pins the equality:

| Cap | Key | Default |
|---|---|---|
| Tool calls | `AiPerformanceSettings:MaxCallsPerSession:Default` | 150 |
| Tool rounds | `AiPerformanceSettings:MaxToolIterations:Default` | 22 |
| Model calls | `SubAgentSettings:MaxTotalModelCalls` | 48 |
| Time | `AiPerformanceSettings:ChatRequestTimeout:Default` | 1,800 s, for every band |

The chat values remain user-adjustable in `/settings`; these are the defaults for a user who has never changed them, and a user's override does not reach a benchmark. `MaxResultLength` agrees at 10,000 on both sides. The caps are still recorded on the run per band (`ToolIterationCapsJson`, `TotalModelCallCapsJson`, `QuestionTimeoutSecondsJson`), and the Run Manifest is the place to confirm them.

**The scope difference is the part that is easy to misread.** `ToolExecutor` keys its counter on `ToolBudgetScopeId ?? SessionId`. The benchmark sets a per-question scope (`bench_{runId}_q{orderIndex}`), so the 150 is a **per-question** allowance: a question is a fresh chat, and 150 is what a fresh chat has. Chat sets none, so the same figure is the allowance for an **entire chat session** across a four-hour window. A long chat can therefore run out where no question can, and when it does the user sees a notice suggesting a new chat.

**Turn guidance is shared; notices are chat-only.** The limit warnings the model receives and the one recovery call for an unfinished answer are the same in both, through `AgentRunRequest.ApplyTurnGuidance`, which the chat and both candidate request sites set. Notices to the user, `ChatTurnLimitEvent` rows, the graceful end of a timed-out turn and the sanitized provider errors hang off `ReportTurnLimits`, which only the chat sets, because a benchmark has no user (`chat-response-telemetry.md` § 6). This is a difference in measurement, not in what the candidate receives. `TurnGuidance` holds the thresholds and the text; changing them changes what candidates receive, so a change needs a harness bump.

**Pre-injected wiki context agrees under Production** (harness 64), and is withheld under Source code only and Closed book, as those conditions withhold the wiki by definition.

**Web search is off in every run, under every condition: a deliberate, recorded divergence.** The chat's default is on (`UserAiSettings.EnableWebSearch`). A run's answers must stay reproducible from the local corpora, and a retrieval finding must never depend on what the web returned that day, so `EnableWebSearch` stays false at both candidate sites and `BenchmarkChatParityTests` pins it, naming the divergence so that a later "alignment" does not undo it silently. Sub-agents are off too, which is the production default rather than a divergence.

**History.** Before harness version 6 the chat allowed 15 tool iterations against the Advanced band's 22, and 50 tool calls against the Advanced band's 45. Through harness 63 the benchmark had caps of its own, flat from harness 13 (`Benchmark:ToolCallBudget` 45, `Benchmark:ToolIterations` 22, `Benchmark:TotalModelCalls` 28, and a per-band `Benchmark:QuestionTimeoutSeconds` of up to 720 s), and two invariants had to be re-checked whenever they were retuned: `AiPerformanceSettings:MaxToolIterations:Default` **equals** `Benchmark:ToolIterations` (22 = 22), and `AiPerformanceSettings:MaxCallsPerSession:Default` is **at least 3x** `Benchmark:ToolCallBudget` (150 ≥ 3 × 45). The 3x factor was empirical: on the 2026-09-03 run a single Advanced question executed up to **39** tool calls (Q13 and Q18, each 39 of 45), so a session budget had to cover several such questions rather than one. At the old default of 50, the second hard question in a session was refused mid-investigation with "Maximum tool calls per session exceeded."

**`report_feedback` is outside the tool budget** (from harness 60). Its handler sets `IToolHandler.CountsTowardCallBudget` to `false`, so `ToolExecutor` skips the quota block for it: it counts against neither a question's budget nor a chat session's, its result carries no `[Tool budget: …]` notice, and the benchmark's `ToolCallCount` excludes it, so *Budget Pressure* and *Budget Saturation* do not move. Its own cap is three accepted reports per turn (`ReportFeedbackTool.MaxReportsPerTurn`). See [`ai-feedback-reports.md`](ai-feedback-reports.md).

### Comparability Across Runs: The Budget Key Widened, the Scoring-Profile Key Narrowed

`BenchmarkComparabilityKey` resolves whether a set of runs may be pooled (§ 2's Multi-Run
Replicate Sets). Two of its keys changed, in opposite directions, and both bear directly on the
caps this section documents.

**The budget key widened.** `BenchmarkComparabilityKey.BudgetSignature` previously covered only
`MaxToolCallsPerQuestionUsed`, so two runs straddling a change to any of the other three caps —
the tool-iteration cap, the total model-call cap, or the per-question timeout — still resolved
Tier A, even though these very caps had already changed once (banded → flat, after run 13, as
above). `BenchmarkRun` now carries three nullable snapshot columns, written at run start from the
same configuration read the per-question path uses: `ToolIterationCapsJson`,
`TotalModelCallCapsJson`, `QuestionTimeoutSecondsJson`. Each is canonical per-band JSON with a
fixed key order and invariant-culture numbers — `{"Simple":22,"Intermediate":22,"Advanced":22}` —
so the comparability text is byte-stable; a flat cap renders its single figure under all three
band keys, which is literally what applied to every band, and the same shape survives a future
re-banding with no schema change. `BudgetSignature` now covers all four caps. Runs recorded before
the three columns existed render `(none)` for them, so they match each other and differ from newer
runs — correctly, because for those runs the harness genuinely does not know what caps applied.
**Operator-facing consequence: a group mixing runs from before and after a cap change now
correctly drops below Tier A.** That is the fix working, not a regression.

**The scoring-profile key narrowed.** `BenchmarkRun.ScoringProfileSnapshotJson` stores the whole
serialised profile entity — including `Name`, `IsDefault`, `CreatedAtUtc` and `ModifiedAtUtc` —
and the comparability key used to hash that entire blob. None of those four fields can move a
score, and all four moved the hash: renaming a profile, promoting a different profile to default,
or editing a field and reverting it each silently ended a comparable series with nothing in the
UI saying so. The key now hashes `BenchmarkScoringProfileService.CanonicalSignature`, computed
only from the profile's *scoring semantics* — the four dimension weights, a normalized
`LevelScoresJson`, `CriticalErrorCeiling`, the five second-reader fields and `MaxParallelQuestions`,
followed by `NotAttemptedScore` only when the profile sets one (the three speed constants are
fingerprinted apart by `SpeedCalibrationSignature` since Harness 28) — deserialized from the
stored snapshot, falling back to a hash of the raw blob when the snapshot will not deserialize.
The profile id still travels alongside
this signature in the key, because two profiles with identical scoring semantics are still two
profiles. `ScoringProfileSnapshotJson` itself is unchanged: it remains the historical record of
what the profile actually was.

Two consequences worth stating plainly: **nothing that matched before stops matching** — the key
is recomputed from each run's stored snapshot at comparison time, with no key hash stored on the
run itself, so narrowing what it reads applies uniformly to every run, past and future. And
because the key's rendered value changed, **any already-stored `BenchmarkGroupAnalysis` reads as
stale and should be re-analysed**, so its recorded comparability-key hash reflects the narrowed
definition.

This is the second time a non-semantic field inside a hashed snapshot has made a tier spuriously
unreachable — the first was `PricingSnapshot`'s `capturedAtUtc` (Sentry OVERSEER-8, § 2). When a
field is added to `BenchmarkScoringProfile` in the future, `CanonicalSignature` must be updated
with it, or the same defect recurs a third time.

**The default profile was also renamed**, from `Standard Intelligence Index (Default)` to
`Standard Intelligence Index`, by a migration data step matching that exact name (the seed itself
had always written the clean name — the suffix was a stored anomaly rather than the intended
value). The badge beside the profile heading already states that it is the default, so the suffix
said so twice. Historical runs display the *live* profile name, so they now show the clean name
too — correctly, since it is the same profile — while each run's own `ScoringProfileSnapshotJson`
keeps the old, suffixed name verbatim, as history requires. This rename was only safe to make
**after** the comparability key stopped hashing `Name`: renaming the row before this fix would
itself have ended every comparable series that used the default profile.

---

## 9.1 What the Benchmark Tells the Chat

While § 9 governs the **chat → benchmark** direction (ensuring benchmark resource limits never exceed chat defaults), this section establishes the **benchmark → chat** return path (translating benchmark empirical findings into chat quality, latency, and cost improvements).

### The Benchmark Grades the Production Chat Prompt

A foundational architectural reality in Overseer is that the benchmark does not evaluate models in a vacuum or under an artificial test prompt: **the candidate model is evaluated under the verbatim production Overseer chat system prompt**.

The candidate prompt is built from a snapshotted configuration record rather than from literals at the call site, in `BenchmarkService.cs:262-270`:
```csharp
var promptOptions = new BenchmarkCandidatePromptOptions
{
    VerboseMode = verboseMode,
    HasGameSnapshot = suiteHasBoard
};
run.CandidatePromptOptionsJson = promptOptions.ToCanonicalJson();
run.CandidatePromptSourceUsed = "ChatService.BuildSystemPrompt";

string systemPrompt = promptOptions.BuildSystemPrompt(_chatService, testedConfig.ParallelExecutionMode);
```

`BenchmarkCandidatePromptOptions.BuildSystemPrompt` (`BenchmarkCandidatePromptOptions.cs:93-107`) forwards those options to the production builder, `ChatService.cs:1395`:
```csharp
internal string BuildSystemPrompt(
    IEnumerable<string> wikiContext,
    bool spoilerFreeMode,
    bool verboseMode,
    bool isGameOn,
    bool developerMode,
    int overseerMode,
    bool hasGameSnapshot,
    bool hasMessageHistory,
    string? clientSettings,
    bool enableToolUse,
    bool enableWebSearch,
    bool allowSourceCodeReferences,
    bool enableSubAgents = false,
    ParallelExecutionMode parallelMode = ParallelExecutionMode.Enabled)
```

There are three such call sites — `BenchmarkService.cs:270`, `:497` and `:3562` — all routed through `BenchmarkCandidatePromptOptions`.
Every quality score, completeness deduction, hallucination finding, and latency measurement in a benchmark run is a direct empirical test of the exact instructions, formatting guidelines, and tool preferences delivered to real users.

### The Graded Configuration and Run Comparability

Because the prompt is parameterised, a benchmark run only measures the specific configuration passed at start time. From Harness Version 12, `BenchmarkCandidatePromptOptions` records this configuration into `BenchmarkRun.CandidatePromptOptionsJson` and prints it as the *Chat Prompt Under Test* report manifest.

Run 11 (and all prior runs through 11) answered under:
- **Mode:** Gameplay Help (`overseerMode: 0`)
- **Response Style:** Concise (`verboseMode: false` — *"Default to 2–5 sentences per response"*)
- **Tools:** Enabled; **Source code references:** Allowed
- **Web search:** Disabled; **Subagents:** Disabled
- **Spoiler-free mode:** Off; **Active game:** No; **Message history:** No
- **Pre-injected wiki context:** None

> ⚠️ **Comparability Invariant**: Configurations differ in what they measure. Two benchmark runs are strictly comparable on **Completeness**, **Conciseness**, and **Readability** only if their candidate prompt options match.

### Three Empirical Signals Flowing Back to Chat

Harness Version 12 surfaces three concrete analytical signals to guide chat system design:

1. **Tool Routing Analysis (`BenchmarkChatTransfer`)**:
   Aggregates tool calls into five functional families (Source Code, Wiki, Structured Lookup, Knowledge Base, Other) across difficulty bands.
   - *Correlations*: Computes Pearson correlation ($r$) of source tool share against model latency and quality score. A high positive correlation with time indicates tool proliferation latency penalties.
   - *Knowledge Base Under-use*: Highlights questions where the model made zero `get_knowledge_article` calls despite available documentation.
   - *Limit*: `ToolCallSummary` records aggregate tool counts, not execution traces. Whether wiki tools were attempted before source tools is not derivable.
2. **Response-Style Conflict Detection**:
   When `verboseMode: false`, the model is instructed to answer in 2–5 sentences. If Completeness is the lowest scoring dimension by $\ge 13$ points below Accuracy, the harness flags a response-style conflict. This alerts operators that low Completeness may stem from prompt obedience rather than model inability. Running the suite under `verboseMode: true` is the test that separates the two. One such pair has been run (runs 11 and 12, 2026-09-04 and 2026-09-05): Completeness did not move measurably (83.0 → 83.8), so the flag marks a gap measured under the concise style, not a cause.
3. **Knowledge Base Gaps from Refuted Claims**:
   Claims refuted by the claim verifier (`src/...` or wiki citations) are aggregated across runs and projected in the Suite Health panel. These represent verified misconceptions held by frontier models, providing authoritative candidate topics for new knowledge base articles.

### The Standing Rule: Motivation vs. Justification

> 🛑 **Prompt Modification Bar**: A benchmark finding may **motivate** a chat prompt change, but it can never **justify** one on a single run.

The prompt is the measuring instrument. Altering the prompt based on an isolated observation from a single run invalidates the baseline and risks overfitting to idiosyncratic grader or model behaviors. The standing bar before altering the production chat prompt is:
- A finding reproduced across at least **two independent benchmark runs**, OR
- A deliberate controlled run under an explicitly varied configuration (e.g. comparing `verboseMode: false` vs. `verboseMode: true`).

See the project skill `server_benchmark_to_chat_transfer` for the detailed protocol.

### What Is Measured vs. What Is Unmeasured

The benchmark today covers only a specific slice of Overseer chat capabilities:
- **Measured**: Concise gameplay questions without game context (or with static board context in Harness 8+), with the chat's pre-injected wiki context under the Production condition from harness 64.
- **Unmeasured**:
  - Conversational multi-turn context (chat history)
  - Spoiler-free mode
  - Web search tool routing (off on purpose, § 9)
  - Subagent delegation and parallel tasks

Each unmeasured configuration represents an active chat capability operating outside benchmark verification.

---

## 10. Game Snapshots & AI-Generated Questions (Harness Version 8)

Harness version 8 introduces **Game Snapshots** and **AI-Generated Questions Grounded in Live Game State**.

### Terminology

The admin UI, the API and this section say **game snapshot** / **snapshot**. A few places in the
implementation still say "board" on purpose, called out here rather than left silently inconsistent:

- **Identifiers and CSS classes** are unchanged: the snapshot badge's `badge-board` class, the Suite
  Health tab id `board-facts` (`sh-tab-board-facts` / `sh-panel-board-facts`), and method/parameter
  names such as `BoardMetadata`, `PrepareBoardText`, `boardText` and `boardName` in
  `BenchmarkSnapshotImporter` and `AdminBenchmarkController`. None of these reach an administrator.
- **The rubric-format literals `` `**BOARD FACTS**` `` and `` `**SOURCE** — board` ``** are stored
  verbatim inside every AI-generated rubric (`BenchmarkQuestion.ExpectedPoints`), required by
  `BenchmarkGenerationParser` (a generated rubric without `**BOARD FACTS**` is rejected), checked by
  `BenchmarkRubricCheckPrompt`, and parsed by `BenchmarkRubricCitationValidator` under the `**SOURCE**`
  convention. They cannot be renamed without administrators meeting both spellings side by side
  forever: every rubric already stored keeps the old heading, and rewriting stored rubrics to match
  would bump `SuiteItemRevisions` — a **Fundamental** key in `BenchmarkComparabilityKey` — for every
  question on every snapshot-bound suite, severing future runs from past ones. The Generate Questions
  dialog's Authoring Instructions hint and the Suite Health panel's Snapshot facts introduction
  (both below) explain the literal at the point an administrator meets it; this section is the third.
- **The model-facing prompts** (`BenchmarkAssessmentPrompt`, the question-generation prompt, the
  rubric-check prompt, the difficulty prompt) still say "GAME CONTEXT BOARD" and teach the model the
  two literals above. This text never reaches an administrator, and the grader prompt
  (`BenchmarkAssessmentPrompt`) is pinned by `BenchmarkAssessmentPromptTests`; changing its wording is
  a `HarnessVersion` bump with its own comparability round, not a UI terminology fix.
  `CandidateSystemPromptSha256` — the candidate system prompt actually hashed for comparability —
  does not contain the word at all. The one prompt string that *is* admin-visible,
  `BenchmarkGenerationPrompt.DefaultInstructions` (the server-side default shown in the Authoring
  Instructions textarea), does say "snapshot".

Everything else below — capture, the viewer, generation, rubric verification — uses "snapshot"
throughout, matching the UI. Renamed suite names and report/log lines apply only going forward:
existing stored suite names, run reports and job logs already written are not migrated.

### Game Snapshots
A snapshot (`BenchmarkGameSnapshot`) captures the complete, authentic text dump of a live GnollHack
game session.
- **Capture Pipeline**:
  - **Live Game Capture (`ClientRefresh`)**: Retained for the snapshots already captured this way and
    for `BenchmarkSnapshotImporter.FromClientTextAsync`, which `BenchmarkSnapshotImporterTests`
    exercises directly. The chat UI offers no live capture: there is no dedicated capture button and
    no `snapshots/capture` endpoint. A live snapshot now reaches a benchmark by being attached to the
    chat and then saved through the path below.
  - **Session Attachment Capture (`SessionAttachment`)**: Captured from an existing game snapshot
    attached to the chat session (the **Save Attached Game Snapshot** button in the chat header). This
    extracts the newest attached snapshot text directly from the session's system messages without
    requiring a 45-second round trip to the native game client.
  - **Server Upload (`ServerUpload`)**: A raw HTML game dump, sanitized by `DumpHtmlSanitizer.Sanitize`.
    `POST snapshots` creates a new `Snapshot: <name>` suite bound to it and has no UI; the suite card's
    **Upload Snapshot** (below) stores an HTML dump under this method too, attached to that suite.
  - **Text Upload (`TextUpload`)**: A `.snapshot.txt` as the Snapshot Viewer downloads it, or any
    already-flattened snapshot text, uploaded from the suite card's **Upload Snapshot**. Line endings
    are unified and the text runs through `NormalizeFlattenedText`, exactly as a text edit does, so
    re-uploading a downloaded snapshot reproduces its SHA-256.
  - **YAML Import (`YamlImport`)**: The board carried by a suite YAML's `suite.snapshot` mapping,
    attached by `POST suites/import` (see *YAML Import and Export*). Text or HTML is decided by the
    same `LooksLikeHtml` rule as an upload. An identical stored snapshot that belongs to no suite is
    reused rather than copied; one that belongs to another suite is copied, because a board has one
    owner.
- **Upload Snapshot** (suite card, `SnapshotUploadDialogComponent`): `POST suites/{id}/snapshot`
  attaches a board built from the uploaded file to **that** suite and creates no suite. The body is
  `{ name, content, contentKind, notes?, sourceGnollHackVersion?, replaceExisting }`. `contentKind`
  is `Auto` (default), `Text` or `Html`; `Auto` treats content as HTML when, after trimming, it
  starts with `<` and contains `<html`, `<body` or `<pre` (case-insensitive). Content over 4,000,000
  characters is refused; the stored text is capped at 60,000 as for every capture. A suite that
  already has a snapshot gets `409` unless `replaceExisting` is true: the dialog shows a warning
  block naming the current snapshot, and *Upload Snapshot* opens a confirmation naming the old and new
  snapshot before it sends `replaceExisting: true`. A confirmed replacement deletes the old board in
  the same save that attaches the new one. Name disambiguation runs before the old board is removed,
  so re-uploading under the old board's exact name stores `<name> (2)`. The card's button is
  `aria-disabled` while a question generation job runs on that suite, because the job re-reads the
  board by id.
- **Sanitizer Convergence**: All capture paths pass snapshot text through
  `DumpHtmlSanitizer.NormalizeFlattenedText` before persistence. This normalizes line endings
  (`\r\n` / `\r` to `\n`), strips trailing whitespace per line, strips terminal backticks/triple
  backticks, rejects empty text, computes a canonical SHA-256 digest, and enforces the 60,000
  character hard cap with an explicit truncation marker (`[SNAPSHOT TRUNCATED at 60000 characters.]`).
  `PrepareBoardText` is **idempotent**: text that is already exactly the cut plus that marker is
  left alone rather than cut and marked a second time, which is what lets a truncated snapshot
  survive an export/import or a download/re-upload with its hash intact — and therefore be matched
  at all. The editable-text path below (Immutability & Safety) runs the same normalization, so a
  round-trip of unchanged text yields the same hash.
  Boards saved from a chat session before `NormalizeFlattenedText` unified line endings went through
  a normalizer that kept CRLF, so they may still hold carriage returns and a hash that differs from
  a YAML export or a `.snapshot.txt` re-upload of the same text. For such a board the Snapshot
  Viewer's **Game Snapshot** tab shows a notice with a **Normalize line endings** button, which saves
  the stored text unchanged through `PUT snapshots/{id}/text`; the server unifies the line endings,
  re-hashes the board and rebuilds its digest. The button is unavailable while the text editor holds
  unsaved changes.
- **Provenance Tracking**: Each snapshot records `CaptureMethod`, `SourceChatSessionId`,
  `SourceGnollHackVersion`, `Notes`, `DigestText`, and `CapturedAtUtc`.
- **Digest**: `DigestText` is a **deterministic extract** of the snapshot, built by
  `BenchmarkSnapshotDigestBuilder` from the snapshot's own labelled sections — the preamble (version
  banner, dates, character line), `Status:`, `Background:`, `Current Status:`, the last few
  `Latest messages:`, `Pets:`, `Notable locations:` and `Inventory:`, each with a line cap that
  reports how many lines it dropped. The map grid, the symbol legend, the skills, spells,
  discoveries, game log, conducts and dungeon overview are deliberately omitted, and the whole
  extract is capped at **6,000 characters**. A dump carrying none of those headers falls back to its
  leading characters cut at a line boundary, so no capture path yields an empty digest.
  - **Who reads it**: the **difficulty assessor only** (`BenchmarkDifficultyPrompt`), which runs in
    batches of four questions and would otherwise carry a 60,000-character snapshot in every call.
    The prompt tells the assessor what the digest omits. Every other reader — the question
    generator, the grading assessor, the claim verifier, the rubric checker and the candidate model —
    receives the full `SanitizedText`.
  - **Editing and regeneration**: an administrator can hand-edit the digest field in **Edit Snapshot
    Metadata**, or rebuild it from the current snapshot text with **Regenerate from snapshot**
    (`POST snapshots/{id}/regenerate-digest`), which never touches the snapshot text. Saving a text
    edit through the **Editor** tab (below) always rebuilds the digest too — overwriting a hand-edited one
    — because the digest must describe the text that is actually stored.
  - **Snapshots captured before this change keep their old prefix digest** — the first 2,000
    characters of the snapshot — until an administrator regenerates or edits them. There is no
    automatic backfill.
- **Automatic Name Disambiguation**: Duplicate snapshot names are automatically disambiguated with an
  incrementing numeric counter suffix (e.g. `Name (2)`, `Name (3)`) rather than rejected with an
  error, keeping the bound question suite name synchronized with the snapshot. A snapshot-bound suite
  created from a fresh capture from now on is named `Snapshot: <name>`; suites created before this
  change keep their stored name — nothing is migrated.
- **Chat UI Controls & Gating**: Two icon buttons, both in the chat header immediately to the right
  of the rename (pen) button. One requires an attached snapshot and the other requires that there be
  none, so they can never appear together.
  - **Attach Game Snapshot**: Displayed whenever the chat runs embedded inside the GnollHack game
    client (`clientBridge.isEmbedded()`) and no snapshot is attached yet (`!hasGameSnapshot`) —
    including in a brand-new chat, where attaching creates the session. It fetches the snapshot over
    the client bridge and attaches it to the chat; it does **not** create a stored snapshot or a
    suite.
  - **Save Attached Game Snapshot**: Displayed when an active, non-ephemeral session has an attached
    snapshot (`user.isAdmin && currentSessionId && hasGameSnapshot && !isEphemeralSession`), including
    in an ordinary browser session, because it reads the snapshot text from the session's own stored
    messages. This is the only route from the chat to a benchmark snapshot; saving again creates
    another stored snapshot rather than updating the first.
  - Only **Save Attached Game Snapshot** is gated by administrator privileges (`isAdmin`);
    **Attach Game Snapshot** is available to any embedded user. Neither depends on `ShowDebugLog` or
    any build configuration flags.
- **Immutability & Safety**: No run or answer holds a foreign key to a snapshot — a run copies the
  snapshot's name, SHA-256, size and capture method by value — so deleting a snapshot
  (`DELETE snapshots/{id}`, the viewer's **Delete Snapshot**) detaches it from its suite and keeps
  every question, run and recorded snapshot fact. Snapshot text is no longer immutable after creation: an administrator can edit it directly
  through the **Game Snapshot** tab (described under Snapshot Viewer UI below), which calls
  `PUT snapshots/{id}/text`. That endpoint runs the text through the same
  `DumpHtmlSanitizer.NormalizeFlattenedText` every capture path uses, which unifies CRLF/CR line
  endings to LF, applies the
  60,000-character cap and truncation marker through `BenchmarkSnapshotImporter.PrepareBoardText`,
  and returns `400` for text that normalizes to nothing. It takes the `ExpectedSha256` the client
  loaded and returns `409` when the stored hash has since changed, so two administrators editing the
  same snapshot get a conflict message instead of a silent overwrite. A successful save rebuilds
  `Sha256`, `CharCount` and `DigestText` from the new text — **overwriting a hand-edited digest** —
  and stamps `ModifiedAtUtc`. It leaves `CaptureMethod` and the bound suite's own description
  unchanged, so the suite description's provenance text (character count, hash prefix) goes stale
  after a text edit and is not refreshed automatically. Other fields (`Name`, `SourceGnollHackVersion`,
  `Notes`, the digest text) are still edited separately, on the **Metadata** tab.

### Authoring a Suite from an Exported AI Snapshot

A suite YAML is a **complete, one-file description of a snapshot suite** (see *YAML Import and
Export*), so a whole snapshot suite can be authored offline, with Overseer not running, and
imported in one step.

**The Snapshot Suite Wizard** (`app-snapshot-suite-wizard`, `snapshot-suite-wizard.component.ts`),
a `.btn-ghost` with the `compass` glyph on the Manage Suites toolbar after *Import Suite from YAML*,
walks both routes and imports the agent's file itself.

| Route | The board is… | The agent reads / writes | The import |
|---|---|---|---|
| **A** — *Attached to a suite in Overseer* | stored on a suite that has a snapshot | the suite YAML the wizard downloads, `overseer-suite-export-<slug>.yaml` / `agent-new-questions-<slug>.yaml` | the **questions import**: adds the questions; the description changes only if the admin applies the suggested one. No server change was needed. |
| **B** — *A snapshot file from GnollHack* | an `.ai.html` or `.snapshot.txt` on disk | that file / `agent-new-suite-<slug>.yaml` | the **suite import**: creates a new suite with the snapshot attached |

The names follow one rule: `overseer-…-export` was written by Overseer, `agent-new-…` was written by
the agent and is the one to upload. The first token differs, so the two files sort apart in a folder
and stay distinguishable when a file dialog truncates the name. Nothing parses a file name on
import, so a file written under an older name still imports; only the upload step's advisory —
shown when the attached file is named like the suite download — depends on it.

Its steps are *Source* (the route, with no default, and for A a list of the suites with a
snapshot, empty ones first), *File*, *Prompt* (`app-suite-prompt-builder`, which takes the route
and path as inputs), *Upload*, *Review and confirm* (the import panel with an `ImportExpectation`,
see *YAML Import and Export*), *Assess* (**Assess Difficulty**) and, for route A only, *Describe*.
*Assess* reports the remaining unassessed count, and once the reloaded suite list shows every
question assessed it says **Done.**, marks the step with a check in the indicator and announces the
completion once through a live region; the step indicator marks step 6 and 7 by their outcome, not
by having been passed, so a skipped assessment stays visibly unfinished. *Describe* shows the file's
`suite.suggested_description` in the shared Markdown editor, opened in Split, beside the suite's
current description, and **Apply Suggested Description** writes it with `PUT suites/{id}` (the
fresh suite name is sent, as the endpoint requires one). When the file carried no suggestion, the
step says *"No suggested description was included in the YAML file"* and offers an empty editor for
the text the agent repeated in its handoff; the review step already warned about it. A disclosure above the steps holds the whole workflow
as a copyable, downloadable checklist (`suite-workflow-instructions.ts`), generic until the details
are known. Every forward button is `aria-disabled` while its step is incomplete, and pressing it
then moves focus to what is missing; Escape and Close are refused while an import is applying.
Only the difficulty assessor and the suite help open above the wizard.

**The description rules.** Both prompts carry one paragraph on how to write the description
(`descriptionAuthoringLines` in `suite-agent-prompt.ts`): route A's `suite.suggested_description`,
route B's `suite.description`. It follows `BenchmarkDescriptionPrompt.DefaultInstructions` in
`Overseer/Services/Benchmarking/BenchmarkDescriptionPrompt.cs` — 120 to 300 words, a lead paragraph
with the per-band counts, a `### Covered Domains` list, no quoted question and no answer — so an
agent-written description has the shape of one **Generate description** drafts. Route A adds that
the text replaces the description and so describes the whole suite after the import, that
`suite.description` stays unchanged, and that the handoff repeats it. The two copies cross-reference
each other in comments; no test links them. The `server_snapshot_suite_authoring` skill (§ 6a)
states the same rules.

**The path constraint.** A web page never learns where a file is on disk: a file picker gives it
a name and contents, and a download's destination is invisible. So route A downloads the suite YAML
and then asks where it was saved, route B's file picker is only a local **checker**
(`snapshot-file-check.ts`: HTML or text by the server's `LooksLikeHtml` rule, a GnollHack banner,
the 60,000-character cap as an advisory — nothing is uploaded, nothing blocks), and in both the
admin pastes the full path. Uploading the agent's *output* has no such problem.

**Persistence.** `{ v, route, suiteId, sourcePath, suiteName, counts, waitForGoAhead, step,
importedSuiteId, suggestedDescription, agentFileName }` is kept under `localStorage['overseer.snapshotSuiteWizard']`, written on every
step change and removed on **Done** and **Start over**; every access is wrapped in `try/catch`.
Opening with saved state offers **Resume** / **Start over**. The uploaded YAML is never stored, so
a resume inside the import lands on *Upload*, and a resume after a successful import on *Assess*,
or on *Describe* when that was the saved step. The last two fields are optional, so a state saved
before they existed still resumes.
A saved suite that no longer exists or no longer has a snapshot discards the state with a one-line
explanation, as does a different `v`.

The workflow, route B:

1. **In GnollHack**: game menu → **Developer** → **Export AI Snapshot** (visible with Developer
   Mode and debug log messages on). It writes `gnollhack.<name>.<…>.ai.html` — despite the
   extension, plain monospace text in an HTML wrapper — and opens the OS share sheet. Overseer is
   not involved, and the standalone export is **not** truncated, so it can exceed 60,000
   characters. A `.snapshot.txt` downloaded from the Snapshot Viewer works just as well.
2. **In the wizard**, choose the file route, optionally check the file, and paste its path.
3. **In an agent session** with the repositories on disk — Claude Code, Antigravity or similar —
   paste the prompt the wizard generates (`Mode: create a new suite`, `Snapshot file:`).
4. The agent reports its **count table**, then writes **one file**, `agent-new-suite-<slug>.yaml`,
   beside the snapshot.
5. **Back in the wizard**: upload it → the review shows the outcome, the checks, the suite, what
   happens to the snapshot and every question → tick the confirmation → **Create Suite {name}** →
   **Assess Difficulty**. Optionally Suite Health *Snapshot facts* and the citation check.

Route A is the same with the suite chosen on the first step, **Download Suite YAML** in place of
the export, a prompt with `Mode: add questions to an existing suite` and `Suite file:`, a
`agent-new-questions-<slug>.yaml` from the agent, and **Add N Questions to {suite}**. The agent
keeps the `suite` block verbatim, gives no question an `id`, and suggests a description, which the
import does not change.

**How many questions.** The board decides, not a target. The agent surveys the board's distinct
*decisions* — one candidate question each — classifies them with
`BenchmarkRubricAuthoringGuidance.BandDescription`, and caps the total at
`Benchmark:Compliance:MaxQuestionsPerSuite`. The default target is 18, the sensible range 12–24,
and the split moves toward equal thirds (6 / 6 / 6) by trimming the largest band rather than
promoting a question. Padding is never free: every question costs a candidate call plus one or two
assessor calls on every run.

**Why rubrics are grounded in the flattened text.** Suite Health's *Snapshot facts* check demands a
verbatim quote from the **stored** snapshot for every BOARD FACTS claim, and the stored snapshot is
the flattened, normalized, capped text — not the HTML the game exported. An agent that grounds in
the raw HTML writes facts the check cannot find.

**The canonical procedure is the skill**, `.agents/skills/server_snapshot_suite_authoring/SKILL.md`
(invocable as `server-snapshot-suite-authoring`). It owns the flattening steps, the count rule, the
rubric rules and the self-check; the generated prompt names it **by name, not by path** — under the
invocable name and the canonical underscore name both — and `suite-agent-prompt.spec.ts` pins
those two names, so renaming the skill must change `SKILL_NAME` and `SKILL_CANONICAL_NAME` in
`suite-agent-prompt.ts`.

### Suite Card Actions
Each bound suite's card in Manage Suites shows one primary action and a row of secondary ones: a
gold `.btn-gh` **Manage Questions** button, followed by a `.btn-ghost` outlined row — **Upload
Snapshot** (on every card; see Game Snapshots above), **Generate
Questions** (only while the suite has a bound snapshot), **Assess Difficulty**, **Suite Health**,
and, once the suite has generated questions, **Check Rubrics** and, while any question is still
unreviewed, **Verify All**. A `.btn-ghost-danger` **Delete Runs** sits at the end of the row once the
suite has recorded runs. The snapshot badge — a map-icon button naming the snapshot and its
character count, with an interest-triggered tooltip — is the entry point into the Snapshot Viewer; it
replaces the previous dedicated "View Board" row button.

### Snapshot Viewer UI
`SnapshotViewerComponent` (`Overseer/ClientApp/src/app/shared/snapshot-viewer/`) is a full-screen
dialog for reading a 60,000-character fixed-width dump, checking claims about it — the
administrator's own, the AI's in a chat, and the rubric checker's verbatim quotes — and editing it
and its metadata directly. It has three tabs: two editor pages and a page for deleting the snapshot.
The DOM-free text logic (map detection, sections, line-number formatting) lives in `reader-text.ts`
beside it.
- **Layout**: A `.gh-dialog-fullscreen` dialog whose body sits under a tab row — **Game Snapshot**,
  **Metadata** and **Delete** — built on the shared `.gh-tabs` widget with its full ARIA contract
  (`tablist` / `tab` / `tabpanel`, roving `tabindex`) and keyboard model (arrow keys wrap, Home and End
  jump). All three panels stay in the DOM and the inactive ones are `hidden`, so an edit on either
  editing tab survives switching to another, and switching never asks. The dialog body itself never
  scrolls: only the CodeMirror scrollers do, so the dialog footer stays in view. Each editor frame is
  size-contained (`contain: size`) with a minimum height, so a page's minimum height is its fixed parts
  plus that minimum, never the document's length; only a viewport shorter than that makes the panel
  scroll as a whole. The dialog opens on **Game Snapshot** every time, and closing it destroys both
  editors, so a reopened snapshot always gets fresh ones.
- **Footer**: One footer under the body, shown on the two editing tabs and absent on **Delete**,
  serves both editing tabs. On the left a single polite live region (`role="status"`) shows, in
  priority order, the last error, a success message for two seconds, or what is unsaved (*Unsaved
  changes: snapshot text*, *…: metadata*, or *…: snapshot text and metadata*). On the right,
  **Revert** and **Save Changes** act on everything unsaved on both tabs, whichever tab is showing;
  both are `aria-disabled` until something is unsaved, and while a save is in flight. The header close
  button and Escape are the ways out of the dialog.
- **Game Snapshot page**: `SnapshotTextEditorComponent` (`snapshot-text-editor.component.*`), a
  lazily-loaded **CodeMirror 6** editor. `codemirror-setup.ts` and `codemirror-map-tools.ts`, which
  only it imports, are the only modules that import `@codemirror/*`; the editor components
  `import()` the first on mount, so CodeMirror ships as its own chunk and never reaches the initial
  bundle. CodeMirror is created outside the Angular zone, so pointer tracking does not run change
  detection; only its callbacks re-enter the zone.
  - **Monospace rendering**: Snapshot text is **never rendered as Markdown**. Game dumps contain
    NetHack map symbols (`#`, `|`, `-`, `*`) that Markdown parsers mangle. The editor uses a monospace
    font stack with `font-variant-ligatures: none` (a ligating coding font would draw two map cells
    such as `--` as one glyph), a dark theme, line numbers and an active-line highlight.
  - **Toolbar**: the line count, a live `{{ length }} / 60,000 chars` counter that warns once the
    buffer exceeds the server's cap, and the loaded snapshot's SHA-256 (first 12 characters); then
    **Jump to section** (a `<select>` of the dump's labelled sections — `Map:`, `Map grid:`,
    `Inventory:` and so on — with their line numbers, which scrolls to and places the cursor at the
    chosen line), **Find** (CodeMirror's own find/replace panel, also on **Ctrl+F**, restyled to the
    `.gh-input` / `.btn-ghost` look), **Copy Text**, **Copy with line numbers** and **Download
    .snapshot.txt**. A second row lists the shortcuts — **Alt+G** go to line, **Ctrl+S** save, and
    **Ctrl+M**, which toggles Tab between indenting and moving keyboard focus out of the editor — and
    holds the two view toggles.
  - **View toggles**: *Line numbers* (default on) and *Wrap long lines (prose only)* (default off)
    reconfigure CodeMirror compartments, and are remembered in `localStorage` under
    `overseer.snapshotReader.lineNumbers` and `overseer.snapshotReader.wrap`; if storage is
    unavailable the defaults apply. Wrapping is CodeMirror's own `EditorView.lineWrapping`, so its
    height measurement knows lines wrap; the map rows and rulers carry line classes that keep them
    `white-space: pre`, because a wrapped map row misstates the map.
  - **Map tools**: Active when the text contains the `Map grid:` block `dump_map_ai()` writes (see the
    board format in `GnollHack/src/detect.c`). The map rows carry `.cm-map-row`, the two column-ruler
    lines `.cm-map-ruler` (dimmed), and the hero's cell, taken from the legend's "The hero is at
    <x,y>" sentence, is highlighted gold. `y` is read from each row's gutter, never from line order,
    so a trimmed or missing row cannot shift it. The map is re-detected at once when an edit touches
    the map block, shifted when lines are added or removed above it, and otherwise re-detected 400 ms
    after the last edit. A status bar under the editor shows `<x,y>` and the symbol of the map cell
    under the pointer, or, when the pointer is not over the map, of the cell at the caret; blank cells
    are described as unseen or rock. While a coordinate is shown, an icon button beside it copies
    `<x,y>` — the way to copy a coordinate is to click the cell, which places the caret there, and
    then that button.
  - **Copy**: *Copy Text* copies the editor buffer, unsaved edits included, since that is what is on
    screen. *Copy with line numbers* copies the lines of the selection, or every line when nothing is
    selected, as `L{n}: text` with the numbers padded so the colons align; a selection ending at the
    very start of a line does not include that line. Both announce the result in the status bar.
  - **Saving**: **Save Changes** in the footer, or **Ctrl+S** in the editor (which acts only while
    the buffer is dirty, and then saves the metadata too), saves everything unsaved on both tabs. The
    metadata is validated first — a name is required, and the digest must fit 6,000 characters — and
    when that fails nothing is sent: the Metadata tab opens with focus on the offending field and the
    footer names the problem (*Metadata: Snapshot name is required.*). Then, in this order, a dirty
    buffer is sent to `PUT snapshots/{id}/text` with the `sha256` the dialog loaded as
    `expectedSha256`, and dirty metadata to `PUT snapshots/{id}`. The order matters: the text save
    rebuilds the digest server-side, and the metadata save writes the digest the form holds, so a
    hand-edited digest overwrites the rebuilt one instead of being lost to it; with no digest edit the
    form already holds the rebuilt digest and sends it back unchanged. After a text save the editor
    stays on the tab, the server's normalized text becomes the new saved document (replacing the
    buffer, unless it was edited again while the save was in flight), and the Metadata page's SHA-256
    and digest field follow — the digest field only if it holds no unsaved edit of its own. The footer
    then shows *Saved. SHA-256 and digest updated.*, or *Saved.* when only metadata was saved. The
    two requests are not atomic, and there are three ways the save can stop part-way: a failed text
    save (a `409` when someone else changed the text, say) sends no metadata request and shows
    *Snapshot text: <message>*, leaving both edits in place; a metadata save that fails after the text
    save succeeded shows *Snapshot text saved. Metadata: <message>* — a name already taken by another
    snapshot is the usual case — and leaves the metadata edit in place, so Save Changes retries only
    that; and a failed metadata-only save shows *Metadata: <message>*.
  - **Download**: *Download .snapshot.txt* always serves the text saved on the server, through a
    same-origin link with a `download` attribute (`<name>.snapshot.txt`, the name reduced to
    `[A-Za-z0-9._-]`), so no tab opens. When the editor holds unsaved changes it first asks in a nested
    `.gh-dialog` confirmation — **Cancel**, **Download saved text**, or **Save and download**, which
    saves the buffer and downloads once the save succeeds; on a failed save nothing is downloaded and
    the footer shows the error. The link click, unlike `window.open`, is not treated as a popup when it
    runs after the save's response.
- **Metadata page**: One form. At the top, a compact provenance strip: capture
  method, size, capture time, **Modified** (once the snapshot has actually been edited, not merely
  stamped at creation), source chat, and the SHA-256 with its copy button. Below it the editable
  fields — **Snapshot Name**, **GnollHack Version**, **Notes** (an autosizing textarea capped at six
  lines) — and the **Snapshot digest** CodeMirror field, which takes the remaining height and scrolls
  internally. The digest field's **Regenerate from snapshot** button rebuilds the extract
  server-side and puts it straight into the field; it is disabled while the request is in flight and
  the snapshot text is never touched. A field that differs from the saved snapshot makes the
  metadata unsaved; the dialog footer saves and reverts it.
- **Delete page**: A *Delete snapshot* card holding a static `.alert-danger` warning (no
  `role="alert"`: it is content, not an event) — *This cannot be undone.* — and a list of what
  deleting does: the snapshot, by name, is deleted permanently; it is detached from its suite, when it
  has one; questions and runs are kept, and runs keep the snapshot facts they recorded; Generate
  Questions and Check Rubrics are unavailable for the suite until a new snapshot is uploaded. While
  either editing tab holds unsaved changes a line says they will be lost (*Unsaved changes to the
  snapshot text and metadata will be lost.*). Below it, **Delete Snapshot** (a full `.btn-gh-delete`,
  the page's only action) is `aria-disabled` while a save is in flight, so it stays discoverable. It
  opens a nested confirmation, with focus on **Cancel**, restating the consequences in one paragraph.
  A confirmed delete calls `DELETE snapshots/{id}`, emits `snapshotDeleted`, and closes the viewer
  without asking about unsaved edits; a failure keeps the confirmation open with the server's
  message. While a question generation job runs on the suite the button is replaced by that
  explanation. The page has no footer.
- **Unsaved changes**: A tab holding unsaved changes shows a small gold dot after its label, and
  *(unsaved changes)* in visually hidden text, so the state is part of the tab's accessible name and
  does not rest on colour and shape alone. Closing the dialog — the header close button or Escape —
  with unsaved changes on either tab shows an inline strip under the tab row in place of a
  `confirm()` popup, naming what is unsaved (*Discard unsaved changes to the snapshot text?*, *…to
  the metadata?*, or *…to the snapshot text and metadata?*), with **Keep editing**, which returns
  focus to the active tab's editor, and **Discard**, which closes the dialog. The footer's **Revert**
  acts at once when only the tab in view is unsaved; when it would also discard something on another
  tab, the same strip asks first (*Revert unsaved changes to the snapshot text and metadata?*), with
  **Keep editing** and **Revert**, which restores both tabs and returns focus to the active tab's
  editor. One strip serves both questions, so opening one replaces the other, and any save clears it.
  A save in flight on either tab blocks closing.
- **Truncation Notice**: If the snapshot contains the truncation marker, a prominent alert above the
  editor informs the administrator that tail sections of the dump were omitted — at capture, or at a
  later text edit that itself exceeded the cap. Leaving the marker line in place when editing keeps
  the notice showing, correctly: the tail is still missing.

#### Pointing at the Snapshot
The administrator and the AI see the same text, so what they need is a shared way to point at it. In
a rubric's `` `**BOARD FACTS**` `` section, prefer `<x,y>` coordinates — the snapshot's own notation,
which it instructs the AI to use — and verbatim quotes, the form the rubric checker already returns:
both survive a re-capture, or a text edit, of the snapshot. Line numbers depend on the exact capture
(or the last edit), so keep them for administrator-to-AI chat and notes; the AI receives the text
without numbers but can count lines, and *Copy with line numbers* produces a passage whose numbers
match the reader's.

### AI-Generated Benchmark Questions
Administrators can generate benchmark questions tailored to a specific game snapshot using any
benchmark-capable AI configuration.
- **3 Difficulty Bands**: Questions are generated in 3 separate prompts:
  - **Simple** (Default: 6 questions, authored difficulty: `Simple`)
  - **Intermediate** (Default: 6 questions, authored difficulty: `Intermediate`)
  - **Advanced** (Default: 6 questions, authored difficulty: `Advanced`)
- **Strict Grounding & Rubric Structure**: Every generated question must be unanswerable without the
  snapshot. Every generated rubric must contain:
  1. `` `**BOARD FACTS**` ``: Point-by-point factual claims verified against the snapshot text. The
     section keeps this fixed name in every stored rubric — see Terminology above.
  2. `**REQUIRED**`: Essential points an answer must make to receive credit.
  3. `**ACCEPTABLE**`: Valid variations, alternative phrasings, or equivalent actions.
  4. `**UNACCEPTABLE**`: Incorrect assertions, lethal actions, or contradictions of snapshot facts.
- **Human Review Discipline**:
  - All AI-generated questions are flagged `IsGenerated = true` and initially `IsReviewed = false`.
  - Content revisions automatically increment `ItemRevision` via `BenchmarkQuestionAssessment.Clear`,
    resetting reviewed status if `ReviewedAtRevision != ItemRevision`.
  - Unreviewed questions display warning badges in the Admin UI.
  - Benchmark reports display a prominent warning banner whenever a run includes unreviewed generated
    questions, disclosing the number of unverified items.
  - A **Verify All** button (in the suite card's action row — see Suite Card Actions above) lets an
    administrator attest that all questions have been reviewed against the game snapshot.

### AI Rubric Verification (Snapshot Facts Tab in Suite Health)
To assist human review, the Suite Health dialog provides a dedicated **Snapshot facts** tab (the tab
id `board-facts` is unchanged — see Terminology above). Its introduction explains the
`` `**BOARD FACTS**` `` literal at the point the administrator meets it: the checker verifies that
section of each question's rubric against the bound snapshot, and the section keeps its fixed name in
every stored rubric.
- **Verifiable Quote Discipline**: The checker model evaluates every factual claim in a question's
  rubric against the game snapshot. Every claim assessed as `supported` must be accompanied by a
  verbatim quote from the snapshot text.
- **Findings & Verdicts**: If any claim is `contradicted` or `not-in-board` (verdict identifiers,
  unchanged), the question verdict is flagged as `unsupported`. The findings table displays the
  rubric claim, the assessment badge, the exact **Snapshot Evidence** quote, and explanatory
  reasoning.
- **One-Click Corrections**: Administrators can jump directly from a finding card into the question
  editor to refine the rubric or verify the question.

### AI-Generated Suite Descriptions
The **Edit Benchmark Suite** dialog has a **Generate with AI** button at the end of the description
editor's label row.
It is disabled while creating a suite: a suite without an id has no questions to describe, so save it
first.
- **The dialog**: pick a benchmark-capable model (the picker remembers the last model chosen in this
  browser via `localStorage`, falling back to the run panel's assessor when that model is no longer
  benchmark-capable), optionally edit the instructions (prefilled with
  the default brief: a 120–300 word Markdown description with a lead paragraph and a
  `### Covered Domains` list), and choose whether to include the game snapshot (shown only when the
  suite has one; default on). **Generate** runs one model call and shows an indeterminate progress bar
  with an elapsed timer; **Cancel** aborts the request. The result shows the description in a
  **Preview** tab rendered as HTML, with a **Markdown** tab showing the source, and a stat
  strip: elapsed time, time to first token, prompt, cached, output and reasoning tokens, and the USD
  cost (`—` when no price card resolves, never `$0.0000`).
- **What the model sees**: the suite name, every question's text and authored difficulty band in
  order, the per-band counts, and — when included — the snapshot's full sanitized text. All of it is
  fenced as untrusted reference data. **Rubrics are never sent**, so the description cannot leak
  answer keys.
- **Nothing is saved by the server.** **Use this description** writes the text into the suite's
  description editor; it is persisted only by **Save Suite**. Closing the generation dialog with an
  unapplied result asks first, and closing the Edit Suite dialog (Cancel, header close or Escape) with
  an edited name or description asks before discarding the changes.
- **Endpoint**: `POST /api/admin/benchmark/suites/{id}/description-generation`, synchronous like
  coverage analysis, and gated by the same spend caps (429 when the compliance guard refuses).
- **Output limit**: `Benchmark:DescriptionMaxOutputTokens` in configuration, default 4096.
- **Thinking blocks**: a model that emits its reasoning as `<div class="ai-thought">` markup has
  that block removed before the fence is unwrapped, so neither the preview nor **Use this
  description** carries it. The raw response in the diagnostics keeps it.
- **Usage accounting**: each completed call writes one `SystemAiUsageLog` row with `RoleContext = 7`
  (Suite Description). A request cancelled before the provider reported usage is not recorded.
- **Diagnostics**: the collapsible diagnostics panel has a copy button, and its text carries the
  suite, generator, instructions, usage and a structured log with raw-response excerpts. The full
  prompt and raw response are included only when **Include prompt and raw response in diagnostics**
  is ticked before generating. No API key is ever included.

