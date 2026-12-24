using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Files;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Sandbox;

/// <summary>The function of <c>execute_code</c> (design 10, section 11). The tool pipeline invokes it, with the call's <see cref="ToolContext"/>;
/// the policy evaluator recognises it by this type, so that an agent that adds it is checked against the providers when the host starts.</summary>
internal sealed class ExecuteCodeFunction : AIFunction
{
    private static readonly IReadOnlyDictionary<string, object?> Properties = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        [ToolDescriptor.RiskProperty] = ToolRisk.StateChanging,
    };

    public override string Name => RuntimeTools.ExecuteCodeName;

    public override string Description => RuntimeTools.ExecuteCodeDescriptor.Description;

    public override JsonElement JsonSchema => RuntimeTools.ExecuteCodeDescriptor.ParameterSchema;

    public override IReadOnlyDictionary<string, object?> AdditionalProperties => Properties;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = ToolContext.From(arguments) ?? throw new InvalidOperationException("execute_code is invoked by the tool pipeline, which binds the call's context.");
        var call = CodeCall.From(arguments);
        return await new CodeExecutor(context).RunAsync(call, cancellationToken);
    }
}

/// <summary>The arguments of one call of <c>execute_code</c>.</summary>
/// <param name="Language">The program's language.</param>
/// <param name="Code">The program.</param>
/// <param name="Files">The identifiers of the files to copy in, as the model wrote them.</param>
internal sealed record CodeCall(string Language, string Code, IReadOnlyList<string> Files)
{
    public static CodeCall From(AIFunctionArguments arguments)
    {
        var language = Text(arguments, "language") ?? throw new ToolException("The call names no language; give python or javascript.", AgentErrorCodes.ToolArgumentsInvalid);
        var code = Text(arguments, "code") ?? throw new ToolException("The call has no code.", AgentErrorCodes.ToolArgumentsInvalid);
        var files = new List<string>();
        if (arguments.TryGetValue("files", out var value))
        {
            switch (value)
            {
                case JsonElement { ValueKind: JsonValueKind.Array } array:
                    files.AddRange(array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!));
                    break;
                case IEnumerable<string> texts:
                    files.AddRange(texts);
                    break;
            }
        }

        return new CodeCall(language.Trim().ToLowerInvariant(), code, files);
    }

    private static string? Text(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null,
        } : null;
}

/// <summary>Runs one call of <c>execute_code</c> (design 10, section 11, steps 2 to 7): the policy in effect for the run's tenant and agent; the
/// sandbox of the tenant and the session, through the session manager and so the policy evaluator, with the session's files copied into a new
/// one; the files the call names, which must be files of the run or of its session (ART-4); the execution; what the program left, stored as
/// files of the run; the audit record <c>sandbox.execution</c>, with a hash of the code and not the code (SBX-10); and the result for the model,
/// formatted as untrusted program output. A refusal is a result the model reads, and is audited too.</summary>
internal sealed class CodeExecutor(ToolContext context)
{
    private readonly IServiceProvider _services = context.Services;

    public async Task<JsonElement> RunAsync(CodeCall call, CancellationToken ct)
    {
        var files = _services.GetRequiredService<IFileStore>();
        var time = _services.GetRequiredService<TimeProvider>();
        var run = await _services.GetRequiredService<IRunStore>().GetAsync(context.Tenant, context.Run, ct);
        var agent = await _services.GetRequiredService<IAgentCatalog>()
            .FindAsync(context.Agent, run is not null && string.Equals(run.AgentName, context.Agent, StringComparison.Ordinal) ? run.AgentVersion : null, context.Tenant, ct);
        var sessionFiles = await SessionFilesAsync(files, ct);
        var request = new SandboxAcquireRequest(context.Tenant, context.Session, call.Language)
        {
            Agent = agent?.Definition.Sandbox,
            SettingsVersion = run?.SettingsVersion,
            HadExecutions = sessionFiles.Any(f => f.Origin == FileOrigin.Sandbox) || await HistoryHasCodeAsync(ct),
        };

        SandboxAcquisition acquisition;
        try
        {
            acquisition = await PolicyServices.Of(_services).SandboxSessions.AcquireAsync(request, ct);
        }
        catch (Exception exception) when (exception is AgentException or PortException && !ct.IsCancellationRequested)
        {
            var (code, message) = Refusal(exception, ran: false);
            await AuditAsync(call, null, null, null, AuditOutcomes.Denied, code, ct);
            throw new ToolException(message, code, exception);
        }

        var transfer = new SandboxFileTransfer(files, time);
        var refused = new List<SandboxFileRefusal>();
        SandboxExecution execution;
        SandboxFileTransferResult copiedIn;
        SandboxFileTransferResult stored;
        await using (acquisition.Sandbox)
        {
            var limits = acquisition.Spec.Limits;
            try
            {
                var named = await NamedFilesAsync(files, call.Files, refused, ct);
                var ids = (acquisition.Sandbox.IsNew ? sessionFiles.Select(f => f.Id).Where(id => !named.Contains(id)) : []).Concat(named).ToList();
                copiedIn = await transfer.CopyInAsync(context.Tenant, acquisition.Sandbox, ids, limits, ct);
                refused.AddRange(copiedIn.Refused);
            }
            catch (Exception exception) when (exception is AgentException or PortException && !ct.IsCancellationRequested)
            {
                var (code, message) = Refusal(exception, ran: false);
                await AuditAsync(call, acquisition, null, null, AuditOutcomes.Failed, code, ct);
                throw new ToolException(message, code, exception);
            }

            try
            {
                execution = await acquisition.Sandbox.ExecuteAsync(new SandboxRequest(call.Language, call.Code), ct);
            }
            catch (Exception exception) when (exception is AgentException or PortException && !ct.IsCancellationRequested)
            {
                var (code, message) = Refusal(exception, ran: true);
                await AuditAsync(call, acquisition, null, null, AuditOutcomes.Failed, code, ct);
                throw new ToolException(message, code, exception);
            }

            // A file is not stored again when the session stored it, or it was copied in, with the same content.
            var known = sessionFiles.Where(f => f.Origin == FileOrigin.Sandbox).ToDictionary(f => f.Name, f => f.Sha256, StringComparer.Ordinal);
            foreach (var (record, name) in copiedIn.Files.Zip(copiedIn.Names))
            {
                known[name] = record.Sha256;
            }

            try
            {
                stored = await transfer.StoreOutputAsync(context.Tenant, acquisition.Sandbox, context.Run, context.Session, limits, known, ct);
                refused.AddRange(stored.Refused);
            }
            catch (Exception exception) when (exception is AgentException or PortException && !ct.IsCancellationRequested)
            {
                stored = new SandboxFileTransferResult([], [], [new SandboxFileRefusal("(output)", "The files the program left could not all be stored: " + SafeMessage(exception))]);
                refused.AddRange(stored.Refused);
            }
        }

        var outcome = execution.TimedOut || execution.ExitCode != 0 ? AuditOutcomes.Failed : AuditOutcomes.Succeeded;
        await AuditAsync(call, acquisition, execution, (copiedIn.Files.Count, stored.Files.Count), outcome, null, ct);
        return CodeToolResultFormatter.Format(execution, acquisition, stored, refused, MaxOutputChars);
    }

    // The latest file of each name of the session, at most a page of the store at a time.
    private async Task<IReadOnlyList<FileRecord>> SessionFilesAsync(IFileStore files, CancellationToken ct)
    {
        var all = new List<FileRecord>();
        string? cursor = null;
        do
        {
            var page = await files.ListAsync(context.Tenant, new FileQuery { Session = context.Session, Limit = 200, Cursor = cursor }, ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null && all.Count < 1000);

        return [.. all.GroupBy(f => f.Name, StringComparer.Ordinal).Select(g => g.OrderBy(f => f.CreatedAt).ThenBy(f => f.Id.Value, StringComparer.Ordinal).Last())];
    }

    // Whether a model's call of execute_code is in the session's history: code ran in the session before, perhaps in another process.
    private async Task<bool> HistoryHasCodeAsync(CancellationToken ct)
    {
        await foreach (var message in _services.GetRequiredService<ISessionStore>().ReadMessagesAsync(context.Tenant, context.Session, MessageRange.All, ct))
        {
            if (string.Equals(message.Role, ChatRole.Assistant.Value, StringComparison.OrdinalIgnoreCase)
                && message.ToChatMessage().Contents.OfType<FunctionCallContent>().Any(c => string.Equals(c.Name, RuntimeTools.ExecuteCodeName, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    // The files a call names: each must be a file of the tenant that belongs to the run or to its session (ART-4); a FileId alone grants nothing.
    private async Task<List<FileId>> NamedFilesAsync(IFileStore files, IReadOnlyList<string> named, List<SandboxFileRefusal> refused, CancellationToken ct)
    {
        var ids = new List<FileId>();
        foreach (var text in named.Distinct(StringComparer.Ordinal))
        {
            if (!FileId.TryParse(text, out var id) || await files.GetAsync(context.Tenant, id, ct) is not { } record
                || !(record.Run == context.Run || record.Session == context.Session))
            {
                refused.Add(new SandboxFileRefusal(text, "There is no such file of this run or its session."));
                continue;
            }

            ids.Add(id);
        }

        return ids;
    }

    private async Task AuditAsync(CodeCall call, SandboxAcquisition? acquisition, SandboxExecution? execution, (int In, int Out)? counts, string outcome, string? error,
        CancellationToken ct)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["call"] = context.CallId,
            ["step"] = context.Step.ToString(CultureInfo.InvariantCulture),
            ["language"] = call.Language,
            ["codeSha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(call.Code))),
        };
        if (error is not null)
        {
            details["error"] = error;
        }

        if (acquisition is not null)
        {
            var provider = _services.GetServices<ISandboxProvider>().FirstOrDefault(p => string.Equals(p.Descriptor.Id, acquisition.ProviderId, StringComparison.Ordinal));
            details["provider"] = acquisition.ProviderId;
            if (provider?.Descriptor.Endpoint is { } endpoint)
            {
                details["endpoint"] = endpoint;
            }

            details["isolation"] = acquisition.Sandbox.Isolation.ToString();
            details["imageDigest"] = acquisition.Sandbox.ImageDigest is { Length: > 0 } digest ? digest : "unreported";
            details["limits"] = LimitsText(acquisition.Spec.Limits);
            details["network"] = acquisition.Spec.Network.IsClosed ? "none" : string.Join(",", acquisition.Spec.Network.Destinations.Select(d => d.ToString()));
            details["stateLost"] = acquisition.StateLost ? "true" : "false";
        }

        if (execution is not null)
        {
            details["exitCode"] = execution.ExitCode.ToString(CultureInfo.InvariantCulture);
            details["durationMs"] = ((long)execution.Duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            details["timedOut"] = execution.TimedOut ? "true" : "false";
            details["limitsReached"] = string.Join(",", execution.LimitsReached);
            details["sessionReset"] = execution.SessionReset ? "true" : "false";
        }

        if (counts is { } c)
        {
            details["filesIn"] = c.In.ToString(CultureInfo.InvariantCulture);
            details["filesOut"] = c.Out.ToString(CultureInfo.InvariantCulture);
        }

        await _services.GetRequiredService<IAuditWriter>().WriteAsync(context.Tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.Agent,
            ActorId = context.Agent,
            Action = AuditActions.SandboxExecution,
            TargetKind = "sandbox",
            TargetId = acquisition?.Sandbox.Id ?? "none",
            Outcome = outcome,
            Run = context.Run,
            Details = details,
            At = _services.GetRequiredService<TimeProvider>().GetUtcNow(),
        }, ct);
    }

    private static string LimitsText(SandboxLimits limits) => string.Join(";",
    [
        $"WallClock={limits.WallClock.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s",
        $"CpuTime={limits.CpuTime.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s",
        $"Processors={limits.Processors.ToString(CultureInfo.InvariantCulture)}",
        $"MemoryBytes={limits.MemoryBytes.ToString(CultureInfo.InvariantCulture)}",
        $"Processes={limits.Processes.ToString(CultureInfo.InvariantCulture)}",
        $"WorkDiskBytes={limits.WorkDiskBytes.ToString(CultureInfo.InvariantCulture)}",
        $"TempDiskBytes={limits.TempDiskBytes.ToString(CultureInfo.InvariantCulture)}",
        $"OutputBytes={limits.OutputBytes.ToString(CultureInfo.InvariantCulture)}",
        $"FileBytes={limits.FileBytes.ToString(CultureInfo.InvariantCulture)}",
        $"ExecutionFileBytes={limits.ExecutionFileBytes.ToString(CultureInfo.InvariantCulture)}",
        $"ExecutionFiles={limits.ExecutionFiles.ToString(CultureInfo.InvariantCulture)}",
    ]);

    // What the model is told of a refusal or a failure: the error's code, and a message that names no host, path or credential.
    internal static (string Code, string Message) Refusal(Exception exception, bool ran) => exception switch
    {
        FileIntegrityException => (AgentErrorCodes.FileCorrupt, "A file to copy in failed its integrity check, and the program did not run."),
        AgentException { Error.Code: AgentErrorCodes.SandboxIsolationTooLow } agent => (agent.Error.Code,
            "Code execution is not available: the sandbox's isolation level is below what this tenant's policy requires. Nothing ran."),
        AgentException { Error.Code: AgentErrorCodes.SandboxUnavailable } agent => (agent.Error.Code,
            "Code execution is not available now: no sandbox could be provided. Nothing ran."),
        AgentException { Error.Code: AgentErrorCodes.SandboxControlUnavailable } agent => (agent.Error.Code,
            "Code execution is not available: the sandbox cannot apply a control this tenant's policy requires. Nothing ran."),
        AgentException agent => (agent.Error.Code, ran ? "The sandbox failed during the execution; the program may have run." : "The sandbox refused the request. Nothing ran."),
        ThrottledPortException => (AgentErrorCodes.SandboxUnavailable, "The sandbox is busy. Nothing ran; the call can be tried again shortly."),
        PortException { Retryable: true } when !ran => (AgentErrorCodes.SandboxUnavailable, "The sandbox could not be reached. Nothing ran; the call can be tried again."),
        _ when ran => (AgentErrorCodes.SandboxUnavailable, "The sandbox failed during the execution; the program may have run, and it was not run again."),
        _ => (AgentErrorCodes.SandboxUnavailable, "The sandbox refused the request. Nothing ran."),
    };

    private static string SafeMessage(Exception exception) => exception is AgentException agent ? agent.Error.Code : "the store refused them";

    // Each stream gets a quarter of the default limit of a tool's result, so that the result, which is JSON, stays whole under it.
    private const int MaxOutputChars = 16 * 1024;
}
