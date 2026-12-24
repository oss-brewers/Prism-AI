# Run hosts

The run host is what advances runs: it starts a run, runs its steps one after another, parks it while it waits for a person, resumes it
when they answer, and suspends, resumes and cancels it. Your code talks to `IAgentRunner`, `RunHandle` and `IRunControl`, which are the same
whichever host you use. You choose the host when you compose the application.

| | In-process host | Prism AI Workflow host |
|---|---|---|
| Package | `PrismAI.Agents` (the default) | `PrismAI.Agents.PrismWorkflow` |
| Where a run lives | A task in your process, its status and events in memory | An instance of Prism AI Workflow, in PostgreSQL |
| A restart | Runs that have not ended end with `host.lost` | Runs continue from their last committed step, on any instance |
| Waiting for a person | Holds nothing but memory; lost with the process | Holds nothing at all; lasts days, survives restarts and upgrades |
| Instances | One process | Any number, sharing the database |
| Approval queue (`IApprovalQueue`) | Not kept: decide from events, or with the run's id | Kept: list and decide pending approvals from any process |
| Use it for | Development, tests, interactive tools, short runs that can be lost | Production |

Both journal every step before the next one, so a crash inside a step loses no committed work, and neither re-runs a tool call whose result
is in the journal.

## The in-process host

It needs nothing: `AddPrismAgents` registers it.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/RunHosts.cs#in-process -->
```csharp
// The in-process host is the default: nothing to add.
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant());
```

When the process stops, it starts no new step, lets the step in flight commit until the shutdown deadline, and ends the runs that cannot
continue with `host.lost`. Its settings — the size of the event log of a run, how long a finished run's events are kept, retries — are
under `Prism:Agents:RunHost:InProcess` ([the configuration reference](../operations/configuration.md)).

## The Prism AI Workflow host

Each run is an instance of Prism AI Workflow, embedded in your own process, advanced one journalled step at a time. A run that waits holds
no lease and no thread; when it is answered, any instance of the deployment resumes it from its checkpoint.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/RunHosts.cs#durable -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddPostgreSqlStores(builder.Configuration)
    .UsePrismWorkflowHost(builder.Configuration, host => host
        .ConfigureServices(workflowStores)
        .RunBackgroundServices(RunHostRole.All));
```

`ConfigureServices` registers what you want on Prism AI Workflow itself, usually its PostgreSQL stores and messaging
(`AddPostgreSqlStores`, `AddPostgreSqlMessaging` of Prism AI Workflow's packages). Give `prism-agents migrate` Prism AI Workflow's schema
too, with `MigrateSchemaWith` ([the database](../operations/database.md)). The [DurableApprovals sample](../../samples/DurableApprovals) is a
complete host: one process parks a run and stops, a second decides it and finishes it.

### Roles

A process chooses what it does with `RunBackgroundServices`:

| Role | Starts and controls runs | Executes runs (dispatcher, approval expiry, projections) | Runs retention, the reaper and the sweeps |
|---|---|---|---|
| `All` | yes | yes | yes |
| `Starter` | yes | no | no |
| `Worker` | no | yes | yes |

A web application that only starts runs can be a `Starter` and leave execution to `Worker` processes; any number of workers may run, since
work that must happen once runs under a database lock. [Deployment](../operations/deployment.md) shows the shapes, and
[upgrade](../operations/upgrade.md) how to roll a new build through them. On shutdown a process accepts no further start, lets the step in
flight commit within `Prism:Agents:RunHost:PrismWorkflow:DrainGrace` (20 seconds), and leaves every run resumable.

### Versions across builds

A run resumes only under the agent version it started with. While two builds run side by side, a run whose version one build does not hold
is left for the other; a version that no instance has reported for `Prism:Agents:RunHost:VersionGrace` (15 minutes) is gone, and its runs
end with `agent.version_unavailable`.

## Starting a run

`RunAsync` starts a run and waits for its result. `StartAsync` returns a handle at once:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/RunHosts.cs#handle -->
```csharp
var handle = await runner.StartAsync(new RunRequest
{
    Agent = "support",
    Input = [new(ChatRole.User, "Summarise last month's tickets.")],
    IdempotencyKey = "summary-2026-11",
}, ct);

// Later, or in another request: attach to the run by its id and read its events from a sequence.
var again = await runner.AttachAsync(handle.Tenant, handle.Id, ct);
await foreach (var e in again.ReadEventsAsync(afterSequence: 0, ct))
{
    Console.WriteLine($"{e.Sequence} {e.Type}");
}

var result = await again.WaitAsync(ct);
```

- `IdempotencyKey` makes a retried start return the first run instead of starting a second; a different request under the same key is
  refused with `run.idempotency_conflict`.
- `AttachAsync` finds a run by its id from any request or, with the durable host, any instance.
- A start is admitted before anything runs: the tenant is resolved, its quotas checked, the agent and its version found, the limits checked.
  A refusal is an error with a code; nothing is created.

## Events and streaming

A run emits events: `RunStartedEvent`, `StepStartedEvent`, `ContentDeltaEvent` as the model writes, `ToolStartedEvent` and
`ToolCompletedEvent`, `ApprovalRequestedEvent`, `InputRequestedEvent`, `GuardrailVerdictEvent`, `DelegationStartedEvent`, `HandoffEvent`,
`RunSuspendedEvent`, `RunResumedEvent`, `RunEndedEvent` with the status, usage and cost, and others. `RunStreamingAsync` starts a run and
yields its events:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/RunHosts.cs#stream -->
```csharp
await foreach (var e in runner.RunStreamingAsync(new RunRequest
{
    Agent = "support",
    Input = [new(ChatRole.User, "Where is order 42?")],
}, ct))
{
    switch (e)
    {
        case ContentDeltaEvent delta:
            Console.Write(delta.Text);
            break;
        case ToolStartedEvent tool:
            Console.WriteLine($"[calling {tool.Tool}]");
            break;
        case RunEndedEvent ended:
            Console.WriteLine($"[{ended.Status}, {ended.Usage.TotalTokens} tokens, cost {ended.Cost} {ended.Currency}]");
            break;
    }
}
```

A stored event has a sequence number, and `ReadEventsAsync(afterSequence)` reads from any point, so a client that disconnects reconnects
where it left off. A text delta is transient: it is sent as it arrives, has no sequence and is not kept. The in-process host keeps a bounded
log of each run's events; a reader that asks for events it no longer holds receives an `EventsDroppedEvent` naming the sequences it missed.
Events carry identifiers and hashes, never tool arguments or results, which are in the journal. A client that stops reading detaches; it
does not cancel the run. Over HTTP the same events are server-sent events ([the HTTP interface](../operations/http-api.md)).

## Controlling a run

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/RunHosts.cs#control -->
```csharp
await control.SuspendAsync(caller, run, "Paused for maintenance.", ct);   // needs runs.suspend
await control.ResumeAsync(caller, run, "Maintenance done.", ct);          // needs runs.suspend
await control.CancelAsync(caller, run, "No longer needed.", ct);          // needs runs.cancel
```

`IRunControl` acts for a caller, whose permissions it checks ([permissions](../reference/permissions.md)). Suspend lets the step in flight
finish, then starts no other until the run is resumed; cancel ends the run `Cancelled`. Suspending a tenant suspends its runs
([tenancy](../security/tenancy.md)). `IRunReader` reads runs, their steps, tool calls and events for a caller, the same way.

## See also

- [Approvals and questions](approvals-and-questions.md): what a parked run waits for.
- [Sessions](sessions.md): runs that continue a conversation.
- [Deployment](../operations/deployment.md) and [the database](../operations/database.md).
