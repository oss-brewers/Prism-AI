using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;

/// <summary>
/// Prism Workflow's registry source over the platform's <see cref="IWorkflowSource"/>: a workflow is resolved when it is first
/// asked for, not from a list fixed at start-up. A Prism Workflow workflow is a <see cref="WorkflowRef"/>: its name is the
/// run's kind and definition (<c>agent/&lt;definition&gt;</c>), its version the definition's hash, so two versions of
/// one definition are two workflows and Prism Workflow's per-version gate policies follow them. Prism Workflow's registry holds what
/// this returns, per name and version, which is the cache by reference.
/// </summary>
public sealed class SourceBackedWorkflowRegistry(IWorkflowSource source) : IWorkflowDefinitionSource
{
    private const char Separator = '/';

    /// <summary>The Prism Workflow name of a workflow reference.</summary>
    public static string NameOf(WorkflowRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return $"{KindName(reference.Kind)}{Separator}{reference.DefinitionId}";
    }

    /// <summary>The workflow reference a Prism Workflow name and version stand for, or null for one this source does not know.</summary>
    public static WorkflowRef? RefOf(string name, string? version)
    {
        ArgumentNullException.ThrowIfNull(name);
        var separator = name.IndexOf(Separator, StringComparison.Ordinal);
        if (string.IsNullOrEmpty(version) || separator <= 0 || separator == name.Length - 1)
        {
            return null;
        }

        var prefix = name[..separator];
        return Enum.GetValues<RunKind>().Where(kind => KindName(kind) == prefix).Select(kind => new WorkflowRef(name[(separator + 1)..], version, kind)).FirstOrDefault();
    }

    // The kind as the runs table writes it: agent, pipeline, compile, iteration_child.
    private static string KindName(RunKind kind) => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());

    /// <inheritdoc />
    public ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return ValueTask.FromResult(RefOf(lookup.Name, lookup.Version) is { } reference
            ? new ResolvedWorkflow(new SourcedWorkflowDefinition(lookup.Name, reference, source))
            : null);
    }
}

/// <summary>
/// A Prism Workflow workflow whose graph the platform builds for each execution of a run. Its context is the run's input as
/// JSON. A failure ends the run: a node's own policy has handled what could be handled, and the host retries nothing. It
/// stores its agents' updates, so that an observer that joins late replays them.
/// </summary>
internal sealed class SourcedWorkflowDefinition(string name, WorkflowRef reference, IWorkflowSource source)
    : IWorkflowDefinition<JsonElement, JsonElement>, INotifyingWorkflow
{
    public string Name => name;

    public string Version => reference.VersionHash;

    public WorkflowRef Reference => reference;

    public NotificationPolicy Notifications { get; } = new() { LogAgentUpdates = true };

    public FailureDisposition Classify(WorkflowFailure failure) => FailureDisposition.DeadStop;

    public async ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!WorkspaceId.TryParse(context.TenantId, out var workspace))
        {
            throw new InvalidOperationException($"The tenant '{context.TenantId}' of instance {context.InstanceId} is not a workspace.");
        }

        // The run is the instance's idempotency key, set when the host started it.
        var instances = context.Services?.GetService<IInstanceStore>() ?? throw new InvalidOperationException("The instance store is not available to the build.");
        var instance = await instances.GetAsync(context.InstanceId, cancellationToken).ConfigureAwait(false);
        if (!RunId.TryParse(instance?.IdempotencyKey, out var run))
        {
            throw new InvalidOperationException($"Instance {context.InstanceId} was not started for a run.");
        }

        return await source.BuildAsync(reference, run, workspace, cancellationToken).ConfigureAwait(false);
    }
}
