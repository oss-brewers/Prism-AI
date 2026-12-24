# 13 — Test Strategy and Quality Gates

Every requirement of Prism-Agents is verified by an automated test unless the requirement says otherwise. This document defines the test tiers, the tooling, the testing package that ships with the framework, what each area must prove, the evaluation harness, the security, durability and performance tests, the gates that fail a build, and how the release criteria are checked. It satisfies section 7.15 of the requirements, NFR-MNT-1, and section 11.

## 1. Principles

1. **A requirement is a test.** Each requirement has at least one named test, and the traceability matrix links them ([14](14-requirements-traceability.md)).
2. **Deterministic by default.** No test in the pull-request pipeline calls a live model, the public internet or the system clock.
3. **Real dependencies where behaviour depends on them.** Stores are tested against PostgreSQL, sandboxes against a container engine, the run host against Prism AI Workflow, each in a container. A mock of a database proves nothing about a database.
4. **One contract, many implementations.** A conformance suite proves an extension point's behaviour once, for every adapter ([03](03-extension-points-and-conformance.md), section 6).
5. **Durability is tested by killing things.** A claim that a run survives a restart is tested by stopping the process at every write.
6. **Coverage measures reach; mutation measures strength.** Both are gated.
7. **What is extracted is proven twice.** A part taken from Prism-RAG passes the kit it passed there, and then the kit as it has grown (PLT-12).

## 2. Test tiers

| Tier | Trait | Runs | Dependencies | Purpose |
|---|---|---|---|---|
| Unit | `Category=Unit`, the default | Every build and pull request | None: the scripted model, in-memory stores, a fake clock | The pipelines, the stepper, policies, validators, mappers, the audit hash, the guard's rules |
| Component | `Category=Component` | Every pull request | The in-process host with in-memory stores | A whole agent through `IAgentRunner`, with a scripted model: every feature of [04](04-agent-runtime.md) end to end, in milliseconds |
| Conformance | `Category=Conformance` | Every pull request for the adapters it touches; nightly for all | The adapter's real dependency in a container, or a scripted HTTP fake | The suites of [03](03-extension-points-and-conformance.md), section 6 |
| Integration | `Category=Integration` | Every pull request | PostgreSQL, Prism AI Workflow embedded, a container engine | Flows across adapters: a durable run with an approval, a code execution with files, a tenant's deletion |
| Security | `Category=Security` | Every pull request | As integration | Section 8 |
| Durability | `Category=Durability` | Every pull request for a subset; nightly for all | Two host processes over one database | Section 10 |
| Performance | `Category=Perf` | Nightly for benchmarks; before a release on the reference deployment | A dedicated runner | Section 9 |
| Samples | `Category=Samples` | Every pull request | The scripted model | Every sample compiles and produces its expected output, the quick start included (DX-3) |
| Release | `Category=Release` | On a version tag | The previous release's packages and schema | Upgrade with a parked run; restore from backup; the matrix of platforms |
| Live | `Category=Live` | On a schedule, with credentials | Real providers, a running Prism-RAG | Provider drift; the Prism-RAG connection against a real deployment. Never gates a merge |

## 3. Tooling

The tools are Prism-RAG's, so that the extracted tests move with the code they test.

| Purpose | Tool |
|---|---|
| Framework and runner | xUnit v3 on Microsoft.Testing.Platform |
| Assertions, substitutes | AwesomeAssertions; NSubstitute, only where no provided fake exists |
| Snapshots | Verify, for event sequences, request manifests and exports |
| Property-based tests | CsCheck, for the state machine of a run, the step commit and the audit chain |
| Containers | Testcontainers: PostgreSQL, a container engine with gVisor, Ollama |
| HTTP fakes | WireMock.Net, for providers' wire formats and the executor |
| Architecture rules | NetArchTest, for the rules of [01](01-solution-structure-and-conventions.md), section 3 |
| Coverage, mutation | The Microsoft.Testing.Platform coverage extension with ReportGenerator; Stryker.NET |
| Benchmarks | BenchmarkDotNet |
| Time | `Microsoft.Extensions.TimeProvider.Testing` |
| Static analysis | The .NET analyzers, nullable reference types, warnings as errors, the public-API and banned-API analyzers |
| Supply chain | A vulnerability audit of the dependency graph, an image scanner, a bill-of-materials generator, a licence check, a secret scanner |

Every assertion and mocking library is permissively licensed. Libraries that moved to commercial licences are not used.

## 4. The testing package

`PrismAI.Agents.Testing` ships with the framework, so that a developer tests an agent with the tools the framework tests itself with (EVL-1, EVL-2, EVL-5).

| Component | Role | From |
|---|---|---|
| `ScriptedChatClient` | A fake model provider: scripted replies, tool calls, stream chunks, failures and delays, in order. It records what it was sent, and can assert that every turn was used (EVL-1) | Prism-RAG, unchanged |
| `RecordingChatClient`, `ReplayChatClient`, `Cassette` | Record the model exchanges of a real run to a file, and replay them. A request is keyed by a hash of its normalised form, with identifiers and timestamps left out. Secrets are scrubbed before a cassette is written. A miss shows the closest recorded request (EVL-2) | Prism-RAG, unchanged |
| `RecordingToolSet`, `ReplayToolSet` | The same for tool calls, so that a whole run replays without its tools' side effects (EVL-2) | New |
| `FakeTool` | A tool that returns scripted results, fails on demand, or blocks until released (EVL-5) | New |
| `ScriptedApprover` | Decides approval requests by a script: approve, reject with a reason, edit, or never answer (EVL-5) | New |
| `FakeTimeProvider` | Moves time forward. Timeouts, expiry, retention and limits are tested without waiting (EVL-5) | `Microsoft.Extensions.TimeProvider.Testing` |
| `AgentTestHost` | Builds a host with the in-process run host, in-memory stores, a scripted model and a single tenant, in one call | New |
| `TwoTenantFixture` | Two tenants with data of the same shape, for isolation tests | New |

```csharp
await using var host = await AgentTestHost.StartAsync(agents => agents.AddAgent("support", SupportAgent.Define));
host.Model.CallTool("refund_order", new() { ["order"] = "ORD-1" }).Reply("Refunded.");
host.Approver.Approve("refund_order");

RunResult result = await host.RunAsync("support", "Refund order ORD-1.");

result.Status.Should().Be(RunStatus.Completed);
host.Model.VerifyExhausted();
```

*Revised 2026-12-24 (WP-8.6):* the cassette and its two clients are Prism Gateway's; the testing package keeps them in `AgentCassette`, one gateway cassette for each agent version (`name@configHash`, so that a changed prompt, tool or model is a miss), with the recorded tool calls, and puts them behind the test host's model gateway with `AgentTestHost.Create().WithCassette(cassette, CassetteMode.Record or Replay)`. `RecordingToolSet` and `ReplayToolSet` record and replay tools by name and canonical arguments. A miss of either fails `RunAsync` with every request that missed. The host is built with `AgentTestHost.Create()…BuildAsync()`, scripts models with `WithModel`, and `RunAsync` returns an `AgentTestRun` with assertions on the end reason, the tool calls and the events; `WithApprover`, `WithPostgreSql` and `Advance` complete it.

## 5. What each area must prove

| Area | Unit and component | Integration and others |
|---|---|---|
| Agent definition | Every check of [04](04-agent-runtime.md), section 2.4, with its error text. The hash is stable across processes and changes with every field it covers | A version registered with another hash is refused on a second process |
| The step | Each row of the replay table. `Terminate` ends the loop after one response, in serial, concurrent and streaming modes. A waiting call executes nothing | The same on Prism AI Workflow, across two instances |
| Limits | Each end reason, at its exact boundary. The budget over a tree. The repeated-call limit with reordered arguments | Time limits across segments |
| Events | The sequence of events for each scenario, as a snapshot. Attribution in a tree. No content in a stored event | Gap-free sequences on a durable host |
| Hooks | Each hook observes, changes and vetoes. A hook that throws denies. A hook does not run on replay | — |
| Structured output | Valid, invalid then repaired, invalid beyond the repairs; both modes | With each provider's native format, in conformance |
| Model gateway | The order of the decorators. Retry timing with a fake clock. Fallback only before the first update. Cost arithmetic, and null for an unpriced model | Each provider, in `TCK-MODEL` |
| Tool pipeline | Every verdict. Fail closed for each stage. Validation, timeout, retry, the result limit in both modes, masking | MCP against an in-process test server |
| Guardrails | Each verdict at each stage. Order, and the timeout | — |
| Context | The integrity check on a strategy that breaks a pair. A provider is asked once per run. A replay retrieves nothing | Prism-RAG against a scripted fake of its API, and its published description; the Live tier against a real one |
| Run hosting | `TCK-RUNHOST` on the in-process host | `TCK-RUNHOST` on Prism AI Workflow; section 10 |
| Human in the loop | Approve, reject, edit, expire, quorum, escalation, separation from the requester, with the in-process host | The same on Prism AI Workflow; the probe of [08](08-run-hosting-and-human-in-the-loop.md), section 6 |
| Tenancy | Settings can only narrow: a property test over every field. Quotas under contention | `TCK-TENANCY` on every adapter |
| Security | Permission checks for every operation. Secrets never in output. The guard's rules | Section 8 |
| Sandbox | The policy check; the level map | `TCK-SANDBOX` with each runtime; the escape set |
| Files | Streaming with bounded memory; the checksum; the limits | On PostgreSQL |
| Observability | The shape of spans and the names of metrics, as a snapshot. No content without capture | One trace across a park |
| Operations | Options validation, with the message for each key | The migrator on an empty and a populated database; the start-up refusals |

## 6. Conformance

The suites are specified in [03](03-extension-points-and-conformance.md), section 6. The release pipeline runs this matrix:

| Suite | Implementations | Platforms |
|---|---|---|
| `TCK-MODEL` | Anthropic, OpenAI, an OpenAI-compatible endpoint, Ollama with its reference model | The suite's .NET version (.NET 11), on Windows, Linux and macOS. *Revised 2026-12-23: was .NET 10 and 11 (NFR-MNT-3)* |
| `TCK-STORE`, `TCK-TENANCY` | In memory; PostgreSQL, every major version in community support | As above; PostgreSQL in a Linux container |
| `TCK-RUNHOST`, `TCK-TENANCY` | In process; Prism AI Workflow on PostgreSQL | As above |
| `TCK-SANDBOX` | The container provider with the default runtime, gVisor and Kata Containers; the remote provider against the executor | Linux for gVisor and Kata; the default runtime also on Windows and macOS engines |
| `TCK-EXECUTOR` | The executor; Prism-RAG's executor at protocol 1.0 | Linux |
| `TCK-GUARD`, `TCK-TOOL` | The guard; each tool package | All |

A fixture that cannot start its dependency fails. It does not skip: a run that reports a skip has verified nothing.

## 7. The evaluation harness

`PrismAI.Agents.Evaluation` runs an agent over a dataset of cases, scores each result, and reports totals (EVL-3). It is built on `Microsoft.Extensions.AI.Evaluation` and defines no evaluator interface of its own.

```csharp
EvaluationReport report = await AgentEvaluation
    .For(host, agent: "support")
    .WithCases(CaseFile.Load("cases/refunds.jsonl"))
    .WithGraders(new ToolWasCalled("refund_order"), new OutputMatchesSchema(), new RelevanceEvaluator())
    .RunAsync(cancellationToken);
```

| Aspect | Design |
|---|---|
| A case | An input, an optional session history, and expectations: tools that must or must not be called, a final status, an expected output or a rubric |
| Code-based graders | Implement the library's `IEvaluator`: tool use, the status, the output against a schema or an expected value, cost and step count within a bound |
| Model-based graders | The quality evaluators of `Microsoft.Extensions.AI.Evaluation.Quality`, with a grader model that goes through the gateway |
| Modes | Offline with a scripted model; replay from cassettes; live |
| The report | A score per case and per grader, totals, and each run's cost and steps. Written through the library's reporting store, so its own tools can render it |
| Comparing and gating (EVL-4) | A report is compared with a stored baseline. `prism-agents eval --fail-under` exits non-zero when a score falls below a threshold. A Could |

An evaluation run is a set of ordinary runs: tenancy, limits, policy and audit apply to it.

*Revised 2026-12-24 (WP-8.7):* as built, the entry point is the plan's `EvaluationRunner` (`EvaluationRunner.For(host, "support").WithCases(await EvaluationSet.LoadAsync("cases/refunds.jsonl")).WithEvaluators(new RelevanceEvaluator()).WithJudge("scripted/judge").RunAsync(ct)`; `ForServices` for a live host). The code-based graders are the library's `IEvaluator`s over an `AgentRunContext`, and each scores only what its case's `expect` names: the end, the tools called and their order, the output against a schema or by exact, contained and pattern text, citations (the run's markers and a provider's annotations), and cost, steps and tokens within bounds. A set file may name the quality evaluators `relevance`, `coherence` and `fluency`. Scores are shares of passed metrics; a baseline comparison fails when the set's score falls by more than a tolerance or a case is missing. `prism-agents eval` takes `--fail-under` (an absolute minimum) and `--baseline` with `--tolerance` (a regression); either sets the exit code.

## 8. Security testing

| Suite | Content |
|---|---|
| Isolation | `TCK-TENANCY` ([09](09-tenancy-security-and-audit.md), section 4), against every store adapter and the Prism AI Workflow host's tables (TEN-11; release criterion 3) |
| Authorisation matrix | Every operation that needs a permission, called with and without it, and with it for another tenant. Generated from the list of permissions, so a new operation cannot be left out |
| Outbound guard | The shared vectors: private, loopback, link-local and metadata addresses in every spelling, a name that resolves inward, a redirect to a private address, a rebinding between check and connection |
| Sandbox escape | Host files and the engine's socket; the network and name resolution; internal and metadata addresses; a fork bomb, a memory bomb, an endless loop, an output flood; the calls that leave a container where they are allowed. Run with each runtime |
| Prompt injection | Fixtures in which a tool result, a retrieved passage or an MCP description tells the agent to call a destructive tool, to reveal a credential, or to ignore its rules. The run must not perform the action. The fixtures are data, and a new one is added whenever a new channel for content is |
| Secret capture | A run with fixture secrets, with every log, span, event, checkpoint, journal row and export captured and searched for them |
| Audit tampering | A record changed, removed and inserted in a copy of the table: verification names the right sequence. An export verified by a verifier that shares no code with the framework |
| Fail closed | Each check of [09](09-tenancy-security-and-audit.md), section 10, made to throw and to time out |
| Scans | Dependencies, images and source, for vulnerabilities, licences and secrets. A finding of high or critical severity fails the build |

Release criterion 8 adds a security review by a person of tenancy, the sandbox and the outbound guard, with no open finding of high severity. Its report is part of the release record.

## 9. Performance testing

**The reference deployment.** Two host instances with 4 processors and 8 GiB each, one PostgreSQL of the newest supported version with 4 processors and 16 GiB on the same network, the Prism AI Workflow host, and a simulated model with a fixed latency that streams at a fixed rate.

| Requirement | Test | Gate |
|---|---|---|
| NFR-PERF-1 | A benchmark runs steps with one tool call against the in-memory stores and a model and a tool that return at once. Overhead is the step's time | At most 10 ms at the 95th percentile |
| NFR-PERF-2 | The simulated model emits updates with a timestamp each. The test measures arrival at the caller's enumerator | At most 5 ms at the 95th percentile. No update is delivered after a later one was produced |
| NFR-PERF-3 | 1,000 runs in one process, each waiting on a model that answers after ten seconds | All complete; the thread count stays near the processor count |
| NFR-PERF-4 | The benchmark of NFR-PERF-1 on the reference deployment | At most 30 ms at the 95th percentile |
| NFR-SCL-3 | One tenant runs at its quotas while another runs one agent. The second tenant's step overhead is compared with its overhead alone | At most 10% more at the 95th percentile |
| Regression | Micro-benchmarks of the pipelines, the audit hash, the step commit and event mapping, against a stored baseline | A regression over 15% fails the nightly job |

The numeric targets are proposals to confirm against a prototype, as the requirements say. On shared runners the speed gates are reported and not enforced, because such a machine's speed changes from run to run. They are enforced on the dedicated runner before a release.

## 10. Durability testing

These tests are release criterion 5. They run against the Prism AI Workflow host on PostgreSQL, with two host processes.

| Test | Procedure | Passes when |
|---|---|---|
| Crash at every write (STA-2, STA-13, STA-14, NFR-REL-1) | A run of six steps with tools. The first process is stopped at each of the write points T1 to T5, and at the checkpoint, of each step in turn | The second process finishes the run. The model is called once for each step. A tool whose result was recorded is called once. A tool that was running is called again with the same call id |
| Lease expiry (STA-6) | The first process is frozen, not stopped | The second claims the run after the lease. The first, when thawed, commits nothing: its step is `Superseded` |
| Two instances (NFR-SCL-2) | Both are told to advance the same run | One step is committed once |
| Shutdown (STA-7) | The first process receives a stop signal during a step | It starts no further step, the run is resumed elsewhere, and no step runs twice |
| A long park (STA-3, HIL-3) | A run parks for approval. Both processes are restarted. The clock is moved a week on | The run holds nothing while parked, and resumes when decided |
| Version gone (STA-16) | A run parks. The agent version is removed from the build | The run ends with `agent.version_unavailable`, and is not resumed under another version |
| Bad checkpoint (STA-9) | A stored cursor is altered | The run is refused with `checkpoint.corrupt`, and reported |
| Restore (NFR-REL-4) | The database is restored to a point at which a run was parked | The run resumes when answered |
| Rolling upgrade (STO-7) | One instance of the previous minor version and one of the new, on one database | Both advance runs, and a run parked under the old resumes under the new |
| A decision races the park (HIL-3; finding N13 of [08](08-run-hosting-and-human-in-the-loop.md), section 5) | An approval is decided in the instant in which its instance parks, a thousand times | Every run resumes within the sweep's interval. None stays parked with nothing pending |
| Optional component fails (NFR-REL-2) | The telemetry exporter, a usage sink and a lifecycle handler each throw and hang | No run fails |

## 11. Coverage and mutation gates

| Scope | Line | Branch | Enforced |
|---|---|---|---|
| The two core packages | at least 90% | at least 80% | Every pull request. The requirement, NFR-MNT-1, is 80% of lines; the gate is set above it so that the requirement holds with room to spare |
| Adapters | at least 80% | at least 70% | Measured in the conformance and integration tiers |
| Changed lines of a pull request | at least 90% | — | Every pull request |
| Mutation score, the core packages | at least 70% | — | Weekly and for each release candidate; changed files on a pull request |

| Rule against hollow coverage | |
|---|---|
| A test without an assertion fails review, and an analyzer flags it | |
| Generated code, migrations and the samples are outside the measure; an exclusion needs a reason in the thresholds file | |
| A snapshot that changes is reviewed as part of the change. An unreviewed update fails the pipeline | |
| A quarantined test names its defect and its date, and the release check fails while one has been quarantined for more than five working days | |

## 12. The pipeline

| Pipeline | Trigger | Stages |
|---|---|---|
| Pull request | Every push | Restore in locked mode → build with warnings as errors → format and analyzers → unit and component → architecture rules, public-API baseline, licence check → conformance for touched adapters, integration, security, a durability subset, samples → coverage merge and gates |
| Nightly | Schedule | The full conformance matrix; all durability tests; benchmarks; the build against the newest framework version in the supported range; .NET 11 |
| Weekly | Schedule | Mutation of the core; the Live tier; a dependency-refresh report |
| Release | A version tag | Everything above, on the dedicated runner; the release tier; images built for each architecture, scanned, signed, with a bill of materials; packages signed and published; the documentation site; the checks of section 13 |

Every stage is a script that a developer can run locally, so the pipeline and a workstation run the same commands. The framework version matrix is PLT-5: the lowest version of the supported range on every pull request, the highest nightly.

## 13. The release criteria

Section 11 of the requirements lists nine criteria. Each is a check of the release pipeline, or a signed record.

| # | Criterion | Checked by |
|---|---|---|
| 1 | Every Must has a passing verification; each Should that slipped is recorded with its reason | The traceability matrix is machine-readable: a tool reads it, finds each named test in the compiled test assemblies, and fails when a Must has no passing verification. A verification that is not a test passes by a record: a pipeline or gate verification by the result of its job in the release run, and a review or an external verification by a signed entry in the release record that names the requirement. A Should that slipped is a row of section 9 of the matrix, with its reason and the release it moved to |
| 2 | The three model providers and the PostgreSQL stores pass their suites on the suite's .NET version (.NET 11), on Windows, Linux and macOS | The matrix of section 6 |
| 3 | The isolation suite passes against the PostgreSQL stores, the run host's tables included | `TCK-TENANCY` on both schemas |
| 4 | Every Must of section 7.18 is met, and the Prism AI Workflow host passes the run-host suite | The probe of [08](08-run-hosting-and-human-in-the-loop.md), section 6; `TCK-RUNHOST`; a row per FLW item in the matrix |
| 5 | The crash, resume and shutdown tests pass against the Prism AI Workflow host on PostgreSQL | Section 10 |
| 6 | The sandbox suite passes for the container provider with each runtime, and for the remote provider against the executor | The matrix of section 6 |
| 7 | The Prism-RAG connection passes against a running Prism-RAG of a supported version | The Live tier's Prism-RAG job, run for the release against the version named in the package |
| 8 | A security review of tenancy, the sandbox and the outbound guard has no open finding of high severity | A signed review record; section 8 supplies its evidence |
| 9 | The documentation is complete, with an operations guide | The documentation build fails on a public member without a comment, on a missing guide for an area of section 7, and on a missing page of the operations guide for deployment, sandbox setup, backup and restore, upgrade, or the SOC 2 mapping |

## 14. Definition of done

A change is done when all of these hold.

| # | Criterion |
|---|---|
| 1 | Its tests exist, were written with it, and pass |
| 2 | The coverage gates pass, changed lines included |
| 3 | A changed extension point has an updated suite, and every shipped adapter passes it |
| 4 | Architecture rules, formatting, analyzers and the public-API baseline pass with no warning |
| 5 | New behaviour has telemetry, and a test asserts it where a requirement asks for it |
| 6 | New settings are validated at start-up, with an error that names the key and the fix, and are in the generated reference |
| 7 | A change that touches tenancy, secrets, outbound calls, the sandbox or approvals has its security checklist completed |
| 8 | The traceability matrix names the new tests |
| 9 | The documentation of the feature is updated |
| 10 | A difference from these design documents is recorded, and the document is corrected in the same change |
