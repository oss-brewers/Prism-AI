using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Prism.Agents;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Studio.Canvas;
using Prism.Studio.Planes;
using AgentsRunId = Prism.Agents.RunId;
using AgentsSessionId = Prism.Agents.SessionId;
using ComponentAuditRange = Prism.Agents.Storage.AuditRange;
using StudioApprovalDecision = Prism.Studio.Planes.ApprovalDecision;
using StudioAuditRange = Prism.Studio.Planes.AuditRange;
using StudioAuditVerification = Prism.Studio.Planes.AuditVerification;

namespace Prism.Studio.Planes.InProcess;

/// <summary>The services of Prism-Agents the agent plane uses, so that the plane's constructor stays small.</summary>
public sealed record AgentServices(
    ITenantAdministration Tenants,
    IAgentRunner Runner,
    IRunHost Host,
    IRunControl Control,
    IRunReader Reader,
    IAuditWriter AuditWriter,
    IAuditReader AuditReader,
    IEnumerable<ISandboxProvider> Sandboxes)
{
    /// <summary>Prism-Agents' MCP connections, where the host added its MCP tools (<c>AddMcpTools</c>); null where it did not.</summary>
    public Prism.Agents.Mcp.McpConnectionPool? Mcp { get; init; }
}

/// <summary>The agent plane bound to Prism-Agents in this process (L06, section 3.2). Every call is made as the principal's caller, so that
/// Prism-Agents authorises it and keeps it to the workspace's tenant.</summary>
public sealed class InProcessAgentPlane(AgentServices agents, TimeProvider time, ComponentHealth? health = null) : IAgentPlane
{
    private const string Name = ComponentPermissions.Agents;

    /// <summary>The idle limit of a sandbox acquired for one probe or one run.</summary>
    public static readonly TimeSpan SandboxIdleLimit = TimeSpan.FromMinutes(1);

    /// <inheritdoc />
    public string Component => Name;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ComponentHealth.CheckAsync(health, Name, typeof(IAgentRunner), ComponentHealth.OwnedByAgents, ct);

    private static ClaimsPrincipal Caller(Principal by) => ComponentCallers.For(by, Name);

    private static TenantId Tenant(Principal by) => new(by.Workspace.Value);

    private static AgentsRunId Run(RunId run) => new(run.Value);

    /// <inheritdoc />
    public ValueTask EnsureTenantAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (await TryReadAsync(by, ct) is not null)
        {
            return;
        }

        try
        {
            await agents.Tenants.CreateAsync(Caller(by), Tenant(by), new NewTenant { DisplayName = by.Workspace.Value, CreatedAt = time.GetUtcNow() }, ct);
        }
        catch (AgentException exception) when (exception.Error.Kind == Agents.ErrorKind.Conflict)
        {
            // Another call made it first.
        }
    });

    private async ValueTask<TenantSettingsVersion?> TryReadAsync(Principal by, CancellationToken ct)
    {
        try
        {
            return await agents.Tenants.ReadSettingsAsync(Caller(by), Tenant(by), version: null, ct);
        }
        catch (AgentException exception) when (exception.Error.Kind == Agents.ErrorKind.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> GetTenantSettingsAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        await TryReadAsync(by, ct) is { } current
            ? new Versioned<AgentTenantSettings>(ToStudio(current.Settings), current.Version)
            : new Versioned<AgentTenantSettings>(ToStudio(new TenantSettings()), 0));

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> UpdateTenantSettingsAsync(Principal by, AgentTenantSettings settings, int expectedVersion, CancellationToken ct) =>
        PlaneErrors.Call(Name, async () =>
        {
            ArgumentNullException.ThrowIfNull(settings);
            var current = await TryReadAsync(by, ct);
            var written = await agents.Tenants.UpdateSettingsAsync(Caller(by), Tenant(by), Merge(settings, current?.Settings ?? new TenantSettings()), expectedVersion, ct);
            return new Versioned<AgentTenantSettings>(ToStudio(written.Settings), written.Version);
        });

    /// <inheritdoc />
    public ValueTask UpdateApprovalPolicyAsync(Principal by, AgentApprovalPolicy policy, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(policy);
        await agents.Tenants.UpdateApprovalPolicyAsync(Caller(by), Tenant(by), ToComponent(policy), ct);
    });

    /// <inheritdoc />
    public ValueTask<AgentRunStarted> StartRunAsync(Principal by, AgentRunStart start, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(start);
        var handle = await agents.Runner.StartAsync(new RunRequest
        {
            Agent = start.Agent,
            AgentVersion = start.Version,
            Input = start.Input,
            Session = start.Session is null ? null : AgentsSessionId.Parse(start.Session),
            Run = Run(start.Run),
            IdempotencyKey = start.IdempotencyKey,
            Caller = Caller(by),
            Tenant = Tenant(by),
            User = start.User is null ? null : new RunPrincipal(UserId.Parse(start.User)),
            // Only the limits Studio narrows are passed: the agent's own stand for the rest.
            Limits = start.Limits is null ? null : ToComponent(start.Limits, RunLimits.Default),
            Mode = start.Detached ? RunStartMode.Detached : RunStartMode.Interactive,
            DryRun = start.DryRun,
            WhenSessionBusy = SessionBusyBehavior.Refuse,
            UserTokens = start.UserTokens,
            Metadata = start.Metadata,
        }, ct);
        return new AgentRunStarted(start.Run, handle.Session.Value);
    });

    /// <inheritdoc />
    public ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (await agents.Reader.GetAsync(Caller(by), Run(run), ct) is not { } record)
        {
            return null;
        }

        var state = await agents.Host.GetStateAsync(Tenant(by), Run(run), ct);
        return (AgentRunInfo?)new AgentRunInfo(run, record.Status.ToString(), record.StatusAt, state?.LastSequence ?? record.ProjectedSequence)
        {
            Pending = state is null ? [] : state.Pending.Select(p => ToStudio(p, run, state.StatusAt)).ToList(),
            Output = record.Output,
            StructuredOutput = record.StructuredOutput,
            Cost = record.Cost,
        };
    });

    /// <inheritdoc />
    public ValueTask<AgentRunRecord?> GetRunRecordAsync(Principal by, RunId run, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (await agents.Reader.GetAsync(Caller(by), Run(run), ct) is not { } record)
        {
            return null;
        }

        var calls = await agents.Reader.ReadToolCallsAsync(Caller(by), Run(run), ct);
        IReadOnlyList<AgentSourceRecord> sources = [];
        if (record.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled)
        {
            try
            {
                var result = await agents.Reader.GetResultAsync(Caller(by), Run(run), ct);
                sources = result is null ? [] : [.. result.Sources.Select(s => new AgentSourceRecord(s.Number, s.Document)
                {
                    Dataset = s.Dataset, DocumentName = s.DocumentName, Pages = [.. s.Pages], Score = s.Score, Step = s.Step, Origin = s.Origin, Chunk = s.Chunk, Positions = s.Positions,
                })];
            }
            catch (AgentException failure) when (failure.Error.Code == "run.not_ended")
            {
                // Ended in the record and not yet in the journal: the passages come with the next read.
            }
        }

        return (AgentRunRecord?)new AgentRunRecord(run, record.AgentName, record.Status.ToString())
        {
            AgentVersion = record.AgentVersion,
            ParentRun = record.ParentRun is { } parent ? new RunId(parent.Value) : null,
            ToolCalls = [.. calls.Select(c => new AgentToolCallRecord(c.Step, c.CallId, c.Tool)
            {
                Arguments = c.EffectiveArguments ?? c.Arguments, Result = c.Result, State = c.State.ToString(), Attempts = c.Attempts, ErrorCode = c.ErrorCode,
                Verdict = c.Verdict.ToString(), StartedAt = c.StartedAt, CompletedAt = c.CompletedAt,
            })],
            Sources = sources,
            Error = record.Error is { } error
                ? new AgentRunError(error.Code, error.Message, error.Retryable)
                {
                    Metadata = error.Metadata?.Where(m => m.Value is not null).ToDictionary(m => m.Key, m => Convert.ToString(m.Value, System.Globalization.CultureInfo.InvariantCulture)!, StringComparer.Ordinal)
                               ?? new Dictionary<string, string>(),
                }
                : null,
            DryRun = record.DryRun,
            TraceParent = record.TraceParent,
            InputTokens = record.InputTokens,
            OutputTokens = record.OutputTokens,
            Cost = record.Cost,
            Currency = record.Currency,
            StartedAt = record.StartedAt ?? record.CreatedAt,
            FinishedAt = record.FinishedAt,
        };
    });

    /// <inheritdoc />
    public IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree, CancellationToken ct) =>
        PlaneErrors.Stream(Name, ReadEventsCoreAsync(by, run, afterSequence, follow, includeTree, ct), ct);

    private async IAsyncEnumerable<ComponentEvent> ReadEventsCoreAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree, [EnumeratorCancellation] CancellationToken ct)
    {
        IAsyncEnumerable<RunEvent> events;
        if (includeTree)
        {
            // The tree is read through the run's handle, which the reader does not offer: the run is read first as the caller, so that a run of
            // another workspace, or one the caller may not read, is refused as the reader refuses it. The handle's stream follows the tree.
            if (await agents.Reader.GetAsync(Caller(by), Run(run), ct) is null)
            {
                throw PlaneErrors.NotFound("run");
            }

            var handle = await agents.Runner.AttachAsync(Tenant(by), Run(run), ct);
            events = handle.ReadEventsAsync(afterSequence, includeTree: true, ct);
        }
        else
        {
            events = agents.Reader.ReadEventsAsync(Caller(by), Run(run), afterSequence, follow, ct);
        }

        await foreach (var item in events.WithCancellation(ct))
        {
            yield return ToStudio(item);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        (await GetRunAsync(by, run, ct) ?? throw PlaneErrors.NotFound("run")).Pending);

    /// <inheritdoc />
    public ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement answer, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Control.AnswerAsync(Caller(by), Run(run), requestId, answer, ct));

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, RunId run, string requestId, StudioApprovalDecision decision, CancellationToken ct) => PlaneErrors.Call(Name, () =>
    {
        ArgumentNullException.ThrowIfNull(decision);
        var outcome = decision.Verdict switch
        {
            ApprovalVerdict.Approve => ApprovalOutcome.Approve(decision.DecidedBy, decision.Reason),
            ApprovalVerdict.Reject => ApprovalOutcome.Reject(decision.DecidedBy, decision.Reason),
            _ => ApprovalOutcome.ApproveWithEdit(decision.DecidedBy, decision.Modified ?? throw PlaneErrors.Invalid(
                "An approval with modification carries the modified arguments."), decision.Reason),
        };

        // The decider's groups reach Prism-Agents as the caller's group claims, which its assignee check reads.
        return agents.Control.DecideAsync(Caller(by), Run(run), requestId, outcome, ct);
    });

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Control.CancelAsync(Caller(by), Run(run), reason, ct));

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Control.SuspendAsync(Caller(by), Run(run), reason, ct));

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Control.ResumeAsync(Caller(by), Run(run), reason, ct));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        var runs = new List<AgentsRunId>();
        if (query.Run is { } one)
        {
            runs.Add(Run(one));
        }
        else
        {
            foreach (var status in new[] { RunStatus.WaitingForApproval, RunStatus.WaitingForInput })
            {
                var page = await agents.Reader.ListAsync(Caller(by), new RunQuery { Status = status, Limit = Math.Clamp(query.Limit, 1, Page<RunRecord>.MaxSize) }, ct);
                runs.AddRange(page.Items.Select(r => r.Id));
            }
        }

        var items = new List<PendingItem>();
        foreach (var run in runs)
        {
            // The reader is asked first, so that the caller's permission and the workspace are checked by Prism-Agents.
            if (await agents.Reader.GetAsync(Caller(by), run, ct) is null || await agents.Host.GetStateAsync(Tenant(by), run, ct) is not { } state)
            {
                continue;
            }

            items.AddRange(state.Pending.Select(p => ToStudio(p, new RunId(run.Value), state.StatusAt))
                .Where(p => query.Assignees is null || p.Assignees.Count == 0 || p.Assignees.Intersect(query.Assignees, StringComparer.Ordinal).Any()));
        }

        return (IReadOnlyList<PendingItem>)items.OrderBy(i => i.RaisedAt).Take(query.Limit).ToList();
    });

    /// <inheritdoc />
    public ValueTask WriteAuditAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(entry);
        await agents.AuditWriter.WriteAsync(workspace is { } ws ? new TenantId(ws.Value) : TenantId.System, new AuditRecordDraft
        {
            ActorKind = entry.ActorKind,
            ActorId = entry.ActorId,
            Action = entry.Action,
            TargetKind = entry.TargetKind,
            TargetId = entry.TargetId,
            Outcome = entry.Outcome,
            Run = entry.Run is { } run ? Run(run) : null,
            TraceId = entry.TraceId,
            Details = entry.Details,
            At = entry.At,
        }, ct);
    });

    /// <inheritdoc />
    public ValueTask<AuditPage> QueryAuditAsync(Principal by, AuditQuery query, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        var range = ToComponent(query);
        var records = query.System ? agents.AuditReader.ReadSystemAsync(Caller(by), range, ct) : agents.AuditReader.ReadAsync(Caller(by), Tenant(by), range, ct);
        var page = new List<AuditRecordView>();
        long? next = null;
        await foreach (var record in records.WithCancellation(ct))
        {
            if (page.Count == query.Limit)
            {
                next = record.Sequence;
                break;
            }

            page.Add(new AuditRecordView(
                new AuditEntry(record.ActorKind, record.ActorId, record.Action, record.TargetKind, record.TargetId, record.Outcome, record.At)
                {
                    Run = record.Run is { } run ? new RunId(run.Value) : null,
                    TraceId = record.TraceId,
                    Details = record.Details,
                },
                record.Sequence, record.Id, record.Hash));
        }

        return new AuditPage(page, next);
    });

    /// <inheritdoc />
    public ValueTask<StudioAuditVerification> VerifyAuditAsync(Principal by, StudioAuditRange range, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(range);
        var verification = range.System
            ? await agents.AuditReader.VerifySystemAsync(Caller(by), ToComponent(range), ct)
            : await agents.AuditReader.VerifyAsync(Caller(by), Tenant(by), ToComponent(range), ct);
        return new StudioAuditVerification(verification.Intact, verification.Checked) { FirstBrokenSequence = verification.FirstBrokenSequence, Reason = verification.Reason };
    });

    /// <inheritdoc />
    public ValueTask ExportAuditAsync(Principal by, StudioAuditRange range, Stream destination, CancellationToken ct) => PlaneErrors.Call(Name, () =>
    {
        ArgumentNullException.ThrowIfNull(range);
        return range.System
            ? agents.AuditReader.ExportSystemAsync(Caller(by), ToComponent(range), destination, ct)
            : agents.AuditReader.ExportAsync(Caller(by), Tenant(by), ToComponent(range), destination, ct);
    });

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteSessionAsync(Principal by, string agentSession, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        new OperationRef(Name, (await agents.Tenants.DeleteSessionAsync(Caller(by), Tenant(by), AgentsSessionId.Parse(agentSession), ct)).Value));

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteUserDataAsync(Principal by, string subject, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        new OperationRef(Name, (await agents.Tenants.DeleteUserDataAsync(Caller(by), Tenant(by), UserId.Parse(subject), ct)).Value));

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteTenantAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        new OperationRef(Name, (await agents.Tenants.RequestDeletionAsync(Caller(by), Tenant(by), ct)).Value));

    /// <inheritdoc />
    public ValueTask SuspendTenantAsync(Principal by, string reason, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Tenants.SuspendAsync(Caller(by), Tenant(by), reason, ct));

    /// <inheritdoc />
    public ValueTask ResumeTenantAsync(Principal by, CancellationToken ct) =>
        PlaneErrors.Call(Name, () => agents.Tenants.ResumeAsync(Caller(by), Tenant(by), ct));

    /// <inheritdoc />
    public ValueTask<OperationRef?> GetOperationAsync(Principal by, string operation, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        OperationId.TryParse(operation, out var id) && await agents.Tenants.GetOperationAsync(Caller(by), Tenant(by), id, ct) is { } record
            ? new OperationRef(Name, operation) { State = record.State.ToString() }
            : null);

    /// <inheritdoc />
    public ValueTask<SandboxProbeResult> ProbeSandboxAsync(Principal by, Plans.SandboxPlan sandbox, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        var provider = Provider();
        var isolation = await provider.ProbeIsolationAsync(ct);
        var health = await provider.CheckHealthAsync(ct);
        var wanted = ParseIsolation(sandbox.Isolation);
        var satisfies = SandboxIsolationLevels.Satisfies(isolation, wanted);
        return new SandboxProbeResult(isolation.ToString(), health.Healthy && satisfies)
        {
            Detail = satisfies ? health.Description : $"The provider gives {isolation}; the profile needs {wanted}.",
        };
    });

    /// <inheritdoc />
    public ValueTask<SandboxRunResult> RunInSandboxAsync(Principal by, Plans.SandboxPlan sandbox, SandboxRunRequest request, CancellationToken ct) =>
        PlaneErrors.Call(Name, async () =>
        {
            ArgumentNullException.ThrowIfNull(sandbox);
            ArgumentNullException.ThrowIfNull(request);
            var limits = sandbox.Limits.ValueKind == JsonValueKind.Object && sandbox.Limits.EnumerateObject().Any()
                ? sandbox.Limits.Deserialize<SandboxLimits>(Plans.PlanJson.Options) ?? SandboxLimits.Default
                : SandboxLimits.Default;
            var network = sandbox.AllowedDestinations.Count == 0
                ? SandboxNetwork.None
                : new SandboxNetwork { Destinations = sandbox.AllowedDestinations.Select(ParseDestination).ToList() };
            await using var box = await Provider().AcquireAsync(
                new SandboxSpec(Tenant(by), AgentsSessionId.New(time), request.Language, ParseIsolation(sandbox.Isolation), limits, network, SandboxIdleLimit), ct);
            var execution = await box.ExecuteAsync(new SandboxRequest(request.Language, request.Code) { Inputs = request.Inputs, TimeLimit = request.TimeLimit }, ct);
            return new SandboxRunResult(execution.ExitCode, execution.StandardOutput, execution.StandardError)
            {
                Result = execution.Result,
                Duration = execution.Duration,
                TimedOut = execution.TimedOut,
                OutputTruncated = execution.OutputTruncated,
            };
        });

    /// <inheritdoc />
    public ValueTask<McpToolList> ListMcpToolsAsync(Principal by, AgentMcpServer server, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(server);
        var pool = agents.Mcp
                   ?? throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "Prism-Agents has no MCP client in this process: the host adds its MCP tools (AddMcpTools)."));

        // Read as the tenant would be at run time, with no pin and the lowest risk, so that every tool is described and each one's risk is what
        // its own annotations claim; the hash is Prism-Agents' own, the value a plan's pin is compared with.
        var registration = Prism.Agents.Mcp.TenantMcpServers.Registration(new TenantMcpServer
        {
            Name = server.Name,
            Url = server.Url,
            Headers = server.Headers,
            DefaultRisk = ToolRisk.ReadOnly,
        });
        Prism.Agents.Mcp.McpToolProvider provider;
        try
        {
            provider = await Prism.Agents.Mcp.McpToolProvider.CreateAsync(registration, pool, Tenant(by), ct);
        }
        catch (TransientPortException unreachable)
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The MCP server '{server.Name}' did not answer: {unreachable.Message}"), unreachable);
        }

        return new McpToolList(provider.ToolsHash, [.. provider.Describe().Select(d => McpTool(server.Name, d))]);
    });

    // A tool as Prism-Agents describes it to a model: offered as <server>__<tool>, its description in a block after a line that says it is the
    // server's. The server's own name and text are read back from that description; where its form is not the one expected, the offered name
    // without the prefix and the whole description stand in.
    internal static McpToolInfo McpTool(string server, ToolDescriptor descriptor)
    {
        var name = descriptor.Name.StartsWith(server + "__", StringComparison.Ordinal) ? descriptor.Name[(server.Length + 2)..] : descriptor.Name;
        var description = descriptor.Description;
        const string Head = "The tool '";
        var tail = $"' of the MCP server '{server}'. ";
        const string Open = "<mcp-tool-description>\n", Close = "\n</mcp-tool-description>";
        var named = descriptor.Description.StartsWith(Head, StringComparison.Ordinal) ? descriptor.Description.IndexOf(tail, Head.Length, StringComparison.Ordinal) : -1;
        var open = descriptor.Description.IndexOf(Open, StringComparison.Ordinal);
        var close = descriptor.Description.LastIndexOf(Close, StringComparison.Ordinal);
        if (named > 0 && open > named && close >= open + Open.Length)
        {
            name = descriptor.Description[Head.Length..named];
            description = descriptor.Description[(open + Open.Length)..close];
            if (description == "(none)")
            {
                description = null;
            }
        }

        return new McpToolInfo(name, descriptor.Risk.ToString()) { Description = description, InputSchema = descriptor.ParameterSchema.Clone() };
    }

    private ISandboxProvider Provider() => agents.Sandboxes.FirstOrDefault()
        ?? throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "No sandbox provider is registered with Prism-Agents."));

    private static SandboxIsolation ParseIsolation(string isolation) => Enum.TryParse<SandboxIsolation>(isolation, ignoreCase: true, out var value)
        ? value
        : throw PlaneErrors.Invalid($"'{isolation}' is not a sandbox isolation.");

    private static SandboxDestination ParseDestination(string destination) => SandboxDestination.TryParse(destination, out var parsed)
        ? parsed
        : throw PlaneErrors.Invalid($"'{destination}' is not a destination: host:port.");

    private static ComponentAuditRange ToComponent(StudioAuditRange range) => new()
    {
        FromSequence = range.FromSequence,
        ToSequence = range.ToSequence,
        Action = range.Action,
        Run = range.Run is { } run ? Run(run) : null,
    };

    /// <summary>The serializer options of an event's payload: Prism-Agents' own wire form (Web defaults, Microsoft.Extensions.AI's types, enumerations as
    /// camel-case strings, nulls left out).</summary>
    internal static readonly JsonSerializerOptions EventJson = CreateEventJson();

    private static JsonSerializerOptions CreateEventJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                Microsoft.Extensions.AI.AIJsonUtilities.DefaultOptions.TypeInfoResolver, new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()),
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly();
        return options;
    }

    internal static ComponentEvent ToStudio(RunEvent item) =>
        new(item.IsTransient ? null : item.Sequence, item.Type, item.At, JsonSerializer.SerializeToElement(item, item.GetType(), EventJson)) { Run = new RunId(item.Run.Value) };

    internal static PendingItem ToStudio(PendingRequest pending, RunId run, DateTimeOffset raisedAt)
    {
        var request = new Dictionary<string, object?>
        {
            ["step"] = pending.Step,
            ["callId"] = pending.CallId,
            ["tool"] = pending.Tool,
            ["question"] = pending.Question,
            ["answerSchema"] = pending.AnswerSchema,
            ["subject"] = pending.Approval?.Subject,
            ["reason"] = pending.Approval?.Reason,
        };
        return new PendingItem(pending.RequestId, pending.Kind == PendingRequestKind.Approval ? PendingKind.ToolApproval : PendingKind.Question,
            pending.Run is { } child ? new RunId(child.Value) : run, Name)
        {
            Request = JsonSerializer.SerializeToElement(request.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value), EventJson),
            Assignees = pending.Approval?.Approvers.Assignees ?? [],
            RaisedAt = raisedAt,
            ExpiresAt = pending.ExpiresAt ?? pending.Approval?.ExpiresAt,
            Policy = pending.Approval?.Rule,
            RequiredApprovers = pending.Approval?.Approvers.RequiredApprovers ?? 1,
        };
    }

    internal static AgentTenantSettings ToStudio(TenantSettings settings) => new()
    {
        LimitCeiling = settings.LimitCeiling is { } ceiling ? ToStudio(ceiling) : null,
        Tools = new AgentToolPolicy
        {
            Allowed = settings.Tools.Allowed,
            MaxRisk = settings.Tools.MaxRisk.ToString(),
            HostedTools = settings.Tools.HostedTools.Select(h => h.ToString()).ToList(),
            McpServers = settings.Tools.McpServers.Select(m => new AgentMcpServer(m.Name, m.Url)
            {
                Headers = m.Headers,
                DefaultRisk = m.DefaultRisk.ToString(),
                AllowedTools = m.AllowedTools,
                PinnedToolsHash = m.PinnedToolsHash,
            }).ToList(),
            HttpFetchHosts = settings.Tools.HttpFetchHosts,
        },
        CaptureContent = settings.CaptureContent,
        Sandbox = new AgentSandboxPolicy
        {
            MinimumIsolation = settings.Sandbox.MinimumIsolation?.ToString(),
            Processors = settings.Sandbox.Limits?.Processors,
            MemoryBytes = settings.Sandbox.Limits?.MemoryBytes,
            WallClock = settings.Sandbox.Limits?.WallClock,
            OutputBytes = settings.Sandbox.Limits?.OutputBytes,
            NetworkDestinations = settings.Sandbox.NetworkDestinations?.Select(d => $"{d.Host}:{d.Port}").ToList(),
        },
        Retention = new AgentRetention(settings.Retention.Runs, settings.Retention.Sessions),
        Approvals = new AgentApprovalPolicy
        {
            Rules = settings.Approvals.Rules.Select(r => new AgentApprovalRule(r.Subject)
            {
                Mode = r.Mode.ToString(),
                Assignees = r.Assignees,
                RequiredApprovers = r.RequiredApprovers,
                ExpiresAfter = r.ExpiresAfter,
            }).ToList(),
        },
        PrismRag = new AgentPrismRagSettings
        {
            Endpoint = settings.PrismRag.Endpoint,
            Workspace = settings.PrismRag.Workspace,
            Credential = settings.PrismRag.Credential,
            AllowServiceIdentity = settings.PrismRag.AllowServiceIdentity,
            Datasets = settings.PrismRag.Datasets,
            Timeout = settings.PrismRag.Timeout,
        },
        AllowUriInput = settings.AllowUriInput,
    };

    /// <summary>Studio's fields over the current document: every field Studio does not project (the lifecycle deliveries, the sandbox limits it
    /// does not show) is kept (L06, section 5).</summary>
    internal static TenantSettings Merge(AgentTenantSettings settings, TenantSettings current) => current with
    {
        LimitCeiling = settings.LimitCeiling is { } ceiling ? ToComponent(ceiling, current.LimitCeiling ?? RunLimits.Default) : null,
        Tools = current.Tools with
        {
            Allowed = settings.Tools.Allowed,
            MaxRisk = Enum.Parse<ToolRisk>(settings.Tools.MaxRisk, ignoreCase: true),
            HostedTools = settings.Tools.HostedTools.Select(h => Enum.Parse<HostedToolKind>(h, ignoreCase: true)).ToList(),
            McpServers = settings.Tools.McpServers.Select(m => new TenantMcpServer
            {
                Name = m.Name,
                Url = m.Url,
                Headers = m.Headers,
                DefaultRisk = Enum.Parse<ToolRisk>(m.DefaultRisk, ignoreCase: true),
                AllowedTools = m.AllowedTools,
                PinnedToolsHash = m.PinnedToolsHash,
            }).ToList(),
            HttpFetchHosts = settings.Tools.HttpFetchHosts,
        },
        CaptureContent = settings.CaptureContent,
        Sandbox = current.Sandbox with
        {
            MinimumIsolation = settings.Sandbox.MinimumIsolation is { } isolation ? ParseIsolation(isolation) : null,
            Limits = settings.Sandbox is { Processors: null, MemoryBytes: null, WallClock: null, OutputBytes: null }
                ? null
                : (current.Sandbox.Limits ?? SandboxLimits.Default) with
                {
                    Processors = settings.Sandbox.Processors ?? (current.Sandbox.Limits ?? SandboxLimits.Default).Processors,
                    MemoryBytes = settings.Sandbox.MemoryBytes ?? (current.Sandbox.Limits ?? SandboxLimits.Default).MemoryBytes,
                    WallClock = settings.Sandbox.WallClock ?? (current.Sandbox.Limits ?? SandboxLimits.Default).WallClock,
                    OutputBytes = settings.Sandbox.OutputBytes ?? (current.Sandbox.Limits ?? SandboxLimits.Default).OutputBytes,
                },
            NetworkDestinations = settings.Sandbox.NetworkDestinations?.Select(ParseDestination).ToList(),
        },
        Retention = current.Retention with { Runs = settings.Retention.Runs, Sessions = settings.Retention.Sessions },
        Approvals = ToComponent(settings.Approvals),
        PrismRag = current.PrismRag with
        {
            Endpoint = settings.PrismRag.Endpoint,
            Workspace = settings.PrismRag.Workspace,
            Credential = settings.PrismRag.Credential,
            AllowServiceIdentity = settings.PrismRag.AllowServiceIdentity,
            Datasets = settings.PrismRag.Datasets,
            Timeout = settings.PrismRag.Timeout,
        },
        AllowUriInput = settings.AllowUriInput,
    };

    private static TenantApprovalPolicy ToComponent(AgentApprovalPolicy policy) => new()
    {
        Rules = policy.Rules.Select(r => new TenantApprovalRule
        {
            Subject = r.Subject,
            Mode = Enum.Parse<ApprovalOverrideMode>(r.Mode, ignoreCase: true),
            Assignees = r.Assignees,
            RequiredApprovers = r.RequiredApprovers,
            ExpiresAfter = r.ExpiresAfter,
        }).ToList(),
    };

    private static LimitSettings ToStudio(RunLimits limits) => new()
    {
        MaxSteps = limits.MaxSteps,
        MaxTokens = limits.MaxTokens,
        MaxCost = limits.MaxCost,
        MaxActiveTime = limits.MaxActiveTime,
        MaxDepth = limits.MaxDepth,
        MaxAgents = limits.MaxAgents,
    };

    private static RunLimits ToComponent(LimitSettings limits, RunLimits baseline) => baseline with
    {
        MaxSteps = limits.MaxSteps ?? baseline.MaxSteps,
        MaxTokens = limits.MaxTokens ?? baseline.MaxTokens,
        MaxCost = limits.MaxCost ?? baseline.MaxCost,
        MaxActiveTime = limits.MaxActiveTime ?? baseline.MaxActiveTime,
        MaxDepth = limits.MaxDepth ?? baseline.MaxDepth,
        MaxAgents = limits.MaxAgents ?? baseline.MaxAgents,
    };
}
