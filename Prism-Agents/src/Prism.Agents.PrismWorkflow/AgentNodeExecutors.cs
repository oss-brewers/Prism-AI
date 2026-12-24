using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The entry of an agent node (design 08, section 7): numbers the activation in the instance's state, which the checkpoint keeps, and
/// starts the run of the activation through <see cref="IAgentRunner"/>, in the instance's tenant, for the instance's initiator, with the
/// lineage as its idempotency key; then sends the port the signal that names the run and carries the context. A superstep replayed from its
/// checkpoint numbers the activation as before and the start returns the run it started.</summary>
internal sealed class AgentNodeStartExecutor<TContext>(string node, string agent, string? version, Func<TContext, string> input)
    : HostExecutor<TContext, AgentNodeSignal>(node)
    where TContext : notnull
{
    private const string ActivationsKey = "prism.agents.activations";

    protected override async ValueTask<AgentNodeSignal> ExecuteCoreAsync(TContext message, IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = Runtime.Services ?? throw new InvalidOperationException("An agent node runs attached to a host of Prism-Agents.");
        var tenant = Runtime.TenantId is { Length: > 0 } t ? t : throw new InvalidOperationException("An agent node runs in an instance that has a tenant.");
        var ordinal = await context.ReadOrInitStateAsync(ActivationsKey, () => 0, cancellationToken);
        await context.QueueStateUpdateAsync(ActivationsKey, ordinal + 1, cancellationToken);
        var lineage = new AgentNodeLineage(Runtime.InstanceId, Id, ordinal);

        string? initiator;
        using (TenantScope.Begin(tenant))
        {
            initiator = (await services.GetRequiredService<IInstanceStore>().GetAsync(Runtime.InstanceId, cancellationToken))?.InitiatorId;
        }

        var request = new RunRequest
        {
            Agent = agent,
            AgentVersion = version,
            Input = [new ChatMessage(ChatRole.User, input(message))],
            Run = lineage.RunId,
            IdempotencyKey = lineage.Key,
            Tenant = new TenantId(tenant),
            User = UserId.TryParse(initiator, out var user) ? new RunPrincipal(user) : null,
        };

        // The run is started apart from this delivery's ambient state (its tenant scope, its approval context), which must not flow into the run
        // that the host may begin at once on this process.
        Task<RunHandle> start;
        using (ExecutionContext.SuppressFlow())
        {
            var runner = services.GetRequiredService<IAgentRunner>();
            start = Task.Run(async () => await runner.StartAsync(request, cancellationToken), cancellationToken);
        }

        try
        {
            var handle = await start;
            return new AgentNodeSignal(Id, handle.Id.Value, ordinal, JsonSerializer.SerializeToElement(message, JsonOptions.Default));
        }
        catch (RunRefusedException refused) when (!refused.Error.Retryable)
        {
            // A refusal that another attempt cannot cure (an unknown agent, a tenant that is suspended, a refused input) is the node's failure.
            throw new WorkflowDeadStopException($"The agent node '{Id}' could not start a run of '{agent}': {refused.Error.Message}", refused.Error.Code);
        }
    }
}

/// <summary>The exit of an agent node (design 08, section 7): reads the result of the run that the port's answer names, and makes the node's
/// output from the context and the result; a run that did not complete dead-stops the instance with its end reason and code.</summary>
internal sealed class AgentNodeResultExecutor<TContext, TOut>(string node, Func<TContext, RunResult, TOut> output)
    : HostExecutor<AgentNodeSignal, TOut>(node + AgentNode.ResultSuffix)
    where TContext : notnull
    where TOut : class
{
    protected override async ValueTask<TOut> ExecuteCoreAsync(AgentNodeSignal message, IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var services = Runtime.Services ?? throw new InvalidOperationException("An agent node runs attached to a host of Prism-Agents.");
        var tenant = Runtime.TenantId is { Length: > 0 } t ? new TenantId(t) : throw new InvalidOperationException("An agent node runs in an instance that has a tenant.");
        var handle = await services.GetRequiredService<IAgentRunner>().AttachAsync(tenant, RunId.Parse(message.Run), cancellationToken);
        var result = await handle.WaitAsync(cancellationToken);
        if (result.Status != Runs.RunStatus.Completed)
        {
            var code = result.Error?.Code ?? result.EndReason.ToString();
            throw new WorkflowDeadStopException(
                $"The run '{result.Run}' of the agent node '{node}' ended {result.Status} with {result.EndReason} ({code}): {result.Error?.Message ?? "no error was given."}", code);
        }

        var received = message.Context.Deserialize<TContext>(JsonOptions.Default)
            ?? throw new InvalidOperationException($"The agent node '{node}' received a context that does not read as {typeof(TContext).Name}.");
        return output(received, result);
    }
}
