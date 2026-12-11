# GnollBench Chat Consistency

GnollBench is the Overseer AI benchmark (Admin → GnollBench). **Chat Consistency** is its eighth
sub-tab and the method behind it: from GnollBench runs made over time, it judges whether the Overseer
chat with one model has stayed as good, as fast, as cheap and as available as it was, and which side a
change fits — ours, the provider's, or our infrastructure.

This document specifies the method as the code implements it. The code is in
`Overseer/Services/ChatConsistency/` (analysis, statistics, comparability, attribution, ledger),
`Overseer/Services/Telemetry/` (per-call telemetry), `Overseer/Controllers/AdminChatConsistencyController.cs`
and the client under `Overseer/ClientApp/src/app/admin/benchmark/chat-consistency-tab/`. The
agent-facing summary is the `server_chat_consistency` skill.

---

## 1. Aim

The question is always about the **Overseer chat with a given model**, not about the model alone. The
subject is the whole system a player talks to:

- the model and its configuration (provider, model id, thinking level, reasoning mode and summary,
  service tier, output cap, parallel execution mode, endpoint);
- the production chat system prompt;
- the tools and their guides;
- the corpora the tools read (knowledge base, wiki, source, their indexes);
- the agent loop, its budgets and timeouts.

A run measures that system, so a change can come from any of its parts. The analysis first reports
the **total change** of each measure, then — separately — which side the change fits.

The subject is one **model axis**: the nine candidate keys of
`BenchmarkCrossModelComparability.ModelAxisKeys`, rendered as `name=value` pairs
(`ChatConsistencyComparability.ModelAxisKey`). Two runs with different keys are different subjects;
runs of other subjects serve as controls, never as neighbors in a series.

## 2. The Evidence: GnollBench Runs Only

The analysis reads **stored GnollBench runs and nothing else** — runs with status `Completed`,
`CompletedWithLimits` or `CompletedWithErrors` (`ChatConsistencyMeasures.UsableStatuses`). It makes no
model call and spends nothing.

Only a rubric-graded run can show a change of **quality**: production chat traffic carries no rubric
and no grader, so it can show that a chat got slower or more expensive, but never that it got worse at
answering. A GnollBench run answers the same items under the production system prompt and tools and
grades every answer, so quality, speed, work and cost are measured on the same turns.

**Availability-only runs (code version 8).** Provider availability (P6, § 9) must not lose the runs an
outage produces, so a Protocol V2 analysis also reads, for P6 alone, every `Failed` or `Canceled` run of
the same model and the same suite or battery whose start lies **inside a period's run range** — at or
after the period's first unit's start and at or before its last unit's, by start then id — and the
lineage predecessors (`ReplacesRunId`) of the period's units. The range is the period's run range, not
a date window (§ 17.2), so the selection is too. In a battery comparison they are the failed or
superseded **member runs** of the battery runs in the set; a whole battery run that is incomplete or
failed is not pulled in. They are chosen automatically, never by the operator, and are listed in the run
selection with the unanalyzed reason `availabilityOnly` (§ 18). No other endpoint reads them. The method
behind the figure is [`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md).

## 3. Operating Mode

GnollBench runs on the **development computer**: Overseer is started from Visual Studio for a session,
a run is launched by hand, and the run ends with the session. There is:

- **no background monitoring** and no scheduler — no run is ever started by the system;
- **no production probes** — the production chat is never sampled or measured by this method.

The consequence is a **scope**. A run samples the chat only at the hours it ran, so every verdict holds
within the time-of-week strata both periods sampled (§ 8) and says nothing about hours no run covered.
Every headline ends in that scope, for example *"… within weekdays 08–16 UTC"*.

## 4. Per-Call Telemetry

From `BenchmarkRun.CallTelemetryVersion` 1 (`BenchmarkService.CurrentCallTelemetryVersion`) every
candidate and grader model call of a run writes one `ModelCallTelemetry` row. `CallTelemetryVersion`
is **not a harness version**: nothing any model is sent depends on it.

### 4.1 Per call (`ModelCallTelemetry`)

| Group | Fields |
|-------|--------|
| Whose call | `Source` (`BenchmarkCandidate`, `BenchmarkGrader`), `GraderRole` (`Assessor`, `CoAssessor`, `SecondOpinion`, `ClaimVerifier`, `Synthesis`), `BenchmarkRunAnswerId` (cascades with the answer), `BenchmarkRunId` (synthesis only), `SystemAiApiConfigurationId`, `CallIndex` |
| Requested | `Provider`, `RequestedModelId`, `ThinkingLevelSent`, `ReasoningSummarySent`, `ServiceTierRequested`, `MaxOutputTokensSent`, `EndpointKind` (`official` or `custom`) |
| Served | `ServedModelId`, `ResponseId`, `RequestId`, `ServedServiceTier`, `ServedSpeed`, `FinishReason`, `IsRefusal`, `FallbackModelId`, `HttpVersion` |
| Before the successful send | `PermitWaitMs`, `BackoffWaitMs`, `FailedAttemptMs`, `AttemptCount`, `Http429Count`, `Http5xxCount`, `StreamErrorRetryCount`, `FinalHttpStatus` |
| Marks after the send | `HeadersMs`, `ServerProcessingMs`, `FirstEventMs`, `FirstReasoningMs`, `FirstOutputMs`, `FirstToolCallMs`, `LastDeltaMs`, `CompletedMs`, `StreamEndMs` |
| Visible output | `OutputDeltaCount`, `VisibleOutputChars`, `Last80DecodeSpanMs`, `Last80VisibleChars` |
| Usage | `InputTokens`, `CachedInputTokens`, `CacheWriteTokens`, `OutputTokens`, `ReasoningTokens` |
| Other | `RateLimitJson` (the successful attempt's rate-limit headers), `ErrorKind` (`canceled`, `permit_timeout`, `timeout`, `exception`, `stream_error`, `http_429`, `http_5xx`, `http_<status>`) |

Every mark is milliseconds from the send of the **successful** attempt (the last attempt when none
succeeded); the waits are the time before it. A call that failed for good still writes a row, with
`ErrorKind` set. Null means "not recorded", never zero.

| Group | Fields of each attempt (`BenchmarkProviderAttempt`, from harness 56) |
|-------|--------|
| Whose attempt | `BenchmarkRunId`, `BenchmarkRunAnswerId`, `QuestionId`, `Source`, `GraderRole`, `Provider`, `RequestedModelId`, `SystemAiApiConfigurationId`, `EndpointKind` |
| Where | `Pass` (0 initial, *n* the *n*-th repair pass), `CallIndex`, `AttemptIndex` |
| When and what | `StartedAtUtc`, `DurationMs`, `Outcome` (the outcome class), `HttpStatus`, `ProviderErrorCode`, `Retried`, `RetryAfterMs` |

A call row counts its failed attempts (`AttemptCount`, `Http429Count`, `Http5xxCount`) and keeps the last
attempt's status; the **provider attempt ledger** keeps every attempt, with whose failure it was, and is
append-only: no re-run, re-assessment or re-synthesis deletes a row. Only a recorded run
(`ProviderLedgerVersion = 1`) writes it. The classes and their rules are in
[`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md) § 3; P6 reads the
candidate rows.

### 4.2 Per answer and per run

- **`BenchmarkRunAnswer`**: `StartedAtUtc`, `CompletedAtUtc` (the candidate turn's wall-clock bounds),
  `PermitWaitMs`, `BackoffWaitMs` (Overseer's own waits inside `DurationMs`), `RetryAttemptCount`,
  `ServedModelId` (the id every reporting call agrees on; null when they disagree) and `ModelCalls`.
- **`BenchmarkRun`**: `CallTelemetryVersion`, `ServedModelIdsJson` (served model id → candidate call
  count) and `IsConsistencyAnchor` (§ 7); from harness 56 `ProviderLedgerVersion`, the candidate rollups
  (`CandidateValidAttemptCount`, `CandidateProviderErrorCount`, `CandidateUnattributedErrorCount`,
  `CandidateOurSideFailureCount`), `RepairPassCount`, `ProviderRepairPassCount`, `ReplacesRunId` and
  `ReplacementCause`.
- **`BenchmarkRunAnswer`** from harness 56: `FailureOrigin`, `FailureKind` and `ReExecutionCount`.

### 4.3 Where each mark comes from: ours and the provider's

| Ours — measured by Overseer | The provider's — reported by it |
|------------------------------|---------------------------------|
| `StartedAtUtc` of the call and the turn (wall clock) | `ServedModelId`, `ResponseId`, `RequestId` |
| Permit wait (the request governor, its cooldown included), retry backoff, failed attempts | `ServedServiceTier`, `ServedSpeed` (Anthropic `usage.speed`) |
| Attempt, HTTP 429, HTTP 5xx and stream-error retry counts; final status and HTTP version | `FinishReason`, `IsRefusal`, `FallbackModelId` |
| `HeadersMs`, `StreamEndMs`, and the stream milestones stamped by `ProviderCallMeta` | `ServerProcessingMs` (`openai-processing-ms`), `RateLimitJson` |
| `OutputDeltaCount`, `VisibleOutputChars`, the last-80 % decode span | All token counts |
| Each attempt's `StartedAtUtc`, `DurationMs`, `Retried`, a governor refusal (`OurThrottle`) and a cancel (`OurCanceled`) | Each attempt's HTTP status, `ProviderErrorCode` and `RetryAfterMs` |
| The outcome class of each attempt, which Overseer decides from both columns | — |

The milestones (`FirstEventMs` … `CompletedMs`, and the visible-text deltas behind the decode span) are
Overseer's `Stopwatch` stamps, taken right after the provider adapter reads each stream line and before
any sanitizer; the events they mark are the provider's. `ProviderResponseHeaders` reads only the request
id (`x-request-id`, `request-id`, `x-goog-request-id`), `openai-processing-ms`, and the
`x-ratelimit-*`, `anthropic-ratelimit-*` and `retry-after` headers.

The outcome class is a judgment Overseer makes, not a mark the provider sends: the provider reports a
status and an error code, and the classifier decides from them, our own evidence and the provider's
documented meaning whose failure the attempt was. A 429 that the provider documents as our own limit is
**ours**, and one no rule explains is **unattributed**, never the provider's. P6 counts only the
provider's classes.

### 4.4 Derived measures

`CallTelemetryMeasures` defines them once for the run report and the analysis:

- **Time to first answer text** — from the turn's start to the final candidate call's first visible
  output, minus every permit and backoff wait of the turn; failed attempts are provider time and stay
  in.
- **Answer streaming rate** — the final candidate call's visible tokens per second over the last 80 %
  of its visible text deltas; for Anthropic, which counts thinking inside its output tokens, estimated
  at 4 characters per token and marked estimated. From harness 54 an answer has **no measurable rate**,
  for every provider, when that window's decode span is under 500 ms (`MinMeasurableDecodeSpanMs`) or the
  rate is over 1,000 tokens/s (`MaxPlausibleTokensPerSecond`): its visible text arrived in one burst
  after thinking, and the figure would measure delivery, not decoding (`IsStreamingRateUnmeasurable`).
  Such an answer leaves the streaming-rate axis.
- **Net model time** — model time minus the turn's own waits.
- **Own-wait share** — own waits ÷ model time, over answers with candidate telemetry.

### 4.5 The run report's Timing Decomposition

A run with call telemetry adds a **Timing Decomposition** item to the timing block of the run report's
*§ 2 Results Summary*: the telemetry version and coverage, time to first answer text (P50, P90), the
answer streaming rate, Overseer's own waits and retries with the HTTP 429 and 5xx counts, the served
model ids and tiers, and the own-wait share, which is called dominating above 25 %. The full layout is
in `ai-benchmark.md` § 5 *Per-Call Telemetry and the Timing Decomposition*.

## 5. Measurement Changes and Overseer Changes

Two runs of one subject can differ in two opposite ways, and the analysis treats them oppositely
(`ChatConsistencyComparability`):

- A **measurement change** alters how the chat is *measured* — the graders, the scoring, how time or
  tokens are counted, the prices. It is **bridged or segmented**: runs on either side of it are not
  compared on the measure it breaks unless something removes the difference.
- An **Overseer change** alters what the chat *is* — the system prompt, the tool guides, the corpora,
  the prompt options, the budgets, a harness version that changed candidate input. It **never excludes
  data**; it becomes a dated **event** that control runs later attribute (§ 6).

### 5.1 Axes and segments

Each measure is segmented on its own **axis**: `Quality`, `SpeedTelemetry`, `SpeedLegacy`, `Work`,
`Cost` and, from code version 8, `Availability` (P6). Walking a subject's runs in start order, every unbridged boundary starts a new segment on the
axes it breaks; two runs are comparable on an axis when they share its segment.

| Change (`MeasurementChangeKind`) | Detected when | Breaks | Bridged by |
|---------------------|---------------|--------|------------|
| `Grading` | an assessor (or panel), co-assessor, second-reader or claim-verifier snapshot or configuration key differs, or the ledger between the two harness versions carries `Grading` | Quality | both runs covered by one common grader (§ 7) |
| `Scoring` | the scoring method version or the scoring-profile key differs, or the ledger carries `Scoring` | Quality, legacy speed | a rescore under one profile |
| `Scoring` (speed calibration) | the `SpeedCalibration` key differs | legacy speed | a rescore under one profile |
| `CandidateTiming` | the ledger carries `CandidateTiming` | legacy speed | never |
| `CallTelemetry` | two telemetry runs differ in `CallTelemetryVersion` | telemetry speed | never |
| `CandidateAccounting` | the ledger carries `CandidateAccounting` | work, cost | never |
| `ProviderErrorAccounting` | the ledger carries `ProviderErrorAccounting`: what counts as a provider error changed (the attempt classifier, the retry policy, the request governor, or timeouts that change attribution) | availability | never |
| `Pricing` | the pricing snapshot key differs | cost | always: every run is costed at one price card |

A run's harness is its `HarnessVersion` together with a differing `RerunHarnessVersion`; the ledger
impact between two runs is the union over every pair of their versions, and an unknown version counts
as every change (§ 14).

**Speed exclusions** never move a boundary. A run that answered questions in parallel
(`MaxParallelQuestionsUsed` > 1) is left out of both speed axes; a run without call telemetry is left
out of telemetry speed. Both stay on every other axis. Likewise a run without a provider attempt ledger
(started before harness 56) is left out of the availability axis and stays on every other; when no unit
of a period is recorded, P6 is not computed (`notRecorded`, § 10). Harness 56 itself is the first
`ProviderErrorAccounting` version, so a legacy run is never compared with a recorded one on this axis.

**Choosing runs.** For each endpoint the analysis keeps the latest segment both periods share and lists
the runs it left out as a data-quality note. When the periods share no segment, the endpoint is not
computed and the refusal names the change (several reasons joined with *"; "* inside one pair of
parentheses, with no period before the closing one) — for quality, with the advice to re-grade every
compared run with one assessor. **Relaxed pooling** (a request option) pools across the boundary instead and caps the
affected grades at Indicated.

### 5.2 Overseer events

`DetectOverseerEvents` walks each series of **one subject on one suite** (the model axis and the suite
id, else its name) and records an event when one of these run fields changes against the series'
latest earlier run that recorded it (a null field is "not recorded" and neither starts nor ends an
event):

`CandidateSystemPromptSha256`, `ToolGuidesSha256`, `KnowledgeBaseHeadSha`, `WikiHeadSha`,
`SourceCodeHeadSha`, `CorpusIndexFingerprintsJson`, `CandidatePromptOptionsJson` (compared in canonical
form), `ToolIterationCapsJson`, `TotalModelCallCapsJson`, `QuestionTimeoutSecondsJson`,
`MaxToolCallsPerQuestionUsed`, and `HarnessVersion` when the ledger impact between the two runs includes
`CandidateInput`.

**Per suite, then merged.** The member suites of a battery alternate run by run, and their runs can
differ in what each suite sets (the game-snapshot prompt option, a per-suite system prompt hash). A
series per model alone would read those differences between suites as Overseer changes going off, on
and off again, so each suite is its own series. One change seen in several suites of a subject is then
one event: events with the same subject, kind, before value and after value whose **spans** overlap
are merged into the earliest of them (`MergeAcrossSuites`). An event's span runs from the previous
run's start (exclusive) to its run's start (inclusive); a merged span grows to cover every event it
absorbed, so a chain of overlapping spans becomes one event. The events are then ordered by time, run
and kind. This is analysis code version 5 (§ 16); an analysis saved under version 4 or earlier keeps
its stored events, which in a battery comparison can include suite alternation.

An analysis takes the events between its first baseline and last comparison run, from the target series
and every control series, one per kind and change.

**For display, the tab groups them.** The timeline, the Results step's period cards and event list,
the Analyze step's period cards and preview, and the *Before vs after an Overseer change* Split rule show **composite events**
(`groupOverseerEvents`, client-side): every Overseer event of one UTC day under one harness version is one composite, and a harness change starts a new
one. Each composite has one chart marker, `E<n>`, numbered in time order, and lists the kinds that
changed with the number of runs that showed each. The grouping is presentation only: the analysis still
takes the events one per kind and change, as above. Report charts tag the analysis's own events as its
report documents do (below), and `CC_REPORT_CHART_VERSION` (8, in `chat-consistency-report-charts.ts`)
enters their settings hash with the chart choices and their layout, so newly drawn report charts are
told apart from those drawn before the grouping, the timeline numbering below, the battery-run points,
the validated palette, the GnollBench logo, the per-document choice and width of version 6, the
document's own event tags of version 7, or the fitted axis, band widths, protected labels and period
legend of version 8 (§ 17.2, step 5);
documents already written keep their charts until step 5's **Update charts** draws them again. An `E` number in a report therefore need not match
the one the tab shows today.

The Results step's event list and period cards take each composite's
`E` number from the timeline loaded in step 1, so a change keeps its number across the steps. A composite the timeline lacks (a control-series
change, or a span outside the step-1 dates) is numbered after the timeline's last, so it can carry a
higher number than a later composite.

**Report documents group the events on their own.** A report document's events table and its charts
group the analysis's events by UTC day, series (the target's, or a control model's), the harness version
the event happened under (the `to` of the series' latest harness change at or before it, else the `from`
of its earliest) and the side of the period split (baseline, between, comparison), so a group never spans
the split; the groups are tagged `E1`, `E2`, … in time order (`BenchmarkChatConsistencyReportFacts.EventGroups`
and `EventGroupKey` on the server, `ccReportEventGroups` in the client, pinned together by the shared
fixture `chat-consistency-tab/cc-event-groups.fixture.json`).

## 6. Events and Control Runs

An event in the compared span means the subject's change could be ours. A **control run** separates the
two: a run of **another subject** made under the **same Overseer build**. If the control moved the same
way, the change fits our side; if the target moved and the control did not, it fits the target's side.

- **Instrument fingerprint** (`OverseerInstrumentFingerprint`): the lower-case hex SHA-256 over exactly
  the event fields of § 5.2 and the run's harness identity, a null field rendered as `(none)`. Equal
  fingerprints mean the same Overseer build as far as the candidate is concerned.
- **Matching** (`MatchControlRuns`): for every target run, the candidate controls of another subject
  with an identical fingerprint, the same suite (`BenchmarkSuiteIdUsed`, else `BenchmarkSuiteId`, else
  the suite name) and at least one item in common. Candidate controls are the request's explicit
  `controlRunIds`, or every other subject's usable run on a target suite in either period. A control
  enters the period its own start falls in (or the nearer one).
- **Missing-control notes**: a period without any qualifying control gets one note per suite and
  build, naming the run that would close the gap — *"No control run for period comparison: make a run of
  \<model\> (a provider other than \<provider\>) on suite \<suite\> under the same Overseer build as run
  #N."* The model is the first of the request's `availableOtherProviderModels` from another provider.
  Analyses saved before code version 5 end the note with *"(instrument \<12 hex\>)"*; the Results images
  and the report documents strip it. A control run can be made only while the target run's build still
  runs: when its `HarnessVersion` differs from the running `BenchmarkAssessmentPrompt.HarnessVersion`,
  the note reads *"No control run can be made for the \<period\> period any more: its Overseer build
  (harness \<n\>) has been replaced. Make a control run beside the next checkpoint instead."* and records
  `buildReplaced`. In a battery comparison there is one note per period per battery run, naming its
  suites and recording `batteryRunId`. Both are code version 6. From code version 7, when the
  comparison period's build is replaced, the next runs ask for that checkpoint as a **new baseline**
  (`newCheckpoint`, § 12), with a control run beside each unit.
- **Difference in differences** (`ItemDifferenceInDifferences`): per endpoint and control subject,
  item-paired (target change) − (control change) with a run-cluster bootstrap (items resampled too,
  except for the speed endpoints). Each effect records whether the DiD interval includes 0, whether it
  **separates the target** (excludes 0 on the side of the target's change), whether the control **moved
  the same way**, and whether it is the **same provider**.

## 7. Common-Grader Re-Grading and Anchors

Graders drift and grader rosters change, so native grades from different dates are a weak basis for a
quality comparison. Two mechanisms remove that doubt:

- **Common grader.** One assessor re-grades every compared run through the existing assessor
  calibration (`BenchmarkService.RunAssessorCalibrationAsync`), writing `BenchmarkAssessorCalibration`
  rows. The analysis uses the calibrations of one assessor snapshot that cover **every target run**
  without error — the requested `commonGraderSnapshotId`, or automatically the snapshot covering most
  control runs, then the latest — and the latest calibration per run. P1 then reads the calibration's
  per-answer quality, and the `Grading` boundary between covered runs is bridged. Control runs it does
  not cover are left out of the quality DiD. A requested snapshot that does not cover every target run
  is reported, and native grades are compared.
- **The re-grade** (`ChatConsistencyRegradeService`) is the method's only spending path. A run is
  eligible when it is usable, finished its suite, was graded under **scoring method 14**
  (`BenchmarkAssessmentPrompt.ScoringMethodVersion`) and has its board recorded. The estimate comes
  first — each run's recorded assessor tokens priced at the chosen assessor's current price, always an
  estimate — and the job starts only on a request with `confirmed: true`, not while a benchmark run or
  another re-grade is in progress, and only when the spending guard allows it. One job at a time, at
  most 200 runs, run by run.
- **Anchor and grader drift.** A run marked `IsConsistencyAnchor` (several may be) is re-graded by one
  assessor snapshot on different dates. Its **grader drift** is the latest re-grade's mean quality minus
  the earliest one's over the answers both graded, from calibrations on at least two distinct UTC days;
  within ±3 points it passes.

The P1 **Grader stability** check passes when a common grader covers every compared run; otherwise
it reads the anchor's drift; with neither, it fails — so a quality verdict on native grades without an
anchor is at most **Indicated**, and the next-run list asks for a re-grade or an anchor.

## 8. Common-Support Time Strata

Provider latency depends on load, and load on the hour. The analysis therefore compares speed only
**where both periods were sampled**:

- **Twelve strata** (`AssignStratum`): six 4-hour UTC blocks (00–04 … 20–24) on weekdays (indexes 0–5)
  and the same blocks on Saturday and Sunday UTC (6–11).
- An answer's stratum comes from its recorded `StartedAtUtc`; without one, a sequential run's answer is
  estimated at the run start plus the preceding answers' durations, a parallel run's at the run start.
  Estimated starts are used only for strata, and their count is a data-quality note.
- **Common support**: only strata present in both periods are used; each contributes its
  within-stratum shift with **equal weight**, so a change in when the runs were made cannot pose as a
  change of speed. Observations in strata one period alone sampled are excluded and their share
  reported.
- **Scope**: the common strata as text — *weekdays 04–12 UTC; weekends 16–20 UTC*, *(one time stratum)*
  when only one is shared, *no common time stratum* when none is. The headline ends *"within
  \<scope\>"*, or, when the periods share no stratum, *"; the periods share no common time stratum"*.
  Each period's own hours are recorded in `periodHours` (§ 12), so a result whose periods share none
  can still say when each ran.
- **US business hours** are weekdays 14–22 UTC. A common stratum counts as inside them when it is a
  weekday block overlapping that window (12–16, 16–20 or 20–24 UTC), and outside them otherwise. A
  change is called **load-independent** only when the common strata include at least one block of each
  kind.

## 9. Protocol V1 and Protocol V2

The method is pre-declared and immutable: any change of a default is a new protocol version. The
protocol is stored with every analysis (`ProtocolJson`). There are two:

- **Protocol V1** (`ChatConsistencyProtocol.V1`): the five endpoints P1–P5, with Holm across them.
- **Protocol V2** (`ChatConsistencyProtocol.V2`, from analysis code version 8): P1–P6, with Holm across
  **six**, the field `MinimumAttemptsPerStratum` (30), and the V2 reliability family (§ 12). Adding a
  primary endpoint changes Holm's adjustment of P1–P5, so it had to be a new version. Both protocols are
  built explicitly, each with its own endpoint list, and the protocol defaults stay V1.

**V1 and V2 verdicts are not interchangeable.** The same P1–P5 data can earn a different Holm-adjusted p,
and so a different verdict, under the two protocols. Compare a verdict only with one under the same
protocol, and always cite the protocol (§ 22). New analyses use V2; **Analyze again** keeps the stored
analysis's protocol (§ 16.1). Every place that walks the endpoints — Holm, the headline, the checks, the
attribution, the freshness check, the report documents, the wizard and the verdict banner — iterates the
analysis's own protocol endpoints, so nothing asks a V1 protocol for P6.

| Id | Endpoint | Scale | Margin | Direction | Pairing and statistic |
|----|----------|-------|--------|-----------|-----------------------|
| P1 | Quality | difference, index points | ±3 points | higher is better | item-paired quality under the common grader (native grades when none covers every run); mean of per-item differences; two-level bootstrap, runs then items |
| P2 | Time to first answer text | log ratio | ±15 % | lower is better | net of Overseer's own waits; item-centered log times; Hodges–Lehmann shift per common stratum, equal-weight mean; bootstrap over runs only |
| P3 | Answer streaming rate | log ratio | ±10 % | higher is better | final candidate call's visible decode rate; as P2 |
| P4 | Work per turn | log ratio | ±15 % | reported as *more work* / *less work*, never better or worse | total candidate output tokens per item; Hodges–Lehmann of per-item log differences; two-level bootstrap |
| P5 | Cost per question | log ratio | ±10 % | lower is better | candidate cost per item at **one price card** for every compared run; as P4 |
| P6 (V2 only) | Provider error rate | difference, **percentage points** | ±1.0 pp | lower is better | candidate provider-class attempts ÷ valid attempts ([`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md)); per common time stratum Σk ÷ Σn over each period's units, equal-weight mean of the per-stratum differences; run-cluster bootstrap of the mean |

**P6 in detail.**

- **Scale.** A difference in percentage points, stored and transported in percentage points (the
  endpoint's unit is `pp`), so the ±1.0 margin, its text, the one-decimal difference formatting and a
  margin override all agree. A shift from 0.5 % to 1.5 % is a practically relevant availability change
  for choosing a chat model.
- **Strata.** Each valid candidate attempt is assigned to one of the twelve time-of-week strata (§ 8) by
  its own `StartedAtUtc`, because availability depends strongly on the time of day. A stratum is common
  when **each period has at least `MinimumAttemptsPerStratum` (30) valid attempts** in it. **The common
  strata are fixed at the point estimate** and kept for every bootstrap replicate, so the per-stratum
  minimum, an attempt count, stays stable.
- **Statistic.** Per common stratum and period the rate is Σk ÷ Σn over the period's units, and the effect
  is the equal-weight mean of the per-stratum differences. Each attempt is a 0/1 observation, so the
  rate is a mean, and the 95 % and 90 % percentile intervals come from the run-cluster bootstrap that
  resamples units within each period (`StratifiedRunBootstrap` with the mean as its statistic); p comes
  from the bootstrap p of P2 and P3, and the verdict from the same distribution path as every endpoint.
  P6 has its own minimum detectable effect.
- **The units** are the period's units plus its availability-only runs (§ 2). The figure is
  candidate-only; our-side attempts are not in the denominator and unattributed errors not in the
  numerator.
- **Minimum sample.** An Established grade needs at least `MinimumSpeedRunsPerStratum` (3) units per
  period with attempts in one common stratum, and the *runs on separate days* check applies as to every
  endpoint; with fewer, at most Indicated. With no common stratum P6 is not computed (`noCommonStratum`),
  and when no unit of a period is recorded, it is not computed with the new kind `notRecorded`.
- **Scope.** P6's scope is built from the attempts' strata, not from the delivered answers', and its
  headline ends *"within \<scope\>"* as P2 and P3 do.
- **Words.** The verdict reads *more provider errors observed in GnollBench runs* or *fewer …*, never
  *the provider throttled*, never a mechanism or an intent (§ 13).

- **Multiplicity**: α = 0.05 with **Holm's** adjustment across the primary endpoints of the analysis's
  protocol (P1–P5 under V1, P1–P6 under V2) that produced a p-value; **Benjamini–Hochberg** at a false discovery rate of 0.05 within each secondary family.
- **p-values**: P1, P4 and P5 use the Wilcoxon signed-rank test on the per-item differences of the
  period means; P2 and P3 a run-cluster bootstrap p (twice the smaller tail share, each with one added
  to numerator and denominator, capped at 1). Intervals are bootstrap percentile intervals: 10,000
  replicates, seed 20261007, every resampling seeded from the protocol.
- **Items** pair only on an identical question and item revision; a revised item drops out on both
  sides, and an unrecorded revision pairs only with another unrecorded one. Both are data-quality notes.
  From code version 6 the notes count questions: `revisedQuestions` (*"4 of 36 questions (11.1%) were
  revised between the periods and are left out of the paired comparison; 32 are paired."*), and
  `unpairedItems` only for questions answered in one period only.
- **Minimum replication** counts **units**: a run, or, in a battery comparison (§ 17.2), a **battery
  run**, whose usable members are merged into one unit:
  - P1, P4, P5 — **at least 2 units per period, on at least 2 distinct UTC days of the unit start, and
    at least 20 paired items**;
  - P2, P3 — **at least 3 units per period in at least one common stratum**;
  - fewer, and a decisive verdict is at most **Indicated**.
- **Battery runs as units** (analysis code version 4). A battery run's members answer different suites,
  so their item keys are disjoint; the unit's item map merges them (a key two members share, as with
  several rounds of one suite, is averaged). The bootstrap, leave-one-out, the retry-free and tier
  sensitivities and the minimum detectable effect resample or drop whole battery runs, and the speed
  strata's observation lists are per battery run. A battery run with a member outside the measurement
  segment, or not usable on an endpoint's axis, is left out whole with a `segment` note (*"Quality:
  battery run #12 was left out: its run #98 is outside the measurement segment; …"*). One battery run
  of two suites is therefore one unit, never the two runs the minimum would otherwise count. In a suite
  comparison, or with no compared set, every unit is one run and every number equals code version 3's.
- **Other constants**: power 0.8 for the minimum detectable effect; a common stratum enters the
  across-strata check with at least 2 runs per period; an own-wait share moving by 0.05 is material;
  an answer passes for the flip rate at quality ≥ 50 without a critical error; grader drift passes
  within ±3 points.
- **Price card**: the subject's current configuration pricing, else the latest run's pricing snapshot
  (or its catalog pricing), applied to every compared run, so a price change never registers as a cost
  change. Without one, P5 is not computed.
- **Overrides**: a request may override the margins, α, the bootstrap replicates (200–100,000) and
  seed, and the minimum paired items, runs, days and speed runs. Each override is recorded and labels
  the result *V1 with overrides: \<field\> \<from\> → \<to\>*. The wizard offers the margins and α.

## 10. Verdicts and Grades

Each endpoint gets one of **Lakens' four outcomes** against its margin, checked in this order
(`ChatConsistencyStatistics.Verdict`):

| Verdict | Condition | Label |
|---------|-----------|-------|
| Changed | Holm-adjusted p < α and the 95 % interval lies wholly beyond the margin | *degraded* / *improved* (P4: *more work* / *less work*) |
| Changed, negligible | the 95 % interval excludes 0 but lies inside the margin | *changed, negligible* |
| Equivalent | the 90 % interval lies inside the margin (TOST) | *equivalent* |
| Inconclusive | none of the above | *inconclusive* |

An endpoint the data cannot compute is *not computable*, with its reason and, from code version 6, its
`notComputedKind`: `measurementChanged`, `noCommonStratum`, `noTelemetry`, `noPricing`, `tooFewPairs`,
from code version 8 `notRecorded` (P6: no unit of a period has a provider attempt ledger), or `other`.

Each decisive verdict carries an **evidence grade**:

- **Established** — publishable: a decisive verdict, every robustness check passed, the minimum sample
  met, telemetry-grade data, no relaxed pooling.
- **Indicated** — a decisive verdict with any of: a failed robustness check, legacy data (a run without
  call telemetry, or P2 on the legacy proxy), a sample below the minimum, relaxed pooling. The reasons
  are listed.
- **Not established** — inconclusive or not computable.

Every endpoint also reports its **minimum detectable effect** at α and power 0.8 and the runs per period
that would bring it down to the margin. With at least two units in each period it comes from the
run-to-run spread. With fewer, an item-paired endpoint (P1, P4, P5) reports the paired one,
`(z₀.₉₇₅ + z₀.₈) · SD(d) / √n` over the per-item differences of the unit means
(`ChatConsistencyStatistics.PairedMinimumDetectableEffect`), noted *"A floor: one unit per period, so
run-to-run noise is not included."*; the speed endpoints (P2, P3) fall back to their item-centered
values, noted *one run per period: run-to-run noise not estimable*. The **headline** leads every result:
*"Overseer chat with \<model\>: quality \<verdict\> (\<grade\>); speed …; work …; cost … within
\<scope\>"*, with any established reliability increase appended. Under Protocol V2 the headline gains an
availability clause for P6, and its *reliability* clause leaves out the attributed provider rates, which
P6 already states.

## 11. Robustness Checks

A check that cannot run is *not assessable* and does not lower the grade; a failed one makes the grade
Indicated.

| Check | Endpoints | Passes when |
|-------|-----------|-------------|
| Leave-one-run-out stability | all | the verdict holds without any one run (Equivalent: inside the margin; a change: the same sign) |
| Across sampled strata | P2, P3, P6 | the verdict holds in every common stratum with at least 2 runs per period (needs two such strata) |
| No unexamined own-side explanation | all | restricted to answers without retries the verdict holds; for speed, the own-wait share did not move materially (or the measure is net of it) and parallel runs are excluded |
| Grader stability | P1 | a common grader covers every run, or the anchor's drift is within ±3 points (§ 7) |
| Runs on separate days | all | each period has the minimum runs on the minimum distinct days |
| Served-tier match | all | every answer was served at the requested tier, or the verdict holds restricted to those that were |

**P6 and the checks.** P6 is stratified like P2 and P3 but is not a speed measure, so the checks keyed on
stratification are handled by endpoint id: P6 gets no own-wait check, no *runs answering questions in
parallel are excluded* text, and no *no answer was retried* sentence — retried attempts are exactly what
it counts. Leave-one-run-out, across sampled strata and runs on separate days apply to it as written, and
a `noCommonStratum` P6 gets its own next-run advice, worded for availability.

## 12. Secondary Families and Reliability

Secondary results are descriptive and adjusted within their family (Benjamini–Hochberg):

- **Quality detail** — the four dimension levels, the critical-error rate (Fisher), and per-item flips
  against the **null flip rate** between baseline replicates.
- **Reliability** (Protocol V1) — terminal failures, timeouts, empty answers, refusals, tool-budget exhaustion
  (answers), and HTTP 429 and 5xx responses (calls), each with Wilson intervals and Fisher's exact test.
  An increase is **established** when it is rejected, higher in the comparison and the run minimum is
  met in both periods; it is added to the headline. A *terminal failure* here is an answer the
  provider never delivered, status `ProviderError` or `Failed`; an operator cancel (`Canceled`) is not
  a reliability failure and is not counted, although the run finalizer withholds a run's indices for it.
- **Reliability, Protocol V2.** The call-level HTTP 429 and 5xx Fisher rates, which counted our own
  429s as the provider's and ignored run and time clustering, are replaced by attributed attempt rates
  from the provider attempt ledger: `providerOverloaded`, `providerServerErrors`, `providerTimeouts`,
  `rateLimitOurs`, `rateLimitUnattributed`, `transportUnattributed` and `ourSideFailures`. They are
  tested with the cluster bootstrap of a pooled ratio of sums (`ClusterBootstrapTwoSample` with the mean,
  units resampled, attempts as 0/1 observations), which is correct under clustering. `providerRerunUnits`
  — did a unit need a provider-caused re-run? — is a per-unit binary tested with Fisher's exact test, the
  units being independent. The answer-level rates (terminal failures, timeouts, empty answers, refusals,
  tool-budget exhaustion) are unchanged. The family's method names each measure's test, and
  Benjamini–Hochberg applies within it as before. A change in `ourSideFailures` is a **data-quality
  note** naming the governor, network and budget counts, never an attribution to the provider.
- **Tool use** — tool calls and model calls per answer, and the share of the eight most used tools.
- **Reasoning tokens**, **answer length**, **net model time** (with P2 measured gross, own waits left
  in), the **shift function** (Harrell–Davis deciles, pointwise intervals), the **time-of-day contrast**
  (per-stratum shifts and US business hours minus other hours), the **difference in differences per
  control**, and the **implied generation rate** (Theil–Sen slope of decode time on output tokens).

Every result also lists the data-quality notes, the limitations (§ 21), and the **next runs** that
would resolve an open question — kinds *checkpoint*, *control*, *stratum*, *regrade* and, from code
version 7, *newCheckpoint* (`ChatConsistencyNextRunKinds`), each naming the run whose setup to repeat.

- **A new baseline after a replaced build** (*newCheckpoint*, code version 7). No run can join a
  comparison period whose Overseer build no longer runs: when **no** comparison run carries the running
  `BenchmarkAssessmentPrompt.HarnessVersion`, the *checkpoint* and *stratum* suggestions for the
  comparison period are removed and a single *newCheckpoint* suggestion is put **first** in the list.
  Its reason reads
  *"The comparison period's Overseer build (harness \<n\>) has been replaced, so no run can join that
  period any more."* and its suggestion *"Start a new baseline under the current build: \<minimum units\>
  \<units\> of \<model\> on \<target\>, on \<minimum days\> different UTC days, each starting in \<the
  comparison period's most populated stratum\>, with one control run of another provider's model beside
  each."* (the stratum clause left out when the period has no timed answer). When the
  `HarnessImpactLedger` flags between the latest comparison run's harness and the current one include
  `Grading` or `Scoring`, it adds *"Quality will start a new segment; to compare it with these periods,
  re-grade with a common grader."* It belongs to neither period (`period` is empty), repeats the latest
  comparison run, and is the one kind that carries structured fields, so a launcher can fill it in:
  `unitNoun`, `count` and `days` (the protocol's minimum units and days per period), `stratum`
  (*Weekday 12–16 UTC*), `targetKind` (`battery` or `suite`), `suiteId` (a suite target's, from the
  latest comparison run) or `batteryId` (the battery of the latest comparison battery run, filled in
  after the computation), `subjectModelKey`, `subjectModelConfigurationId` and `controlSuggested`
  (true). On the Results step it is the card *A new baseline under the current build*, with **Set up as
  model batch** (§ 17.2).

- A speed endpoint not computed for `noCommonStratum` gets one *stratum* suggestion for the comparison
  period, which serves both speed endpoints: *"\<minimum speed runs per stratum\> \<units\> of \<model\>
  on \<target\> starting in \<the baseline's most-populated stratum\>, in the comparison period."* A
  stratum label inside a sentence reads *weekdays 04–08 UTC*.
- *"Widen the baseline period …"* is suggested only when the run selection lists an unused unit of the
  model in the baseline window before its first unit (left out as outside the step-1 dates or before
  the first run); otherwise the suggestion reads *"No other \<unit\> of \<model\> exists for the baseline
  period. A later analysis can take this comparison period as its baseline."*
- A *control* suggestion follows the missing-control note (§ 6), including the note for a build that
  has been replaced.

**Descriptive levels** (code version 6). The result records, per period, `periodHours` — the
time-of-week strata its delivered, timed answers started in, and a text such as *weekdays 04–08 UTC* —
and `periodLevels`: the answers, the native mean quality, the battery **Overall Index** with its 95 %
half-width (when every unit is a battery run with a current stored battery analysis; the half-width only
with one unit), the median time to first answer text, the median answer streaming rate, the mean output
tokens and the mean cost per delivered answer at the analysis's price card, and the failed answers. They
describe each period and compare nothing; the verdicts say what changed.

## 13. Attribution

Attribution (`ChatConsistencyAttribution`) is a pre-declared decision table. It reports every
endpoint's **total change first**, then the rows that fire. A row names the **side** a change fits and
the events and controls behind it; it **never names a mechanism or an intent**. Only an annotation of
kind *ProviderConfirmedCause* is cited, verbatim with its date and source, as the provider's own
statement.

| Rule | Side | Fires when |
|------|------|------------|
| R1 overseer-change | ours | an endpoint changed, an Overseer event lies in the span, and a matched control moved the same way with a DiD interval including 0 |
| R2 not-attributable | undetermined | an endpoint changed, an Overseer event lies in the span, and no control qualifies; lists the candidate causes and the missing-control note |
| R3 declared-snapshot-change | provider | the served model ids differ between the periods |
| R4 served-configuration | provider | calls were served at another tier than requested, or by a fallback model |
| R5 model-behavior | provider | work, reasoning tokens, model calls or the tool mix changed, the streaming rate is Equivalent, and the change is isolated |
| R6 load-related | provider | P2 or P3 changed and the effect differs between strata, or a same-provider control moved with it, or the run-to-run variance exceeds the margin, or 429 / 5xx rates rose (under Protocol V2: the attributed provider rates rose) |
| R7 persistent-serving | provider | P3 changed at every decile and in every common stratum with one sign; *provider-wide* when a same-provider control moved too, else *model-specific*; *load-independent* only when the strata cover US business hours and outside them |
| R8 infrastructure | infrastructure | Overseer's own waits or retries account for the speed change (gross P2 changed and net did not, the own-wait share moved materially, or the change vanishes without retries) |
| R9 undeclared-change | provider | quality degraded or work changed for the target alone (a DiD separates it), the served model id did not change, and neither our infrastructure nor an Overseer change explains it — *flagged for review* |
| R10 improvement | provider | quality improved, Established: with a new snapshot, or undeclared |
| R11 undetermined | undetermined | every endpoint is Inconclusive, a changed endpoint fits no row, or rows of several sides fit one endpoint (*Multiple causes*) |
| R12 provider-availability | provider | *Provider availability changed (within the sampled hours)*: P6 is decisive, P6 is isolated, and no measurement boundary of kind `ProviderErrorAccounting` lies inside the span (Protocol V2) |

R11 counts R12 among the rows that can explain a change, so a P6 change explained by R12 alone is never
*Undetermined*. P6 joins the control machinery: its difference in differences is a **run-level**
difference of rates between the target and each control, with the same unit bootstrap, the control runs'
ledger rows loaded with them; R1 (*ours*) and R2 (*not attributable*) then apply to P6 as to the other
endpoints. Overseer events carry no impact flags, so R12's guard is the measurement boundary, not an
event.

A provider-side row (R5–R7, R9, R10, R12) needs its endpoint **isolated**: no Overseer event in the span,
or a control DiD separating the target. Without control runs, a change in a span holding an Overseer
event stays R2 — which is why control runs matter.

**What "deliberately slower" cannot be.** No row, and no report, can say that a provider slowed a model
on purpose, or why it got slower. The strongest speed finding is R7: a persistent serving change
**within the sampled hours**, provider-wide or model-specific, and load-independent only when both
kinds of hours were sampled. A mechanism appears only as a quoted ProviderConfirmedCause annotation. The
same holds for availability: the strongest finding is R12, more (or fewer) provider errors observed in
GnollBench runs within the sampled hours — never that the provider throttled, rationed or deprioritized
anyone.

## 14. The Harness Impact Ledger

`HarnessImpactLedger` classifies every harness version from 1 to the current
`BenchmarkAssessmentPrompt.HarnessVersion` by what it changed relative to the version before it:

| Flag | Meaning | Treatment |
|------|---------|-----------|
| `CandidateInput` (CI) | what the candidate is sent or allowed: system prompt, tool output, tool guides, budgets, timeouts, request parameters | an Overseer **event**, never a measurement change |
| `CandidateTiming` (CT) | how candidate time is measured | breaks legacy speed |
| `Grading` (G) | how answers are graded | breaks native quality; a common grader bridges it |
| `Scoring` (S) | how grades become scores | breaks native scores; a rescore under one profile bridges it |
| `CandidateAccounting` (CA) | how candidate tokens or cost are counted from what the provider reported | breaks work and cost; repricing does not resolve it |
| `ProviderErrorAccounting` (PA, value 64) | what counts as a provider error: the attempt classifier, the retry policy, the request governor, or timeouts that change attribution | breaks availability (P6); never bridged |
| `ReportingOnly` (R) | reports, UI and storage only | breaks nothing |

`ImpactBetween(a, b)` is the union of the impacts of every version after the lower up to the higher,
together with the **same-stamp impact** of both ends — what may differ between two runs carrying one
stamp because the stamp was not moved when the harness was. An unknown, unparseable or unclassified
version resolves to `Unclassified` (every flag except ReportingOnly), so an unclassified harness bump is
treated as changing everything until it is entered. The classification is conservative: a version that
mixes kinds carries every flag that applies, a tool-output change counts as CandidateInput, and a
version the changelog cannot tell apart is marked conservative.

| Version | Flags | Summary |
|---------|-------|---------|
| 1 | Unclassified (conservative) | Baseline harness with no recorded changelog and no predecessor. |
| 2 | CI, CT, G, S | Per-question tool budget of 25 calls; model-attributable timing; artifacts scrubbed before grading; turn duration removed from the assessor prompt; scoring method 3. |
| 3 | CI, G, S (conservative) | Per-difficulty-band tool call budgets; recovered artifacts classified apart from transport defects; executed and blocked tool calls reported apart. |
| 4 | G, S | Critical error needs a verbatim quote (scoring method 5); deduction evidence; optional second-opinion pass; per-question assessor usage recorded. |
| 5 | CI, G | Four banded per-question caps including the timeout; pre-tool visible text moved to the thought channel; wider narration scrubbing of the graded answer. |
| 6 | G | Narration strip steps over unrecognized openers and orphan tokens before grading; removal count persisted; report annotations. |
| 7 | G, S | Unadjudicable claims recorded instead of deducted (scoring method 6); contested verdicts routed to a second reader; second-opinion modes; calibration runs. |
| 8 | CI, G | Game snapshots: the board reaches the candidate and the graders; AI-generated questions grounded in the board. |
| 9 | G, S | A deduction below level 6 must name its defect (scoring method 7); unevidenced deductions flagged; claim verifier role introduced. |
| 10 | G | Unverified-grounded deductions flagged; claim verifier prompt moved to the user turn; stage failures and live progress reported. |
| 11 | CI, G | Scope-aware budget refusal and remaining-budget warning in tool results; omission is never an Accuracy deduction; blind second opinions; verification before the trigger cascade. |
| 12 | CI, G; same stamp: CI, CA, G, S | Heading-scoped wiki_search snippets; candidate prompt options and Response Style recorded; blind backfill, shared JSON extractor and substitution guard in grading. |
| 13 | CI, CA | Per-question tool, iteration and model-call caps flattened to the Advanced figures; long-context, service-tier and scheduled pricing in candidate costing; model calls reported. |
| 14 | G, S | Completeness scope becomes a grading rule (scoring method 8); synthesis divergence detection; FlaggedPlusSample second opinions; replicate sets. |
| 15 | CI | get_item_stats macro parsing repaired; per-role grader cost tracking and an Anthropic cache-creation costing fix; HarnessVersion constant re-synchronized. |
| 16 | R | Run records the GnollHack wiki and source Git HEADs as provenance. |
| 17 | R | Every tool call persisted with arguments, result and timings; nothing the candidate sees changed. |
| 18 | CI, G, S, CA; same stamp: CA | wiki_search and nethack_wiki_search result caps, miss payloads and two guides; advisory grading limited to gradeable answers; no speed score for non-gradeable answers; Gemini usage counted once per call. |
| 19 | CI, G | Two source-tool contracts and guides changed; critical-error quote dispatched to the claim verifier; grading rule that a rubric omission is not an invention. |
| 20 | CI, G | Three tool guides changed; out-of-rubric Accuracy deduction checked by the claim verifier; verifier rule 3a. |
| 21 | CI, CT, G, S (conservative) | Terminal provider failures withhold the indices and skip grading; one provider retry policy for every provider, with an unrecorded effect on candidate timing. |
| 22 | CI, G | wiki_search clamps max_results and the definition matcher finds more definitions; unevidenced-deduction detection reaches level 5; re-run harness recorded. |
| 23 | CI, G | source_code_view stops at a whole line with a resume hint; get_function_definition falls back to any kind; unevidenced-deduction detector reads named defects. |
| 24 | CI, G | wiki_search stems English and reports match counts; grading preamble moved to a cacheable system segment; assessed difficulties become a comparability key. |
| 25 | CI, G | search_definitions miss carries an occurrence probe; assessor preamble rule on out-of-rubric claims; detector vocabulary; synthesis receives supported claims. |
| 26 | CI, G | Candidate message carries the no-greet instruction; monster_lookup and item_lookup return an exact-title article alone; detectors, verifier basis and difficulty prompt changed. |
| 27 | CI, G | wiki_search category filter and nethack_wiki_view resolution fixed; the four assessor levels are required; DimensionOutlier routed to a second reader. |
| 28 | CI, G, S | AD_SAMU flag description changed outside ToolGuidesSha256; verifier rule on resistance magnitude; speed model recalibrated into its own SpeedCalibration key. |
| 29 | CI, G | Production system prompt delivered as the first system message, so OpenAI candidates receive the prompt and Google and Anthropic candidates the board; delivery probes; verifier receives the board. |
| 30 | CI, G | wiki_search always returns an article's lead block; every grading path receives the board; contested answers re-graded with the verifier's findings. |
| 31 | CI, G, S | Scoring method 11; source_code_search filtered-miss hint, wiki_search ranking, flag unions and two guides; accused sentences sent to the claim verifier. |
| 32 | G | Every grading role reads the whole board ahead of the question; verifier rules 3d and 3e; accused-sentence extraction widened. |
| 33 | G, S | Scoring method 12; the claim verifier tests the assessor's own sentences; re-run and board-format provenance. |
| 34 | CI, G, CA | Source tools append a get_function_definition pointer; Gemini output tokens include thinking tokens; citation-liveness and flag rules; verifier rules 3f to 3h. |
| 35 | CI, G | Source tools mark lines inside #if 0, wiki_search guide and _policy.md changed; flag detector vocabulary; citation notes for unindexed files. |
| 36 | CI, G | A categorized wiki_search names its best match outside the category; citation notes for file-only and definition-line citations; verifier rule 3i. |
| 37 | CI, G | wiki_search returns a short article whole and drops the outside-category line; synthesis divergence check; verifier rule 3j. |
| 38 | CI, G | item_lookup searches the item and artifact paths; minified get_item_stats keeps the failure reason; the claim verifier judges the charged part. |
| 39 | CI, G | wiki_view names what it cuts and lookup headers name the path; contested verdicts read from the comment and evidence; macro citation notes; verifier rule 3l. |
| 40 | G, S | Two-family assessor panel whose published score is the panel mean; the second opinion becomes a reference reader; structured synthesis findings. |
| 41 | CI, G | wiki_view section-miss headings and [Not reachable] notes with five guides; omission detector and citation notes; panel union manifest; verifier budget per item. |
| 42 | G | Assessor prompt: the rubric's SOURCE line is provenance; definition-line citations; fabrication qualifiers; synthesis list attribution; knowledge-base topic guard. |
| 43 | CI, G | get_item_stats resolves the unique item named '... of \<name\>' and its guide changed; pronoun context for claims; verifier rule 3m; union manifest de-duplication. |
| 44 | CI, G | Source-code-reference prompt option recorded and disallowed by default; stats tools trim their inputs; accusedBy and suspectedBy attribution. |
| 45 | G, S | Scoring method 13: a critical error comes only from the rubric or the board; notAttempted defined; synthesis states how critical errors were resolved. |
| 46 | G | Rubric-charged Accuracy deductions sent to the claim verifier and RubricContradictedBySource raised; battery report fixes. |
| 47 | CI, G | Source tool output: DLLEXPORT functions live, search_definitions miss text and definition pointer wording; table-header quotes never anchor; verifier rules 3n and 3o. |
| 48 | R | Panel verification-cleared sensitivity reported; corpus index fingerprints recorded as provenance. |
| 49 | CI, G, S | Scoring method 14; _policy.md knowledge-base scope and get_knowledge_article guide changed; claim verifier batches lookups and records per-call usage. |
| 50 | CI, G | get_item_stats drops trailing words after a unique item name; the claim verifier's parse retry is a separate request with its own budget. |
| 51 | CI, G | _policy.md retrieved-figures sentence removed; get_item_stats name cleanup; claim verifier retry recorded and asked for every item. |
| 52 | CI, G | nethack_wiki_view headings notice for an over-cap article; forced-final instruction when the tools run out; one-line macro bodies count in citation liveness. |
| 53 | G | A member whose charge the verifier upheld is never verification-cleared; the synthesis is told the verdicts on its charges; report fixes. |
| 54 | CI, G | Graders told when source references are disallowed; get_constants reads brace-on-next-line enums and the source miss probe is whole-word; streaming-rate bounds and report fixes. |
| 55 | G | Source-location grading rule names files and paths; claim verifier retries a provider error once; 'inverts' counts as a stated defect and a charge. |
| 56 | PA | Provider attempt ledger and failure attribution; answers ended by our time budget, governor or network are Failed, which the synthesis lists as excluded like ProviderError and which never carry text to grade. |
| 64 | CI, G | wiki_overview joins the allowed tools, so the grader's tool line and the claim verifier's tool set change; wiki searches fail clearly on a query with no searchable words; limit warnings and one recovery call for an unfinished answer; the caps are the chat's defaults (150 tool calls, 22 rounds, 48 model calls, 1,800 s); pre-injected wiki context under Production; web search stays off. |
| 65 | CI | get_item_stats reports exceptionality_eligible by the game's rule, so an ordinary weapon is eligible; the damage, armor and wand notes reach the right items; the ac_bonus note states how the entry stores the value, and a plain weapon no longer gets it. |
| 67 | CA | OpenAI cache-write tokens are read from usage and costed at the cache-write rate; written tokens on a card with no write rate are costed at the input rate; nothing any model is sent changed. |

`HarnessImpactLedger` itself is the complete list; versions 57 to 63 are classified there.

**Harness 64 is one dated event with several keys.** `ToolGuidesSha256`, `CandidatePromptOptionsJson`
(`hasWikiContext`, under Production), `TotalModelCallCapsJson`, `QuestionTimeoutSecondsJson`,
`MaxToolCallsPerQuestionUsed` and `HarnessVersion` all move at one date; `ToolIterationCapsJson` stays at 22. They
were bundled so that comparability breaks once. A difference across that date is the chat's system changing as well
as the model, and with a question timeout of 1,800 s an answer that used to end on our time budget can now run on.
The chat itself got the warnings, the recovery and the tool in the same round.

**Same-stamp cases.** Harness 12 carries a same-stamp impact of CI, CA, G and S, and harness 18 of
CA: runs stamped with one of those versions may still differ in those respects, so even two runs with
equal stamps are segmented there.

**The CandidateAccounting flag** marks versions that changed how the candidate's tokens or cost are
counted from what the provider reported (13, 18, 34, 67). Work and cost are segmented across them, and no
repricing removes the break, because the counts themselves differ.

**The ProviderErrorAccounting flag** marks versions that changed what counts as a provider error (56,
the first). P6 is segmented across them, and nothing bridges the break, because the attempts were
classified by different rules. Harness 56 carries this flag **alone**: it also made the synthesis prompt
list `Failed` answers as excluded, as it lists `ProviderError` answers, but the only answers that
changes are `Failed` answers, which never carry text to grade, so it is not a `Grading` change and the
quality axis does not break at 56.

**Classifying a new version.** `HarnessImpactLedgerTests` fails until every version up to the current
`HarnessVersion` has an entry and the last entry is the current version. The `server_chat_consistency`
skill says how to classify one.

## 15. Legacy Data

A run without call telemetry (`CallTelemetryVersion` null) is **legacy**. It stays on the quality, work
and cost axes and is left out of telemetry speed. When any compared run without parallel questions is
legacy, P2 falls back to the **legacy proxy** — model time per item on the legacy speed axis — and says
so; P3 needs telemetry and is not computed without it. Any legacy run, or the proxy, makes a decisive
verdict at most Indicated, and the result counts the legacy runs per period. The timeline draws legacy
runs as their own series, and the time figure draws the legacy proxy hollow.

## 16. Reproducibility

An analysis is computed once and saved as one immutable `ChatConsistencyAnalysis` row: the request
periods, the target and control run ids (by id, without foreign keys, so deleting a run keeps the
analysis), `ProtocolVersion` and `ProtocolJson`, `RelaxedPooling`, `CommonGraderSnapshotId`, the
`ResultJson`, `InputSha256` and `AnalysisCodeVersion` (`ChatConsistencyAnalysisService.CurrentAnalysisCodeVersion`,
currently 8; version 2 records the run selection, § 17.2; version 3, from harness 54, reads the
streaming rate with its measurability bounds (§ 4.4), and the streaming-rate caveat counts the delivered
answers with no measurable rate: *"k delivered answers have no rate: the visible text arrived in one
burst after thinking (a decode span under 500 ms or a rate over 1,000 tokens/s)."*; version 4 compares
within a battery or a suite and records the compared set as `comparisonSet` (`kind`, `key`, `label`),
`unitKind` (`run` or `batteryRun`) and `units` (each analyzed unit's id, kind, period, start and member
run ids), with battery runs as the unit of a battery comparison, § 9; version 5 detects Overseer events
per model and suite and merges one change seen in several suites (§ 5.2), drops the instrument
fingerprint from the missing-control notes (§ 6), writes real plurals (*1 day*, *2 battery runs*) in
place of *(s)*, and ends a headline whose periods share no common time stratum with *"; the periods
share no common time stratum"*; version 6 gives an item-paired endpoint with one unit in a period the
paired minimum detectable effect (§ 10), counts questions in the revised and unpaired data-quality
notes (§ 9), records each not-computed endpoint's `notComputedKind` (§ 10), the descriptive
`periodHours` and `periodLevels` (§ 12) and the request it was analyzed with (`request`, which the
freshness check repeats, § 16.1), suggests a stratum run for speed without a common stratum and widens
the baseline only where an earlier unit exists (§ 12), and writes the replaced-build and per-battery-run
missing-control notes (§ 6); version 7 replaces the comparison period's checkpoint and stratum
suggestions with one `newCheckpoint` suggestion when that period's build has been replaced, with its
structured fields and the grading sentence from the `HarnessImpactLedger` flags between the latest
comparison harness and the current one (§ 12), and writes the minimum-sample detail of an item-paired
endpoint with each part stated as met or missed (*1 battery run per period on 1 day, below the minimum
of 2 battery runs on 2 days per period; paired items 32, above the minimum of 20*,
`ChatConsistencyAnalysisService.MinimumSampleText`, which the report documents' `sample.shortfall` shares);
version 8 adds Protocol V2 with primary endpoint P6, the provider error rate (§ 9), the `Availability`
axis and its `ProviderErrorAccounting` boundary (§ 5.1), the availability-only runs and their
`availabilityOnly` reason (§§ 2, 18), the `notRecorded` kind (§ 10), the V2 reliability family (§ 12),
attribution row R12 (§ 13), the timeline's availability fields and availability-only points (§ 17.3), and
iterates every endpoint loop over the analysis's own protocol).
A stored analysis keeps the
version it was computed under; its fingerprint and result do not change. **Run-mode invariance:** in a
suite comparison, or with no compared set, every number of a version-4 analysis equals version 3's on
the same runs; only the code version, the fingerprint and the new set and unit fields differ, and a test
pins it.

- **`InputSha256`** is the SHA-256 of a canonical serialization of every input: the code version, the
  request (its run selection included: the date label, the UTC bounds, the first and last run and the
  sorted left-out run ids, and the battery fields), the compared set and the battery run ids, the
  protocol, the unit kind and each unit's member run ids, each run with the fields and per-answer values the analysis
  reads (its call telemetry included), the unanalyzed runs (id, period, reason), the calibrations and
  anchor calibrations, the annotations and the price card, all in id order. From code version 8 it also
  covers the protocol version, the provider-ledger rollups, the repair counts and `ReplacesRunId` of each
  run, and the availability-only runs. Two analyses that differ
  only in the recorded selection have different fingerprints. Analyses saved under code version 1 keep
  their fingerprint and open with no selection record.
- Fixed inputs give fixed results: every resampling is seeded from the protocol, every collection is
  ordered, and the result JSON excludes the row's id and creation time.

An analysis cannot be deleted while report documents written from it exist.

### 16.1 When an Analysis Is Out of Date, and What to Do

**A saved analysis never changes.** *Analyze* always saves a new analysis with a new number; nothing
updates one. A saved analysis is a record of what the analysis code concluded from the stored runs at
the moment it was saved.

An analysis is **out of date** when either is true:

1. **Earlier analysis code** — its `AnalysisCodeVersion` is lower than the `CurrentAnalysisCodeVersion`
   of the running Overseer. It becomes out of date the moment an Overseer build with a higher version
   starts, and stays so.
2. **Changed inputs** — something the analysis read has changed since it was saved: a common-grader
   re-grade of one of its runs, a re-run of failed questions, a run in its periods newly finished,
   deleted or changed in status, a control run added or removed, an annotation added, edited or
   deleted, or a change of the price card it used. Precisely: the input fingerprint (`InputSha256`)
   recomputed today from the stored request differs from the stored one.

The check (`ChatConsistencyAnalysisService.CheckFreshnessAsync`, `GET analyses/{id}/freshness`, § 19)
loads the evidence again and computes only the fingerprint; it saves nothing and computes no
statistic. For an analysis saved under earlier code the inputs are not checked, since its fingerprint
is not comparable, and an analysis that records no request (saved before code version 6) is not checked
for changed inputs either; the Results and Write steps then say, in one quiet line, that changes since
saving could not be checked.

An analysis is **not** out of date because of time passing, runs made after its comparison period
ends, Overseer changes after its periods, a newer analysis existing, or documents written from it. An
analysis of last month stays valid as a statement about last month.

**What to do.**

- **Do not edit or delete it to refresh it.** Press **Analyze again** on the out-of-date notice of the
  Results and Write steps: it opens step 3 with the same model, runs, periods, controls, pooling and
  protocol, and *Analyze* saves a new, current analysis. Write new documents from the new one.
  **The protocol version is kept too**: the analyze request carries it, defaulting to the stored
  analysis's for a re-analysis and to V2 for a new analysis, so a V1 analysis analyzed again is a V1
  analysis under the current code, comparable with the old one, and never silently becomes V2. The
  freshness check uses the stored analysis's protocol for the same reason. To judge availability on the
  same periods, start a **new** analysis, which is V2.
- **Keep the old one** when its documents were shared or quoted anywhere: it is the record behind them,
  and its documents print the out-of-date box when downloaded again (`ai-benchmark-report-pack.md` § 16).
- **Delete it only if you no longer need it at all** (a test, for example): delete its documents first,
  then the analysis, in Analysis history. Deleting is permanent.
- **Writing documents from an out-of-date analysis** is allowed after a confirmation, the Write step's
  dialog *Write from an out-of-date analysis?* (*Write anyway*). The request then carries
  `acknowledgeOutOfDate: true`; without it the server answers 409 with `{ error, outOfDate: true }` and
  *"Analysis #\<id\> is out of date: \<reasons\>. Analyze again, or confirm to write from it anyway."*
  Every such document says so on its first page.

## 17. The Chat Consistency Tab

Admin → GnollBench → **Chat Consistency** is a launcher page; the work is done in the **Chat
Consistency wizard**, six steps in a full-screen dialog.

### 17.1 The launcher

The launcher has three sections. From a launcher width of 64 rem, *New analysis* sits on the left,
*Latest analysis* on the right, and *Analysis history* is a slim row across both; below that width
they stack in that order.

- **New analysis**: what the view does in two lines, **Open Chat Consistency Wizard**, which opens the
  wizard where it was left (on step 1 the first time), and **How chat consistency works**, a disclosure
  listing the six steps under the wizard's own titles, open on the first visit and afterwards as the
  operator left it. The disclosure also says that a verdict is only as current as the last run someone
  made.
- **Latest analysis** (`chat-consistency-tab/latest-analysis-card/`): the newest saved analysis **of
  any model**, the largest section, with a gold accent. It shows *#N · name*; the model with its
  thinking-level, provider and service-tier badges, the kind of compared set (*Battery*, *Suite* or
  *All suites*) and its label; the overall outcome with its detail (*Not enough evidence yet · 0 of 5
  endpoints decided*); one static chip per endpoint (an icon, the id and a word, such as *P4
  Inconclusive*); and the facts *Baseline* and *Comparison* (each with its period color, its dates and,
  once the verdicts load, its count of runs or battery runs), *Saved* (the time and the protocol) and
  *Reports* (*3 report documents* or *None yet*). Its actions are the gold **Open Analysis #N**, which
  opens the wizard on **Results** (step 4), and **Documents (N)**, which opens it on step 6 and is
  unavailable, with the reason *No report document has been written from this analysis.*, while there
  is none. The outcome and the chips need the full result, which the tab reads once per newest
  analysis (*Loading the verdicts…*; on failure *The verdicts of analysis #N could not be loaded.*).
  With no saved analysis the section says how to make one.
- **Analysis history**: a summary (*4 saved analyses of 2 models · the latest saved 2026-10-10 09:40 UTC
  · 5 report documents*) and **Open Analysis History**, unavailable while no analysis is saved. The
  **Analysis History** dialog (`chat-consistency-tab/analysis-history/`) lists every saved analysis as
  a card, newest first: its number, saved time and protocol, the tags *N reports*, *Relaxed pooling*
  and *Earlier analysis code* (saved under an analysis code version below the current one; its *i* tip
  reads *Saved under analysis code version 5; Overseer now analyzes under version 6. Open it and press
  Analyze again for a current analysis; this one stays as a record.*, § 16.1), its name, model and compared set, its periods, headline and endpoint
  chips. It has a search (name, headline, model or `#id`), **Sort by** (*Newest first*, *Oldest first*,
  *Model (A–Z)*, remembered in this browser) and the filters *Model*, *Provider*, *Compared* and
  *Reports*, shows ten cards at a time, and offers per card **Open** and **Delete**. *Open* switches to
  the analysis's model when it is another, closes the dialog once the analysis has loaded and opens the
  wizard on **Results**; a failed open keeps the dialog open with the error. *Delete* asks first and is
  unavailable while report documents written from the analysis exist (*Delete its 3 report documents
  in step 6 first.*), which the server also refuses.
- The summary fields the latest card and the history cards show come from `GET analyses`, which reads
  the model (`subject`) and the endpoint verdicts (`endpoints`) from each stored result (§ 19).
- **The remembered model.** The chosen model, its dates and the compared set are kept in this browser,
  in `localStorage['overseer.benchmark.chatConsistency.subject']` (`{ version: 2, modelKey, range,
  compare: { kind, key } }`; a version-1 record, `{ version: 1, modelKey, range }`, is read as one with
  no compared set), written whenever the model, the dates or **Compare** change. A stored set is used
  while the model's sets still offer it; otherwise the server's default applies. Once the model list loads with no model chosen, the
  tab restores them: a rolling preset (*Last 30 days*) is moved to now, and a record whose model is no
  longer listed, or has no runs, is removed. The run selection, the step and the analysis are not
  remembered. Another browser, private browsing or cleared storage starts without a model.

### 17.2 The wizard

A header names the model, the compared set with its unit count, and the dates (*Claude 5.5 Haiku
(xhigh) · Two initial suites (revision 1) · 2 battery runs · Last 30 days*; with no compared set the
model's run count, *GPT-6.1 Sol (medium) · 19 runs · Last 30 days*), with *· 15 in the analysis* while
step 1 narrows the units, with *Reload runs* on steps 1 and 2
and a close button. Under it, the step tabs; at the bottom, *Previous*, the step position with the
reason the next step is unavailable, and *Next* — *Next: Charts* on step 1, *Analyze* on step 3,
*Next: Write* on step 4, *Next: Documents* on step 5, *Close* on step 6.

1. **Model** — the model (*Models with at least one usable benchmark run*), the dates, then the runs as
   cards with the **run selection** the analysis uses:
   - **Dates**: *All dates*, *Last 1 day*, *Last 3 days*, *Last 7 days*, *Last 14 days*, *Last 28
     days*, *Last 30 days*, *Last 90 days*, *Last 180 days*, *Last year* or *Custom*. A rolling preset
     counts back N × 24 hours (*Last year*: one calendar year) from the moment it was chosen, with an
     open end; the hint under the select names its start (*Since 2026-09-30 14:05 UTC · Reload runs
     moves it to now*), and *Reload runs* moves it to now. *Custom* shows **From (UTC)** and **To
     (UTC)**, inclusive UTC calendar days prefilled from the preset it replaces. Each is a `YYYY-MM-DD`
     text field (`2026-9-5`, `2026/9/5` and `2026.9.5` become `2026-09-05`) with a calendar button that
     opens a glass calendar of UTC days.
   - **Compare**: the battery or suite the analysis compares within, options grouped *Batteries* and
     *Suites* (*Two initial suites (revision 1) · 2 battery runs*, *GnollHack Player Assistance Benchmark
     Suite · 3 runs*), with the hint *Results are comparable only within one battery or one suite.* A
     battery set is one battery definition, every revision with the same definition hash; its label
     names the revisions. The default is the battery of the model's newest battery run in the dates,
     else the suite of its newest run; a remembered choice wins while it is offered. Items pair only
     within one exam, so a comparison across suites would rest on whichever suite both periods happened
     to answer. Changing the set clears the selection and says so (*The selection in step 1 was cleared
     because another battery or suite is compared.*).
   - **With a suite compared**, the run cards below show that suite's runs, battery members included:
     a member's card carries *Battery run #12 · suite 1 of 2*, and the *Suite* facet is replaced by
     *Origin* (*Standalone*, *Battery member*).
   - **With a battery compared**, the cards are **battery runs** (*Battery runs of <model>*), newest
     first: an *Include battery run #12 in the analysis* checkbox labeled by the battery name; the
     battery run id, status, harness (*Harness 54*, or *Harnesses 53, 54*) and the *First run*, *Last
     run*, *Left out* and *Incomplete* tags; the start time and *2 of 2 suites*; **First run** and
     **Last run** toggles; *Open battery run report*; the eligibility per axis (eligible when every
     member is, otherwise the members' reasons, each prefixed with its run id); and the member runs
     (*#98 · GnollHack Player Assistance Benchmark Suite · Completed · harness 54*, each with its run
     report). **A battery run with a suite that has no usable member** (failed, superseded or
     guard-failed) is listed with its checkbox disabled and the reason *Incomplete: 1 of 2 suites
     usable*, and is never analyzed: it would pair on fewer items than the other units of its period.
     The filter bar searches (`#id`, battery, harness, status, member run), sorts (*Newest first*,
     *Oldest first*, *Harness*) and filters by *Harness*, *In the analysis* and *Eligibility*. The
     selection band reads *Battery runs in the analysis — 2 of 3 battery runs in these dates · from #11
     (2026-10-08) to #12 (2026-10-08) · 1 left out · 1 incomplete*, and the selection below works on
     battery runs as it does on runs.
   - **Runs of the model**, one card per run, newest first: an *Include run #N in the analysis*
     checkbox labeled by the suite name; the run id, status, harness, *Legacy* or *Recorded*, and the
     *Anchor*, *First run*, *Last run* and *Left out* tags; the start time and served model; **First
     run** and **Last run** toggles, *Open run report* and *More actions* (*Repeat this run's setup*,
     *Mark as anchor* / *Unmark anchor*); the per-axis eligibility with the reasons; and the segment,
     telemetry, re-grade coverage and matched controls. A filter bar searches (`#id`, suite, harness,
     status, served model), sorts (*Newest first*, *Oldest first*, *Suite (A–Z)*, *Harness*) and
     filters by *Suite*, *Harness*, *Telemetry*, *In the analysis* and *Eligibility*; ten cards show at
     a time, with *Show 10 more* and *Show all N*.
   - **Loading.** While the chosen model's runs load for the first time, the list's place holds the
     shared ring (`.dc-ring`) and *Loading the runs of <model>…*, both hidden from assistive technology
     because the step's status line announces the same text; they appear only after 0.3 s, so a fast
     load shows nothing. On a reload the run cards stay in place, dimmed (`is-refreshing`, `aria-busy`),
     with a small *Updating…* spinner beside the *Runs of <model>* heading, shown after 0.3 s as well.
   - **The selection.** Without a mark or a left-out run, every run in the dates is analyzed. *First
     run* and *Last run* bound the runs the analysis uses, in start order (then run id); a first run
     later than the last clears the last, and the reverse, each saying so; pressing a pressed toggle
     clears its mark. Clearing a card's checkbox leaves the run out. A run before the first or after
     the last reads *Before the first run (#21)* / *After the last run (#93)* with its checkbox
     disabled, also when it was left out before the mark was set; its left-out id stays in the
     selection. The **Runs in the analysis** band above the filter bar sums it up (*Runs in the
     analysis — 15 of 19 runs in these dates · from #21 (2026-09-20) to #93 (2026-10-05) · 2 left
     out*), shows the marks and up to six left-out runs as removable chips (*+N more* filters the list
     to *Left out*), offers *Clear selection (N)*, and warns *No run is left in the analysis. Check at
     least one run.* **The search and the filters change what is shown, never what is analyzed.**
   - The selection is cleared when another model is chosen, and when a saved analysis is opened (*The
     run selection in step 1 was cleared to show the saved analysis.*); a reload that no longer lists a
     marked or left-out run drops it and says so. The dates stay.
2. **Charts** — the chart workspace (§ 17.3). It draws every run in the dates, not only the runs in
   the analysis, so the composite events keep their numbers; with a battery compared, one point per
   battery run of the set (*Plot by: Member runs* shows the runs).
3. **Analyze** — splits the runs chosen in step 1 into a baseline and a comparison, and analyzes them.
   **Step 1 is the only place that chooses runs**: the analysis uses the step-1 units and no others.
   The step is a workspace like the Charts step's: a **settings sidebar** — resizable, and collapsible
   from the view bar with *Analysis settings* — beside two views, **Periods** and **Preview**, each
   scrolling on its own. **A period is a run range**: every unit from its first run to its last,
   inclusive, in start order (then id). Units between the baseline's last run and the comparison's
   first are not used, and an ineligible unit inside a range is never analyzed. Any two units with
   different start times can be split, also on the same day. The sidebar has three tabs:
   - **Setup** — the subject, an optional **Name**, the **Split rule** with its note, and the span
     note. The subject is a small card: the **model** with its thinking, provider and service-tier
     badges (the same badges as the launcher's *Latest analysis* card) and its model id under the name,
     and **Compared** — a tag, *Battery*, *Suite* or *All suites*, then the set and what the units are:
     *Two initial suites (revision 1)* with *2 battery runs from step 1 · each analyzed as one unit,
     its member runs together*; a suite's name with *6 single-suite runs from step 1*; with no set,
     *Runs analyzed one by one* with *6 runs from step 1*. The counts are the step-1 units, the units
     the periods can use, not every run of the model. The **Split rule** (below) proposes the periods,
     and an *i* button explains its five options. Its note says which rule applied or why it cannot
     apply, and the span note what it spans: **the rules span the units in the analysis**, from the
     first to the last of them (*Presets use the runs chosen in step 1: #21 (2026-09-20) to #93
     (2026-10-05), 15 runs.*, or *Presets use every run in the dates: …* while step 1 chooses nothing;
     with a battery compared, *Presets use the battery runs chosen in step 1: #11 (2026-10-08) to #12
     (2026-10-08), 2 battery runs.*).
   - **Controls** — **Control runs**: other models' runs under the same Overseer build, used only to
     attribute a change to a side, never for the verdicts (§ 6). The matched controls of the eligible
     units in both periods are listed as checkboxes, all checked again whenever the periods change;
     with none matched, the analysis looks for controls among other models' runs itself. Then the
     common-grader **re-grade** of the runs in the periods (estimate dialog first; nothing spends until
     *Re-grade* is pressed) and *Pool across measurement segment boundaries*.
   - **Protocol** — the protocol's primary endpoints with their margins (*P1 Quality — ±3 index
     points*; under Protocol V2 also *P6 Provider error rate — ±1.0 percentage point*), α and the minimum
     samples (§ 9), then *Override the protocol* for the margins and α. A new analysis uses Protocol V2;
     *Analyze again* keeps the stored analysis's protocol (§ 16.1).

   The **Periods** view shows, top to bottom:
   - **The summary strip**, which stays at the top while the cards scroll (on a narrow screen it
     stacks and scrolls with them). One card per period, *Baseline* and *Comparison*, each in its own
     color and always named by the word: the range as two links (*#11 → #12*, each moving to that run's
     card; *Not set* for a bound not chosen), the count (*3 runs on 2 days · 2026-10-01 to
     2026-10-03*), the window the request will carry (*The period windows*, below), and the sample
     against the protocol's minimum: *Meets the minimum sample*, or *Below the minimum sample* with
     *P1, P4 and P5 need at least 2 on 2 days to be Established.* Under the two cards, *Not used: 2
     runs outside the periods* (when any), and *Preview: 3 notes* or *Preview: ready*, which opens the
     Preview. A refusal of the periods (below) shows here.
   - **The units** (*Runs*, or *Battery runs* with a battery compared) as cards, oldest first — the
     order of the periods. There is no filter and no paging: step 1 already chose the units, and
     hiding one here would hide part of a period. Each card has a bar in its period's color down its
     side, and its kicker names the period as a word — *Baseline*, *Comparison*, *Not used* or *Not
     eligible* — after the id, status, harness, *Legacy* / *Recorded*, *Anchor* and battery-member
     tags; then the suite or battery name, the start time and the served model (*2 of 2 suites ·
     revision 1* for a battery run). **The period bounds** are on the card: two rows, **Baseline** and
     **Comparison**, each with a **First** and a **Last** toggle (*Make battery run #12 the baseline's
     first run*). Pressing one moves that bound to this unit; pressing a pressed one clears it. It
     never moves another bound: a bound set out of order is refused with its reason. Setting a bound
     on a card switches the Split rule to **Manual** and says so (*Baseline first run: battery run #11.
     Split rule set to Manual.*). Then *Open run report* (*Open battery run report*); the metrics —
     *Intelligence*, *First answer*, *Streaming*, *Work*, *Cost / question* and *Answers*, `—` where
     the unit has no value; the eligibility per axis with its reasons; and, while **Show run details**
     is on (it is by default, remembered in this browser), the segment, telemetry, re-grade coverage,
     matched controls and time strata of a run, or a battery run's member runs, each with its run
     report.
   - **Markers** between the cards: each composite Overseer change (*E2 · 2026-10-08 · Harness 53 →
     54 · …*, numbered as in the Charts step) and each tagged annotation (*A1*) before the first unit
     started at or after it, with **Split here**, which sets the Split rule to *Before vs after an
     Overseer change* (or *an annotation*) at that marker and applies it (*Split at Overseer change
     E2: 3 runs before, 2 from it.*). Markers before the first unit or after the last are not listed.

   The **Preview** view (*What the analysis will see*, checked in the browser before anything is
   spent; the analysis applies the protocol itself) has three parts, and its tab counts the notes:
   - **Input** — *Model*, *Compared*, *Name* (or *Automatic*), *Split rule* (with its annotation or
     change), *Baseline* and *Comparison* (range, units, days, window), *Not used*, *Left out in step
     1* (*#45, #51*, left-out runs inside either window, when any), *Control runs* (*3 of 3 matched
     controls checked*, or none matched), *Grading* (*Native grades* or *Re-graded by …: 4 of 6
     runs*), *Pooling* and *Protocol* (*V2*, *V1*, or either *with overrides: …*).
   - **Endpoint readiness** — one row per primary endpoint of the protocol, P1 to P5 and under V2 P6,
     with its margin, a status and
     one fact: *Meets the minimum sample* (*Baseline 3 runs on 2 days · Comparison 2 runs on 2 days*);
     **At most Indicated** — below the minimum sample (*Fewer than 2 runs on 2 days in the baseline: …*,
     or *per period* when both are short; for P2 and P3 *No common stratum has 3 runs in each period*
     with the runs per stratum), or pooled across a measurement change (*Pooled across a grading change
     (harness 53 → 54), which caps the grade at Indicated: …*); or **Not computable** (no unit of a
     period eligible on the endpoint's axis, no time stratum shared, or a quality comparison across a
     grading change without a common grader). P2 is read on the legacy proxy when a period has no run
     with call telemetry, as the analysis does (*Measured as model time (legacy proxy).*).
     **P1 across a grading boundary.** When the eligible units of the two periods share no quality
     measurement segment — a grading or scoring change between them — P1 is *Not computable*: *Grading
     changed between the periods (harness 53 → 54). Re-grade every compared run with a common grader to
     compare quality.*, with the pointer *Re-grade with a common assessor is under Controls in the
     analysis settings.* With **Pool across measurement segment boundaries** on it is *At most
     Indicated* instead. When one assessor's re-grades cover every run of both periods, P1 is judged as
     usual and its fact adds *Quality is compared under \<grader\>, whose re-grades cover every compared
     run.* **The readiness never predicts a verdict**, and of a grade it says only that it is at most
     Indicated or not computable.
   - **The evidence warning.** When no endpoint meets the minimum sample (every row *At most Indicated*
     or *Not computable*) on valid periods, an amber note over the list reads *With this selection
     nothing can be Established. Each endpoint below says why. The analysis can still be made.* It never
     blocks *Analyze*.
   - **Notes**, each marked *Warning* or *Note*: the composite Overseer changes between the windows
     (*A change inside a period mixes measurements; split at it, or check that it does not affect what
     you compare.*); a measurement segment change across the periods, refused unless *Pool across
     measurement segment boundaries* is on; the runs without a matched control, in one line; units
     left out in step 1 inside the windows; and ineligible units inside a period (*Battery run #13 is
     inside the comparison but not eligible and is not analyzed.*). With none, *No notes. The periods
     are ready to analyze.*

   The sidebar's tab, the view, the sidebar's width and collapsed state, and *Show run details* are
   remembered in this browser.

   The **Split rule** options work on the eligible units:
   - **Earliest vs latest** (the default) — when the units span 28 or more UTC days, the units of the
     first 14 days against those of the last 14; otherwise, on two or more distinct UTC days, the
     earlier days against the later, split at the day boundary that balances the counts best (a tie
     puts more in the baseline); on one day, the earlier half against the later half by count (an odd
     unit goes to the baseline). The note names the rule: *The runs span 1 day: the earlier half
     against the later half, 1 battery run each.*
   - **Before vs after an annotation** and **Before vs after an Overseer change**, which offers the
     composite events of § 5.2 — every unit started before the annotation's or event's time against
     every unit started at or after it. There is no window around it: step 1's *First run* and *Last
     run* bound the scope. With no unit on one side, the note says so (*No run on one side of the
     annotation (2026-10-08).*).
   - **Confirm on later data** — the last saved analysis of the same model and the same compared set:
     the units started inside its baseline window against the units started after it was saved (§ 18).
   - **Manual (set on the cards)** — keeps the bounds set on the period cards. Setting a bound on a
     card selects it; choosing another rule again re-applies that rule.

   A changed step-1 selection re-applies the chosen rule; *Manual* bounds stay while their units remain
   in step 1, and a bound whose unit leaves is cleared.

   The periods are refused, with the reason in the summary strip and on the footer, when step 1 has
   fewer than two units (*Choose at least two runs in step 1, one for each period.*), a bound is not
   set, a period's last run comes before its first, the comparison does not start after the
   baseline's last run, two units on either side of the split started at the same moment (*Run #40
   and run #41 started at the same moment and cannot be split.*), or a period has no eligible unit.
   An invalid protocol override is refused the same way.

   **The period windows.** The request still carries a UTC window per period, derived from the run
   ranges and never typed. The baseline starts at the start of its first unit's UTC day and the
   comparison ends at the end of its last unit's UTC day. When the baseline's last unit and the
   comparison's first started on different UTC days, the baseline ends at the end of its day and the
   comparison starts at the start of its own; on the same day the two meet at a split instant — the
   Split rule's annotation or Overseer change when it falls after the baseline's last unit and no later
   than the comparison's first, else the comparison's first start — and the baseline ends 1 ms before
   it. The windows never overlap. The server uses them to find candidate controls when none are given
   and assign each control to a period (§ 6), to classify the unanalyzed runs (§ 18), and for the
   result's annotations and period labels.

   *Analyze* runs and saves the analysis, with the eligible units of each period, the compared set and
   the step-1 selection (§ 19), and moves to Results; *Stop Analysis* stops it.
4. **Results** — the stored result, read as it was saved, in six tabs. **It draws no charts**: step 2
   has them.
   - **The out-of-date notice.** Over every tab, the Results step reads the analysis's freshness
     (§ 16.1) and, when it is out of date, shows an amber notice, *This analysis is out of date.*, with
     an *i* tip saying what out of date means, one sentence per reason (*Saved under analysis code
     version 5; Overseer now analyzes under version 6.*, *Its runs, grades, controls, annotations or
     prices changed after it was saved.*), the advice *Saved analyses never change. Analyze again for a
     current analysis with the same settings; this one stays in Analysis history as a record.* and
     **Analyze again**, which restores the analysis's settings as opening it from the history does and
     shows step 3; nothing is analyzed until *Analyze*. A current analysis whose inputs could not be
     checked shows one quiet line instead; a current one, nothing.
   - **The tabs** *Summary · Verdicts · Periods · Attribution · Next runs · Details*, *Next runs*
     counting its cards. No tab shows a visible heading repeating its name; each panel keeps one for
     screen readers. The tab is remembered in this browser
     (`localStorage['overseer.benchmark.chatConsistency.results']`, `{ version: 2, tab }`) and is not
     reset when another analysis is opened. Without a stored tab Results opens on *Summary*; a
     version-1 record, written before *Summary* existed, is ignored.
   - **Section images.** Beside the tabs, icon-only **Copy** and **Download** turn the shown section
     into an image, and **Image settings** opens a dialog that chooses what the images show and the
     file they are written as. A status line under the tabs reports the outcome (*Verdicts section
     copied as an image.*, *Image downloaded.*, a refusal, or *Nothing in the Verdicts section is
     selected; use Image settings.*). The
     image is **drawn from the stored result, not captured from the screen**
     (`chat-consistency-tab/results-image/`), so it says what the tab says, and is laid out for the
     chosen size:
     - **What to show**, per section (a tab for each of the six), as a checklist with *All* / *None*:
       *Summary* — the verdict and its detail, the model and compared set, the endpoint chips, scope and
       protocol, the reliability notes, and each key figure; *Verdicts* — each computed endpoint's card,
       *Not computable endpoints*, and per card *What it means*, *Smallest detectable change*,
       *Compared*, *Warnings and notes* and *More about* details (off by default); *Periods* — the two
       period cards and *Runs in the periods* (off by default); *Attribution* — the decisive changes,
       the attribution by side and the unattributed note; *Next runs* — each run card, *Suggestions*
       and *Reasons* (off by default); *Details* — limitations, data quality, the run selection, the
       Overseer events and the analysis identity (number, saved time, protocol and code version). The
       image details common to every section are the header (*Chat Consistency · {Section}* with the
       GnollBench wide logo), the model line, the analysis line (*Analysis #4 · saved … · Protocol V1*)
       and the footer (*GnollBench · Overseer {version} · exported {UTC time}*). **Colors** are *Dark,
       as on screen* or *Light, for print*.
     - **Image file**: PNG or WebP with the WebP quality (*Copy always places a PNG on the
       clipboard.*), and the size — *Fit the content* (1280 px wide, as tall as the section needs) or a
       preset or custom width × height, the pixel density and the text size. A box lays the section
       out at its width and scales taller content down to no less than 70 %; below that the size is
       refused (*The Verdicts section does not fit 1920 × 1080 px. Choose Fit the content, a taller
       size, or include less.*), as is a bitmap over 16,384 px per side. Cards go two to a row from
       1,100 layout px. The footer of the dialog states the result (*Downloads a WebP, 3840 × 2160
       px.*).
     - The file is named `chat-consistency-{id}_{model}_{section}_{yyyyMMdd_HHmmss}.{png|webp}`. **No
       image carries a hash**: instrument notes and any hex token of twelve or more characters are
       removed. The settings are remembered in this browser
       (`localStorage['overseer.benchmark.chatConsistency.resultsImage']`, `{ version: 1, format,
       webpQuality, size, scheme, excluded, detailsExcluded }`, storing what is left out so a new item
       is included; the open state of the dialog's two file sections in
       `….resultsImage.sections`).
     - **Summary** — the verdict on the chat, then the key figures, with no section title of its own:
       - **The verdict banner**, *Verdict on the Overseer chat*. Its title is derived from the server's
         verdicts alone and never names a cause: *The chat changed* (a decisive change on any
         endpoint, each named with its verdict and grade), *No meaningful change* (every endpoint
         within its margin), *No change on the computed endpoints* (the same while any endpoint is not
         computable: *3 of 5 endpoints within their margins · 2 not computable*), *Not enough evidence
         yet* (computed endpoints, not all decisive: *4 of 5 endpoints computed: 2 within their
         margins, 2 inconclusive*) or *Nothing could be computed*. Then the model's name without the
         thinking level its display name ends in, with its thinking, provider and service-tier badges
         and its model id, and, for a version-4 analysis, the compared set as a *Battery* or *Suite* tag
         and its label. Then one chip per endpoint, P1 to P5, each a button with the endpoint's id and
         name, a status icon and word — *Changed*, *Improved*, *Within margin*, *Inconclusive* or *Not
         computable*; P4 reads *More work* or *Less work* — that opens *Verdicts* on that endpoint's
         card. Then **Scope** and **Protocol**, each with an *i* button that opens a dialog: *About the
         scope* (the 4-hour UTC time-of-week blocks, weekday or weekend, that both periods sampled, the
         share of answers outside them, and whether US business hours and the hours outside them were
         sampled), and *About Protocol V1* (each endpoint's margin, α with Holm's correction, the
         minimum sample, and what each verdict and grade means). The headline's reliability lines
         follow as a warning.
       - **The key figures**, cards in a row: *Endpoints decided* (*2 of 5*, with *3 computed · 2 not
         computable*), *Baseline* and *Comparison* (*3 runs*, *2 days* and the dates; in a battery
         analysis *2 battery runs* over *4 runs · 2 days*), *Paired items* while P1, P4 or P5 is
         computed (*Items answered in both periods*), and *Next runs*: the runs and re-grades the
         next-run cards ask for, with the count of each kind, or *None* (*No verdict waits on more
         data*).
     - **Verdicts** — a card per **computed** endpoint, changes first, then improvements, endpoints
       within their margins and inconclusive ones: the id, name and margin, the status word with its
       icon and the grade (left out where it is *Not established*); the estimate and its 95 % interval
       as text; the **interval bar**, which draws the estimate, the 95 % interval, the margin band and
       the zero line on an axis symmetric around zero, its ends labeled *worse* and *better* (*less work*
       and *more work* for P4), and is read by assistive technology as one sentence (*Estimate +1.2 index
       points, 95% interval −1.0 to +3.4 index points, margin ±3 index points. The interval reaches
       beyond the margin.*); then
       *What it means*, *Smallest change this sample can detect* (an inconclusive endpoint only) and
       *Compared* (*3 runs vs 3 runs · 60 paired items*, member runs in a battery analysis); two notes,
       a minimum-sample shortfall first with a warning icon, and *More about P1 (N)*, a disclosure with
       the other notes and the robustness checks (*Passed*, *Failed*, *Not assessable*). A log-ratio
       endpoint's bar uses the percent interval the server computed, and its margin band runs from
       `(exp(−m) − 1) × 100` to `(exp(m) − 1) × 100`. The **not-computable** endpoints share one card,
       *Not computable (2)*, one line per reason with the endpoints that share it (*P2 Time to first
       answer text · P3 Answer streaming rate*), and *See the next runs*.
     - **Periods** — the periods the verdicts were computed over, from the stored result and never
       from step 3's current bounds: a card per period, in its color, with its UTC dates, its first and
       last unit as links that open that unit's run report or battery run report (*First: run #96*,
       *Last: run #102*, or *First and last* for one unit), and its *Runs*, *Days*, *Answers*, *Items*
       and *Suites* (with *Battery runs* first in a battery analysis, and *Runs without telemetry* when
       any). Below them step 3's unit cards, **read-only**, under *Runs in the periods* (*Battery runs in
       the periods*): no period bounds and no *Split here*, the run reports, the markers and *Show run
       details* (off on every visit) kept. The units are found among every unit step 1 loaded in its
       dates; those that are not say so (*2 runs of this analysis are not among the runs step 1 loaded.
       Widen step 1's dates to show them.*), and the verdicts do not depend on it.
     - **Attribution** — *Changes to attribute* (the decisive changes as chips with their verdicts),
       then the attributions grouped *Our changes*, *Provider*, *Infrastructure* and *Undetermined*,
       each a card with its label, grade, endpoints, evidence and event tags (*E2*), then one line for
       the sides without one (*Nothing is attributed to infrastructure.*). With no decisive change and
       nothing attributed beyond *Undetermined*: *Nothing to attribute: no endpoint shows a decisive
       change.*, with the undetermined evidence.
     - **Next runs** — *6 runs would resolve the open questions.*, or *No run is needed: no verdict is
       waiting on more data.* The server's next runs are grouped by kind and period, so a battery
       analysis's per-suite advice reads once: one section per kind present — *More runs of <model>*,
       *Runs at another time of day*, *Control runs* and *Re-grades* — each a grid of cards, one per
       period. A card has its period and endpoint tags, an action title (*Run the model again on another
       day*, *Run at another time of day*, *Run another provider's model*, *Re-grade with one common
       grader*), the suggestions and reasons, and a **Set up from run #N** button per run whose setup it
       repeats (§ 17.4). A control card lists *Suite*, *Same build as* and *Provider* (*not
       Anthropic*), keeps the server's suggestion behind *Details* (with its instrument fingerprint in an
       analysis saved before code version 5), and
       ends *Then choose a model from a provider other than Anthropic.*; a re-grade card has no button
       (*Re-grade from step 3: Controls → Re-grade.*). A **new baseline** (`newCheckpoint`, § 12) comes
       first, as the section and card *A new baseline under the current build*; with a control suggested
       and a target named it also offers **Set up as model batch** (*With a control model from a
       provider other than \<provider\>.*), which closes the wizard, switches to Run Benchmark and fills
       the launcher as a model batch on the card's suite or battery with the analyzed model chosen, the
       report writer at *None* and the Models Under Test hint *Add a control model from another
       provider.*, focusing the picker; nothing starts. While the tab cannot be left (a chart export, or
       report charts being attached) it is refused with the reason on the card.
     - **Details** — background that does not change the verdicts, each part a closed disclosure that
       is not remembered: the **Run selection**, *Events in the analyzed span (N)* as an event list
       (§ 17.3), *Limitations (N)*, *Data quality (N)* and *About this analysis* (the analysis id and
       name, the server's **Headline** — the sentence the Analysis History cards show — the
       saved time, `InputSha256` and the analysis code version; the hash is shown on screen only, never
       in an image or a document). The *Run selection* lists *Dates* (the
       step-1 label with its UTC bounds, *Last 30 days · 2026-09-07 09:00 UTC to the last run*), *First
       run*, *Last run* and *Left out in step 1* (a run id or *none*), then *Not analyzed*: one line per
       reason with its runs and period (*Left out in step 1: #45 (baseline), #51 (comparison)*; *Not
       assigned to a period: #60 (comparison)*), or *Every usable run of the model in the periods was
       analyzed.* An analysis saved under code version 1 has no such section. In a battery analysis the
       marks and the unanalyzed entries name battery runs (*battery run #11*; *#305 (comparison, battery
       run #13)*), and runs of another battery or suite are listed as *Outside the compared set*.
5. **Write** — writes the Chat Consistency Report documents (§ 20), in the layout of Model
   Comparison's step 3, which it keeps a header of its own over: *Write reports*, *Analysis #7 · Chat
   consistency: <model>* and *Write AI reports about this analysis. Each document is written once.*, with
   the analysis's out-of-date notice (Model Comparison's step 3 has no such header). Under it a resizable
   **New reports** sidebar sits beside the report progress area (no visible heading), each scrolling on
   its own; while the estimate is computed, its estimate panel reads *Estimating…* beside the shared
   ring spinner (`app-loading-indicator`). The sidebar's width
   is remembered in this browser (`localStorage['overseer.benchmark.chatConsistency.reports']`,
   `{ version: 1, sidebarWidth }`).
   - **Documents** — the two documents, the Executive Summary and the Provider Issue Report (a chat
     consistency analysis has no Root Cause Analysis). A written one shows *Written* (or *Written with warnings*),
     its writer, date, duration and cost, and icon-only **View** (the PDF viewer at the fullest
     disclosure it allows, the others offered as versions) and **Delete** (*Delete Document*, a
     confirmation: it cannot be undone, the document can be written again afterwards, and the analysis
     and its runs are not affected); it has **no checkbox**, since the server writes a document once
     and refuses to write it again. An unwritten one reads *Not written* with a *Write* checkbox,
     checked by default; the Provider Issue Report is checked only by hand, and only once the estimate
     says it is available, its reason under it otherwise. The checkboxes are set again every time the
     document list loads. Delete is disabled while a job writes or charts are attached (*Wait for the
     reports and their charts to finish.*). With nothing left to write the list says *Every document of
     this analysis is written.*, and *Write Reports* stays focusable with the reason *Every document of
     this analysis is written. Delete one to write it again.* When every primary endpoint of the
     analysis is inconclusive or not computable, an amber notice above the list says so beforehand,
     *Every endpoint is inconclusive or not computable; the documents will say Not enough evidence
     yet.*, with **Write the Executive Summary only** while that summary is unwritten and something is
     left to write: it checks the Executive Summary alone, says *Only the Executive Summary is
     checked.* in the documents' live line, and updates the estimate. The notice never blocks *Write
     Reports*. Under the list, **Update charts** draws
     the charts of every written document of the analysis again with the current choices below and
     replaces them; a document whose type has no chart chosen loses the charts it had. It is
     unavailable, with its reason shown, while a job writes (*Reports are being written. Update the
     charts once they finish.*), while charts are being attached, or with no written document, and
     reports its outcome in its own status line (*Charts updated on 3 documents.*). It is how a document
     written earlier, whose prose is still wanted, gets the current charts.
   - **Charts in PDF and Word** — which charts each document type carries, in Model Comparison's chart
     picker: one segment per document type (*Executive*, *Provider*), each
     listing the five figures *Intelligence per run* (`cc1-quality`), *Time to first answer text*
     (`cc2-speed`), *Output tokens per answer* (`cc3-work`), *Runs and events* (`cc4-timeline`) and
     *Provider availability* (`cc5-availability`, drawn in the form chosen on the Charts step, § 17.3;
     it has nothing to draw without recorded provider attempts), each
     with the section it prints in (*Results*, after the verdict table; *Events*, after the events
     table, for cc4 outside the Executive Summary) and its width (*Full*, *Two-thirds* or *Half
     column*), and a *Layout* disclosure with the label size and the maximum height. A figure whose
     endpoint the analysis could not compute carries a note (*P1 was not computable in this analysis;
     the chart's caption says it is not comparable.*). A document type neither checked nor written
     cannot be changed (*Not chosen in New reports.*). The defaults: Executive Summary cc1 and cc2;
     Provider Issue Report cc2 and cc4; cc1–cc3
     and cc5 half column, so two in a row at one place share it, cc4 two-thirds; 8 pt labels; at most 50 % of
     the page tall. The charts always use the light print theme, no heading inside the image and no
     logo. The choices are remembered in this browser
     (`localStorage['overseer.benchmark.chatConsistency.reportCharts']`, `{ version: 1, selection,
     layout }`).
   - **Report writer** — the model picker with *Choosing a report writer* behind an *i* button, a
     refusal or the same-provider warning under it, the estimate (*Estimated cost: about $0.04*, asked
     0.3 s after the last change) and **Write Reports** (*Write Report* for one), with the reason it is
     unavailable. A writer of the analyzed model's provider asks *Same-Provider Report Writer* on every
     write; *Write Anyway* goes on.
   - **An out-of-date analysis** (§ 16.1) carries the Results step's out-of-date notice, with **Analyze
     again**, under the step's lead. Every write from it then asks *Write from an out-of-date
     analysis?*, with the reasons and *Every document will say so on its first page.*; *Write anyway*
     sends `acknowledgeOutOfDate: true`. The server's 409 for an out-of-date analysis opens the same
     dialog.
   - **Report progress** — a status line for screen readers only (the stage rail shows the phase), then,
     while a job runs, *Reports in progress*: the
     stage rail (*Queued*, *Preparing*, one stage per document, *Done*), the stat strip (*Elapsed*, the
     writer with its badges, *Model calls*, *Tokens*, *Cost so far*, and *Estimate* when the job was
     started here), one row per document (status, duration, model calls, charts), *Log and
     diagnostics* (icon-only *Copy diagnostics* and *Download diagnostics*,
     `chat-consistency-reports_<id>_diagnostics_<yyyyMMdd-HHmmss>.txt`, and the job log) and *Cancel
     Writing*. A finished job is summarized as *Last reports* (*2 documents written · $0.04 · 1 min
     12 s*) with **See the documents**, which opens step 6, and *Dismiss*, which returns focus to *New
     reports*. When a job ends, the documents without charts get the charts chosen for their type,
     drawn off-screen (`chat-consistency-report-charts.ts`) and uploaded with the document's chart
     layout. **Each figure is drawn at the width it prints at** in that document, with its labels at
     the chosen size in points, so an 8 pt label prints at 8 pt; its time axis spans the plotted runs
     and the markers near them (padded by 8 % of that span or 45 minutes, whichever is more) rather than
     the whole periods, widened on the side where a period band is cut by its edge until the band's
     visible part is at least 10 % of the plot (`CC_MIN_BAND_SHARE`); the value labels of each period's
     first and last point in every set are never given up for a period name, which takes a clear corner
     of its band, and when a period's name may not find room in its band a one-line period legend under
     the time axis names every period (chart version 8); and a figure whose
     endpoint is not computable opens its caption with *Not comparable across the periods: {reason}.*
     Captions describe the points neutrally (*ranged from 81.7 to 82.0 across 4 runs*, *was 82.0 in all
     4 runs*), never as *held*.

   The job status and the document list load when step 5 first shows, and a job already running for the
   analysis is found again; nothing spends until *Write Reports* is pressed. Polling goes on while
   another step shows.
6. **Documents** — *The documents of analysis #7 — Weekly check. View them here, or select them to
   download.*, then the Download Center panel, edge to edge, on the analysis's documents (context
   `{ kind: 'chatConsistency', analysisId }`): view, download in packages and **delete**, each delete
   behind a confirmation. The list is read again on entering the step and whenever step 5's documents
   change, and a delete here lists step 5's documents again.

Step 1 is always open; steps 2 and 3 need a model, step 4 a result, analyzed or opened from the
saved analyses, and steps 5 and 6 a saved analysis (an `analysisId`). A step that cannot be opened
stays in the tab row, marked unavailable, with its reason.
A saved analysis opens on Results (on Documents from the launcher's **Documents (N)**), and step 3
shows its runs under the *Manual* Split rule: each
period from the earliest to the latest of its runs still among the step-1 units; when none is, the
bounds stay unset and step 3 says why, while Results shows the saved result as it was. Each step is kept once
shown, so closing and reopening the wizard, or changing step, keeps a table's sort and page, the chart
zoom, an analysis in progress and a report job. **Escape
and the close buttons, *Close* on step 6 included, are refused while a chart export runs or while the
Write step attaches report charts**, since closing would strand a half-written batch. For the same duration the model and the dates
in step 1 are locked — the *Dates* select keeps its value, the date fields are read-only and their
calendar buttons open nothing, all still focusable — with the reason shown under them, and a repeated
Escape cannot close the wizard either. The run selection, the step and the analysis live as long as the
tab: switching to another GnollBench sub-tab loses them. The model and the dates are also remembered in
this browser and restored when the tab loads again (§ 17.1).

### 17.3 The Charts step

A settings sidebar — resizable from 18 to 40 rem (at most half the workspace, 26 rem by default) and
collapsible from the view bar — beside two views of the charts, each shown as its download. Its tab
row wraps onto further lines when the sidebar is too narrow for *Data · Events · Annotations · Theme ·
Charts · Download*, so no tab is cut off; Left and Right still move through the six tabs in order.
There is one chart per measure:
**Intelligence per run** (native and common-grader), time to first answer text (legacy proxy points
hollow), answer streaming rate, **output tokens per answer**, **tool calls per answer**, cost per
question, reliability, and *Runs and events*. Output tokens and tool calls are two charts rather than one with two value axes,
which would suggest a relation between two arbitrary scales. Each chart draws its markers — composite
Overseer events `E<n>`, annotations `A<n>` and served-model changes `S<n>`, their tags staggered in a
band above the plot — names them in a note on the image, and has a *Show data* list of data cards.

**Provider availability** (code version 8). One more chart, the provider error rate of each unit
([`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md)), from the timeline's
`AvailabilityRecorded`, `ValidAttemptCount`, `ProviderErrorCount`, `UnattributedErrorCount`,
`ProviderErrorRate` with `ProviderErrorRateLow` and `ProviderErrorRateHigh` (the cluster-adjusted 95 %
interval), `RerunsNeeded`, `ProviderRerunsNeeded` and `AvailabilityOnly`. Failed and canceled runs appear
on the timeline as **availability-only points**, which this chart draws and every other chart skips. Its
form is chosen in the step's settings and remembered per browser with the workspace's other settings
(`availabilityForm`); stored timeline
layouts move to version 3, which appends the figure to a stored figure list:

1. **`points`** (the default): one dot per unit with its interval as a whisker, the dot's area scaled by
   its valid attempts, availability-only units hollow, a ▲ above a unit that needed a provider-caused
   re-run, and the period shading and Overseer-change markers of the other charts.
2. **`controlChart`**: a **Laney p′ chart**, labeled *control limits*. The center line is the baseline
   period's pooled rate p̄. For each baseline unit *i* with *n*<sub>i</sub> > 0 valid attempts,
   σ<sub>p,i</sub> = √(p̄ (1 − p̄) ÷ *n*<sub>i</sub>) and *z*<sub>i</sub> = (*p*<sub>i</sub> − p̄) ÷
   σ<sub>p,i</sub>; σ<sub>Z</sub> = MR̄ ÷ 1.128, where MR̄ is the mean absolute moving range of consecutive
   *z*<sub>i</sub> and 1.128 is d₂ for ranges of two (σ<sub>Z</sub> is 1 with fewer than two such units, or
   when p̄ is 0 or 1). A plotted unit with *n* valid attempts gets the limits p̄ ± 3 · √(p̄ (1 − p̄) ÷ *n*)
   · σ<sub>Z</sub>, the lower clipped at 0 and the upper at 1. Laney's correction keeps the overdispersion
   of bursty errors from making plain p-chart limits raise false alarms at large *n*. Points beyond the
   limits are labeled. The chart's limits come from `ccLaneyPPrimeLimits` in the client;
   `ChatConsistencyStatistics.LaneyPPrimeLimits` holds the same formula on the server as a reference
   implementation for the tests, and the two are pinned together by the shared fixture
   `chat-consistency-tab/cc-laney-limits.fixture.json`.
3. **`strip`**: one row per measure (`strict`, provider errors only, and `inclusive`, unattributed added),
   one cell per UTC day, shaded on a color-blind-safe sequential ramp, gray for a day with no runs.

The chart's color does not judge: there is no red or green, and a rate is always shown with its count.
The Results step shows P6's endpoint card and its chip in the verdict banner like any endpoint's, and a
*Provider errors* key-figure card: baseline against comparison, *k of n* each, and the re-runs.

**Battery runs.** With a battery compared in step 1, the charts draw **one point per battery run** of
the set, as the analysis counts it: the timeline's `batteryPoints`
(`ChatConsistencyTimeline.BatteryPoints`) pool each battery run's usable members — medians and means
over the union of their answers, not the mean of the members' medians, and a common grader's mean
weighted by items, kept only when every member was calibrated by it. A battery run's Intelligence is
its battery analysis's **Overall Intelligence Index**, the number the battery report, the leaderboard
and Model Comparison show: the latest stored analysis, used only while it covers the battery run's
current members. Without one, with a stale one, or for an incomplete battery run there is no
Intelligence point, and the takeaway and the data card's *Note* field say why (*No battery analysis.
Compute it from the battery report.*). A battery point also carries `overallIndexHalfWidth`, the
battery analysis's combined 95 % half-width, and `overallIndexIntervalNote` (*question sampling only*
when the interval has no reproducibility part, that is, one round); the Intelligence figure draws it as a
whisker at the point, its data gain a *95% interval* column, and the takeaway says the bars are each
battery run's own interval, not the interval of the change between the periods. Run points carry no
interval. Every data card of a battery chart adds *Suites* and *Member
runs*, the members named with their suites. **Plot by** on the Data tab switches to *Member runs*, the
per-run charts, for looking inside a battery; it returns to *Battery runs* when another set is chosen.

**The styling.** The series colors come from a palette validated for color-vision deficiencies and
contrast on the chart surface (the light theme takes the print palette, validated against white), and
the color follows the measure, not the rank: Intelligence gold, time to first answer text blue,
streaming rate aqua, output tokens violet, tool calls orange, cost magenta. Lines are 2 px with ringed
points by default; each reliability rate has its own point shape as well as color. A chart with one
series has no legend box (its title names the series) and an area wash under the line. The **Charts**
tab sets the line width, point size, area wash, value labels, text sizes, gridlines and plot frame.
On a chart drawing **at most two series, every point carries its value**, in the data cards' precision
(*82.0*, *39.3 s*), or the chart's **Decimal places** on the Charts tab, above the point (the second series below it, either flipping where the plot's edge
would cut it), over a halo of the background so it reads across lines and fills; a point not in the
analysis has its value muted. Where labels would collide, the lower-priority one is dropped: the latest
point, the highest and the lowest are placed first, then the rest left to right, so those three always
remain on a dense timeline and a larger chart size shows more (zooming does not: the screen shows the
file's layout). *Reliability* and *Runs and events* carry none.

**The value axes** never mislead. The ratio measures — time, streaming rate, output tokens, tool calls,
cost and the reliability shares — **start at zero**, so a point's height is proportional to its value;
the reliability axis ends at 100 % at most and shows at least 0–10 %, so all-zero rates do not fill the
plot. The **Intelligence axis** keeps its 0–100 scale's context and shows **at least 20 points** on
nice bounds (two battery runs at 82.0 and 82.4 draw on 70–90, ticks every 5): Artificial Analysis
states its Intelligence Index's 95 % confidence interval as under ±1 point after more than ten repeats,
and a GnollBench battery run is one repeat of far fewer questions, so differences of a few points are
within noise, and a 20-point window keeps a ±2-point wobble at about a tenth of the plot height instead
of filling it. *Show the full 0–100 Intelligence scale* on the Data tab draws 0–100. Each axis pads the
data by 15 % of its span, snaps both bounds to a step of 1, 2, 2.5 or 5 × 10ᵏ chosen for about five
intervals, and widens step by step to its least span (downward first for Intelligence); the tick labels
take the decimals their step needs, so no two read alike. The bounds come from the drawn series, as the
time range does. The time axis ticks fit the span (hours with the
date on each day's first tick under a day's step, *Oct 8* under a year, *2026-10* beyond), there are no
vertical grid lines, the period bands are named at their top left, and the markers are drawn in neutral
inks — told apart by dash, tag letter and a filled or outlined tag — so color stays with the data.

**The heading, badges and footer.** Every chart of the Charts step is composed by Model Comparison's figure
composer with its defaults, on screen exactly as in **Copy**, **Download** and **Download all**. The
heading is the chart's title (18 px at the heading weight, gold in the dark theme) over a row of
badges: the model, the number of plotted points (*12 runs*, *4 battery runs*, *30 member runs*) and
step 1's dates (*Last 30 days*). Intelligence, time to first answer text, streaming rate, cost and
reliability add the **↑ Better** badge; output tokens per answer, tool calls per answer and *Runs and
events* have none, since protocol reads such as these are more or less, not better or worse. The
**GnollBench logo** is at the top right. The image carries two notes, each behind a switch on the
Charts tab: the marker key (*Markers: E1–E4 Overseer changes · A1–A2 annotations · S1–S2 served-model
changes*) and the gray-crosses sentence of *Runs not in the analysis* below. Its footer names the
compared set, *BATTERY* or *SUITE* and its name, or *SUITES* and *All suites* without one, and on the
right the time the workspace received the timeline. On screen the image is the top of the figure: the figure's own caption is
visually hidden, still naming the figure for assistive technology, which also reads the image's
badges and notes after its alt text, and **the takeaway sentence follows the image**, then a footer
row with *Show events* on the left and, on an All charts tile, its **Copy**, **Download** and **Open in
Single view** on the right. The takeaway and *Show data* are HTML under the image and are not in the
file. The report charts keep a header band of their own with the logo alone, since their documents
print their own captions.

**The Charts step's charts have no hover tooltips**: a composed image does not react to the pointer and
shows the default cursor. The values are on the points and the dates on the time axis, and *Show data*
has the rest: each data card's heading names the unit, then its start, every series' value at the
chart's decimal places and, while runs not in the analysis are marked, *In the analysis* with the
reason. No chart in the wizard has a tooltip: the Results step (step 4) draws no charts, and the
report charts are drawn off-screen for the documents.

**Show data** opens the chart's numbers as one bordered list of **data cards**, one row per run or
battery run, separated by hairlines and spanning the figure's width with nothing scrolling sideways;
its summary counts them (*Show data · 2 battery runs*). Each row has the unit as its heading (*Battery
run #11*), its start at the row's right, and every other column as a labeled field under them;
*Member runs* lists one member per line, its id and then its suite (*#96 GnollHack Player Assistance
Benchmark Suite*); *Member runs*, *Note*, *In the analysis*, *Served model* and any long value take a
whole row, an empty value reads *—*, and an empty *Note* is left out. On a narrow chart the start moves
under the heading and the fields stack in one column. The list scrolls on its own beyond 24 rem.

**Runs not in the analysis** — left out in step 1, or before its first or after its last run — are
drawn as **gray crosses**, and every line segment touching one is gray and dotted, so shape and dash,
not only color, mark them; the legend keeps each series' own symbol. The takeaway counts them (*2 runs
not in the analysis are drawn as gray crosses.*, counting runs with a value in any of the chart's
series), and so does the image's note while its switch is on, and every data card gains an *In the
analysis* field that gives the reason (*Yes*, *No — before the first run*). Without a
step-1 selection the charts are drawn as before. The values, scales and gaps do not change.

The sidebar has six tabs:

- **Data** — with a battery compared, **Plot by** (*Battery runs* or *Member runs*); which charts are
  shown, which series of the charts that draw more than one, *Show the full 0–100 Intelligence scale*
  under *Value axes*, and, under *Runs*, **Mark runs not in the analysis** (on by default; off draws
  every run alike).
- **Events** — which markers the charts show (*Overseer changes*, *Annotations*, *Served-model
  changes*), which Overseer change kinds (each with the number of composite events holding it), and the
  **event list**: one section per UTC day, oldest first. A composite event shows its title (*Harness 26 →
  27*, *Changes under harness 27*), its runs and UTC times, the kinds that changed, each with its run
  count, and a *Details* disclosure with every field change, from → to; an annotation shows its text,
  scope and source; a served-model change shows the old and new model and the run. The filters hide
  items from the charts and the list together and never renumber them. A chart's *Show events* opens
  this tab.
- **Annotations** — dated notes on the timeline: *Model release*, *Provider statement*, *Provider
  confirmed a cause*, *Price change*, *Change on our side*, *Other*, for every provider, one provider or
  one model, with an optional http(s) source. Annotations are added and deleted; they are not edited.
- **Theme** — Model Comparison's Theme tab, on this workspace's own stored style: dark or light theme,
  theme, transparent or custom background (a transparent one is shown over a checkerboard or a chosen
  color that is never exported), font family, heading and label weights, heading and text colors with
  contrast warnings, a figure border, and the **GnollBench logo** (shown by default) with its variant
  and height.
- **Charts** — Model Comparison's chart style controls for the timelines, in the sections *Heading and
  badges* (title and badge text sizes, which badges are shown, the Better badge's position), *Lines and
  points*, *Values and axes*, *Markers and legend*, *Notes* (the marker key and the gray-crosses
  sentence) and *Footer* (shown or not, its text size), then this workspace's own **Number format**:
  **Decimal places** per chart — *Automatic* (the precision above, named in the choice, such as
  *Automatic (2–4)* for cost) or 0–3, cost 0–4 — for the values at the points, the takeaways and *Show
  data* in the Charts step and in its downloads, while the axis ticks keep the decimals their step needs
  and times under a second stay whole milliseconds (the report charts keep the automatic precision),
  with *All automatic* to reset them.
- **Download** — *Chart size* and *Image format*, settings only: each chart downloads from its tile or
  from Single chart, all of them from All charts.

The two views are **All charts**, every shown chart in one column, each tile with **Copy**, **Download**
and **Open in Single view** under its chart, and a toolbar with the zoom, *Fit width*, *Fit to screen*
and **Download all**; and **Single chart**, one chart with *Previous chart*, a chart select and *Next
chart*, the zoom, *Fit to screen*, *Actual size* (100%), **Copy** and **Download**. Both views open at
**Fit to screen**: one whole chart — the image and the HTML under it, its takeaway, footer row and
*Show data* summary — fits the view without any scrollbar. In All charts the column of tiles keeps its
scrollbar, and Fit to screen fits one whole tile.

**Both views show the download itself.** Every chart is composed at the chart size, as its file, and
rasterized for the screen; the screen and the file differ only in pixel density and pixel size. The
chart size's aspect ratio, text size and theme therefore shape the charts on screen too, and zooming
scales the picture without moving anything in it. A zoom is device pixels per file pixel: at 100 % one
pixel of the file is one pixel of the display, so a Full HD chart at 200 % density (3840 × 2160) shows
1920 CSS px wide at 100 % on a 2× display. The zoom reaches from 10 % (lower where a fit needs it) to
800 %. A fit is floored to whole CSS px, so a fitted chart never overflows the view by a fraction of a
pixel, and *Fit width* leaves room for a vertical scrollbar only where the chart will be taller than the
view. In a view, outside a form field and without Ctrl, ⌘ or Alt, `+` or `=` zooms in, `-` zooms out,
`0` fits one whole chart to the screen in both views and, in Single chart, `1` is 100 %. Only the
charts near the view are composed, once changes pause; until its first image a chart keeps its box with
a spinner, a newer image replaces the last one, which stays shown and scaled in the meantime, and a
chart size that is refused shows the refusal in the image's place.

**The image is the chart as shown** — its heading, badges, logo, notes and footer, without the
takeaway or *Show data* — in the Theme tab's theme and the Charts tab's style, with the series and
markers the sidebar shows, and the gray crosses while runs not in the analysis are marked. **Download** writes PNG or WebP (quality 75–100) at a size
preset, grouped by aspect ratio (16:9, 16:10, 4:3, 3:2, 1:1, 21:9 and print), or at a custom width and
height, with a pixel density and a text size: the controls of Model Comparison. A browser that cannot
encode WebP writes a PNG and says so. **Copy** always writes a PNG, the image type clipboards take.
**Download all** writes every shown chart — one ZIP when there is more than one — and names the charts
it skipped for having nothing to draw. The files are
`chat-consistency_<model key>_<chart>_<yyyyMMdd_HHmmss>.<png|webp>` and
`chat-consistency_<model key>_charts_<yyyyMMdd_HHmmss>.zip`. The workspace layout, the chart choices
(the decimal places and *Mark runs not in the analysis* included), the Theme and Charts tabs' style and
the download settings are kept per browser, the style apart from Model Comparison's; a layout stored
before the *Work per answer* chart was split shows both of its charts, and a theme or logo choice
stored before the Theme tab existed seeds that tab once (*Light, for print* is the light theme, and a
hidden logo stays hidden).

### 17.4 Repeat this run's setup

**"Repeat this run's setup"** — in a run card's *More actions*, as *Set up from run #N* on the
Results step's next-run cards and in the run report —
opens Run Benchmark with the run's suite, scoring profile, models and prompt options filled in, and
notes anything that no longer exists. **It never starts a run**: the operator checks the settings and
presses Start. From the wizard it switches sub-tab, so it closes the wizard first. While Chat
Consistency exports charts or attaches report charts, the run report refuses *Repeat this run's setup*,
*Re-run failed questions* and *Open run progress*, which would switch sub-tab too, and names the reason
in its status line; the report stays open.

## 18. Detection and Confirmation

Choosing the periods after looking at the timeline is detection: the analysis that found a change was
pointed at it. The **Confirm on later data** Split rule re-tests it on data that did not exist then —
the step-1 units that started inside the last saved analysis's baseline window, against those started
after the moment that analysis was saved — and only a change that holds there is confirmed. The rule
says when it cannot apply: *The last analysis's baseline runs are not in the step-1 selection.*, or
*No run was made after the last analysis was saved (…).*

**Leaving runs out after looking is detection too.** Step 1's first and last run and its *Include in the
analysis* checkboxes let the operator drop runs, and nothing stops dropping one *because* the timeline
shows it as an outlier. The analysis therefore records the choice instead of preventing it: every
analysis saved since code version 2 keeps its **run selection** (the step-1 dates, the marks and the
left-out runs) and every usable run of the subject inside the periods that it did not analyze, with the
first reason that applies, in this order — *left out in step 1*, *outside the step-1 dates*, *before
the first run*, *after the last run* (by start, then run id) or *not assigned to a period* (none of the
others: a run inside the periods that the request names for neither period). A run left out and also
outside the marks is recorded as left out. When any run is unanalyzed, the result carries:

- a data-quality note of kind `runSelection`: *"3 usable runs of the model inside the periods were not
  analyzed — left out in step 1: #45 (baseline), #51 (comparison); not assigned to a period: #60
  (comparison)."*, naming at most 20 runs and then *"and N more"*; an older analysis keeps the note
  text it was saved with;
- the limitation *"The operator chose the runs: N usable runs of the model inside the periods were not
  analyzed (see the run selection). The verdicts hold for the analyzed runs; leaving runs out after
  looking at the timeline can bias them."*

**A compared set (code version 4)** adds a last reason, *outside the compared set*
(`outsideComparisonSet`): every usable run of the subject inside the periods that is not part of the
compared battery or suite. In a battery comparison the other reasons are decided by battery run, from
the battery selection (the first and last battery run and the left-out battery runs), and each member
run of an unanalyzed battery run is listed with its battery run (*#98 of battery run #12 (baseline)*).
Battery runs the analysis could not use are left out with an `excludedBatteryRun` note: *"Battery run
#N is incomplete (1 of 2 suites usable) and was left out."*, *"… belongs to another battery definition
and was left out."*, *"… measured another model axis and was left out."*, *"Battery run #N was not
found."*, and, since a run may serve several battery runs, *"Battery run #N shares run #M with battery
run #K and was left out."* In a suite comparison a run of another suite is left out with the
`excludedRun` note *"Run #N answered another suite and was left out."* An analysis with no compared set
whose runs span several suites carries a `mixedSuites` note naming them.

**Availability-only runs (code version 8)** carry the reason `availabilityOnly`: the failed or canceled
runs, failed or superseded battery members and lineage predecessors that P6 reads inside a period's run
range (§ 2). They are added by the server, never chosen, so the rule that leaving runs out after looking
is detection is untouched: the operator cannot pick which failed runs count. They are listed in the run
selection with their period, and no endpoint other than P6 reads them. On the wizard's model step their
cards are tagged *Provider availability only (P6)*, their checkbox and first/last marks are unavailable
with that reason, and the *In the analysis* filter has a value of its own for them; they never count as
the model's runs in the wizard's subtitle.

A first or last run of the selection that no longer exists is ignored, with the `runSelection` note
*"The first run of the selection, #21, was not found."* (for a battery run, *"The first battery run of
the selection, #N, was not found."*) The runs are classified only when the request
names its baseline and comparison runs, as the wizard always does; without them the server takes every
usable run in the periods, so none is unanalyzed. The selection never adds or removes a run from the
analysis. The Charts step marks the runs step 1 keeps out (§ 17.3), and the report documents state the
note and the limitation as they state every data-quality note and limitation.

## 19. API

`AdminChatConsistencyController`, route `api/admin/benchmark/chat-consistency`, policy `AdminOnly`.
Refusals are 400 with `{ error }`; JSON is camelCase with enums as strings, except the report-document
routes, which use the run report-documents contract.

| Method | Route | What it does |
|--------|-------|--------------|
| GET | `models` | every model axis with usable runs, run counts and first and last run dates |
| GET | `timeline?modelKey&from&to` | one point per usable run in the inclusive UTC range, with events and annotations; 400 without `modelKey` or when `from` > `to` |
| GET | `runs?modelKey&from&to` | the runs of step 1's run cards, validated alike; each with its suite id and key and its newest non-superseded battery membership (`batteryRunId`, `batteryName`, `batterySuitePosition`, `batterySuiteCount`) |
| GET | `battery-runs?modelKey&from&to` | the battery runs with a non-superseded member on the model axis in the range, newest first, each with its definition hash and revision, `setKey`, `complete` and `incompleteReason`, harness versions, usable members and per-axis eligibility; validated alike |
| GET | `comparison-sets?modelKey&from&to` | the batteries and suites the model can be compared within, batteries first, each group newest first (`kind`, `key`, `label`, `unitCount`, `memberRunCount`, `latestStartedAtUtc`), and `defaultKey`; validated alike |
| POST | `analyses` | runs and saves an analysis; 200 with the result and `analysisId`; 400 for malformed or overlapping periods, a period without a usable run, or a malformed or contradictory `runSelection` (below); 499 when the client aborts |
| GET | `analyses` | every saved analysis, newest first, without the results; each summary carries `subject` (`displayName`, `provider`, `modelId`, `thinkingLevel`, `serviceTier`; null when the stored result lacks it) and `endpoints` (`id`, `name`, `computed`, `verdictLabel`, `grade` as `established` / `indicated` / `notEstablished`; `[]` when absent), read from the stored result |
| GET | `analyses/{id}` | one saved analysis; 404 |
| GET | `analyses/{id}/freshness` | whether it is out of date (§ 16.1): `analysisId`, `analysisCodeVersion`, `currentAnalysisCodeVersion`, `earlierAnalysisCode`, `inputsChanged` (null when not checked), `inputsNote` (why not), `outOfDate`; saves nothing and computes no statistic; 404 |
| DELETE | `analyses/{id}` | 204; 404; 409 while report documents written from it exist |
| POST | `analyses/{id}/report-documents/estimate` | the report cost estimate with `providerIssueReportAvailable` and `providerIssueReportReason`; no model call |
| POST | `analyses/{id}/report-documents` | writes the documents; 202 (§ 20); 409 with `{ error, outOfDate: true }` for an out-of-date analysis unless the request carries `acknowledgeOutOfDate: true` |
| GET | `analyses/{id}/report-documents/job` | the report job; 200, or 204 when this process knows none |
| POST | `analyses/{id}/report-documents/cancel` | cancels the report job; 202; 409 when none runs |
| POST | `regrade/estimate` | the re-grade estimate per run with eligibility; no model call; 400 without runs or over 200 |
| POST | `regrade` | starts a re-grade; 202 with the job; 400 without `confirmed: true`, for an invalid assessor or ineligible run, while a run or re-grade is in progress, or when the spending guard denies it |
| GET | `regrade/job` | the current or last re-grade job; 204 when none ran since start-up |
| POST | `regrade/cancel` | cancels the re-grade; 202; 409 when none runs |
| PUT | `runs/{id}/anchor` | `{ isAnchor }`; 200 `{ runId, isAnchor }`; 404 |
| GET | `annotations?provider&modelId` | annotations, oldest first, filtered when a provider is given |
| POST | `annotations` | adds an annotation; 400 for empty text or text over 1,000 characters, a provider over 64 or model id over 128 characters, an unknown kind, or a source that is not an absolute http(s) URL of at most 512 characters |
| DELETE | `annotations/{id}` | 204; 404 |

**The run selection.** The analysis request's optional `runSelection` records how step 1 chose the
runs; it is recorded, never used to pick runs. Its fields are `rangeLabel` (the dates as step 1 names
them, at most 64 characters), `rangeFromUtc` and `rangeToUtc` (the UTC bounds, null when open; taken as
UTC), `firstRunId`, `lastRunId` and `leftOutRunIds` (at most 5,000). The wizard always sends it, the
default selection included. It is refused with 400 and:

- *"The run selection's date label is at most 64 characters."*
- *"The run selection's dates end before they start."*
- *"The run selection leaves out at most 5,000 runs."*
- *"Run #45 is left out in step 1 but selected for the baseline."* (or *comparison*), for a left-out run
  that is also in `baselineRunIds` or `comparisonRunIds`.

The result's `runSelection` carries `recorded` (false for an analysis saved before code version 2,
whose JSON has none), the same fields with the left-out ids distinct and ascending, and
`unanalyzedRuns`: `{ runId, period, startedAtUtc, reason }`, ordered by start, then id, with `period`
`baseline` or `comparison` and `reason` one of `leftOut`, `outsideDateRange`, `beforeFirstRun`,
`afterLastRun`, `notSelected` (written *not assigned to a period*) and `outsideComparisonSet`
(`ChatConsistencyUnanalyzedReasons`, § 18), plus `batteryRunId` in a battery comparison.

**The compared set.** The request's optional `comparisonSet` (`{ kind, key }`, kind `battery` with key
`battery:<definition SHA-256>` or kind `suite` with key `suite:<suite identity>`) names the battery or
suite the analysis compares within; without it the analysis takes the runs one by one, as code
version 3 did. With a battery set the request names `baselineBatteryRunIds` and
`comparisonBatteryRunIds` instead of run ids, and `runSelection` carries `firstBatteryRunId`,
`lastBatteryRunId` and `leftOutBatteryRunIds` (at most 5,000). Refused with 400 and:

- *"The comparison set's kind must be "battery" or "suite"."*, or a key that does not start with its
  kind's prefix;
- *"A battery comparison takes battery run ids."* (run ids with a battery set);
- *"Battery run ids need a battery comparison set."*;
- *"A battery run cannot be in both periods."*;
- *"The run selection names battery runs, which only a battery comparison set takes."*;
- *"Battery run #12 is left out in step 1 but selected for the baseline."* (or *comparison*).

The result carries `comparisonSet` (`kind`, `key`, `label`), `unitKind` and `units`, and `GET analyses`
each summary's `comparisonSetKey` and `comparisonSetLabel` (null for a run-by-run analysis and before
code version 4). The report documents state the set as the *Compared* fact (*"Battery Two initial
suites (revision 1), 4 battery runs"*, *"Suite <name>, N runs"*).

The client calls them through `AdminChatConsistencyService`
(`Overseer/ClientApp/src/app/services/admin-chat-consistency.service.ts`).

## 20. Chat Consistency Report Documents

A saved analysis can be written up as AI-written report documents, through the report-pack machinery
(origin `ChatConsistencyReport`, scope `ChatConsistency`, subject key `chat-consistency:<id>`, column
`ChatConsistencyAnalysisId`). The details — slots, facts, validator rules, figures and file names — are
in `ai-benchmark-report-pack.md` § 16. The documents are at report format **3**
(`ChatConsistencyReportFormatVersion`): a Protocol V2 analysis's documents carry P6 through the generic
endpoint block, the `availability.<period>.*` facts and the figure **`cc5-availability`**, the provider
availability chart of § 17.3; a V1 analysis's documents render its five endpoints as before.

| Audience | For |
|----------|-----|
| Executive Summary | is the chat with this model as good as before, for players, with confidence and scope |
| Provider Issue Report | for the model's provider: the finding, its measurements, the hours observed, what we ruled out, sample request ids and the request |

Those are the only two. The *Report for AI Researchers and Developers* and the *Internal Improvement
Brief* were retired on 2026-10-15 and their stored documents deleted, and the Root Cause Analysis that
replaced them elsewhere is not written for a chat consistency analysis (`ai-benchmark-report-pack.md` § 17);
a write naming any other audience is refused with *"Only the Executive Summary and the Provider Issue
Report are written for a chat consistency analysis."*

The **Provider Issue Report** is available only when at least one attribution is **provider-side and
graded Established or Indicated**; otherwise it is refused with the reason *"No provider-side finding
graded Established or Indicated in this analysis."* It never names a control model — controls are
lettered peers — and carries at most 10 candidate-call request ids from the comparison period.

Each document is written once: the server refuses one that is already written (409) until it is
deleted, which the wizard's Write and Documents steps both offer (§ 17.2).

The validator's chat consistency rules **C1–C8** (report-pack rules 22–29) hold the prose to the
method: a change claim needs the fact that shows it, an intent or mechanism claim needs a
provider-confirmed cause (and nothing may call the runs *monitoring*), a causal claim needs an
attribution, *established* needs an Established grade, an inconclusive endpoint needs its detectable
effect, the document must cite its hours (when the periods share any) and may not claim all hours, a Provider Issue Report may
assert a model or serving change only from a provider-side attribution and must list every Overseer
event it ruled out, and (C8, *readable text*) no paragraph may carry a hash, a hex revision, JSON or an
internal event-field name.

**The documents are written for readers.** The blocks the code prints differ per audience: the
Executive Summary keeps the verdict, why nothing is decided yet, what was compared, the chosen charts,
the written sections, this analysis's data-quality limitations and the evaluation terms, and its one
sentence on the Overseer updates between the periods is followed by the **table of Overseer updates**
when there are more than three; the Provider Issue Report keeps the method detail in compact tables of
at most five columns. No fact display carries a hash, JSON or an internal
identifier: an Overseer event is shown in words (*harness 53 → 54*, *wiki revision a8fa85a → 4bb80dc*,
*game snapshot: off → on*, *re-indexed: GnollHack wiki (file counts unchanged)*), formatted from the
stored values, so
documents written earlier render readably too; the input fingerprint stays out of every document. The
PDF and Word footer reads *Chat consistency analysis #N · {document} · page N of M*, and the cover
names the model, the compared set, the two periods, the controls, the hours, the protocol, the analysis
code version (marked out of date when it is) and when the document was written. A document from an
out-of-date analysis (§ 16.1) opens, in every audience, with a box saying so under its title block. The
box is decided when the document is rendered, from its analysis code version against the current one
and from the out-of-date state recorded when it was written with an acknowledgment, so a document written
earlier shows it when downloaded again after the analysis code moved on.
Each document's charts are those step 5 chose for its type, at the chosen width (§ 17.2). Files are named
`chat-consistency-<id>_<model>_<kind>_<disclosure>_<peers>`, for example
`chat-consistency-12_<model>_provider-issue-report_summary_anonymized.pdf`.

## 21. Limits

The analysis records these in every result:

- Runs sample the chat only at the hours they ran; every verdict holds within the stated scope.
- Attribution names a side, never a mechanism or an intent.
- Graders never see the candidate's tool results; unless a common grader covers every run, a quality
  change can reflect grading as well as answers.
- Control runs are not segmented for measurement changes; a DiD assumes each control was measured alike
  in both periods.
- Speed endpoints pair items by centering each answer on its item's mean; that removes item levels but
  not a change in which items each period sampled at which hour.
- Cost is computed at one price card, so a price change does not register as a cost change.
- On the legacy proxy, P2 spans the provider's whole turn, not the wait for the first answer text.
- When usable runs of the model inside the periods were not analyzed, the operator chose the runs:
  the verdicts hold for the analyzed runs, and leaving runs out after looking at the timeline can bias
  them (§ 18).
- P6 counts provider errors observed in GnollBench runs only; unattributed errors are not in it, our
  per-question time budget makes most provider stalls count as ours, and runs started before harness 56
  are not recorded ([`ai-benchmark-provider-availability.md`](ai-benchmark-provider-availability.md) § 11).

And of the implementation:

- Change-point detection (`ChatConsistencyStatistics.Pelt`) is implemented but not yet wired into the
  analysis or the timeline; detection is the operator's choice of periods, and confirmation is the
  *Confirm on later data* Split rule (§ 18).
- The analysis passes no rescored-run set to the comparability layer, so a scoring-profile or speed
  calibration change between the periods always segments.
- Calibrations, and so the common-grader re-grade, write no call telemetry.
- GnollBench is not a monitoring service: a verdict is only as current as the last run someone made.

## 22. How to Cite a Finding

Cite a finding with **its hour scope, its grade and its protocol version**, and its analysis id:

> Overseer chat with \<model\>: time to first answer text degraded by 22% (95% CI 14% to 31%),
> **Indicated**, within weekdays 08–16 UTC; Protocol V1; analysis #12.

A P6 finding is cited the same way, in percentage points and as an observation: *"provider error rate
up 1.4 percentage points (95% CI …), more provider errors observed in GnollBench runs, Indicated, within
weekdays 08–16 UTC; Protocol V2; analysis #15"*. A verdict under Protocol V1 and one under Protocol V2 are
never set side by side as if comparable (§ 9).

Never drop the scope (*"slower"* without *"within the sampled hours"*), never upgrade an Indicated
grade to *established*, never cite an Inconclusive endpoint as *no change* — cite its minimum
detectable effect instead — and never state a cause the attribution table did not name.
