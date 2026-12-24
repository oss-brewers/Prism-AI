using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Orchestration;

/// <summary>Runs a handoff (design 04, section 10.3; ORC-1; ADR-015): a call of a handoff tool, through the tool pipeline like any call. It
/// checks that the target is registered and that the tree has room for another agent (<c>MaxAgents</c>, which counts the agents that have
/// held a run's conversation besides the runs of its tree), and tells the model that the conversation was handed over. The call's result is
/// recorded in the journal (T4); the step's commit reads it there and sets the active agent of the run and of the session (T5), so a step
/// entered again after a stop sets it as surely as the step that ran the call. The next step runs under the target's definition, in the same
/// run and the same session.</summary>
/// <param name="services">The host's services.</param>
internal sealed class HandoffExecutor(IServiceProvider services)
{
    /// <summary>Hands the conversation over, or refuses with the reason the model reads.</summary>
    /// <param name="target">The agent the conversation is handed to: one the calling agent's definition names, since only those are offered.</param>
    /// <param name="context">The call's context.</param>
    /// <param name="ct">Cancels the checks.</param>
    /// <returns>What the model reads.</returns>
    public async ValueTask<object?> ExecuteAsync(string target, ToolContext context, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        ArgumentNullException.ThrowIfNull(context);
        var runs = services.GetRequiredService<IRunStore>();
        var run = await runs.GetAsync(context.Tenant, context.Run, ct) ?? throw new InvalidOperationException($"The tenant '{context.Tenant}' has no run '{context.Run}'.");
        if (await services.GetRequiredService<IAgentCatalog>().FindAsync(target, null, context.Tenant, ct) is null)
        {
            throw new ToolException($"The conversation was not handed over: no agent '{target}' is registered.", AgentErrorCodes.AgentUnknown);
        }

        var held = await HeldAsync(run, ct);
        if (!held.Contains(target))
        {
            var (root, others) = run.ParentRun is null && run.TreeVersion == 0
                ? (run, 0)
                : await TreeAsync(runs, run, ct);
            var agents = others + held.Count;
            if (agents + 1 > root.Limits.MaxAgents)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture,
                    $"The conversation was not handed over to '{target}': its tree has {agents} agents, and the tree's root allows {root.Limits.MaxAgents} (MaxAgents). Go on without it."),
                    AgentErrorCodes.RunAgentLimit);
            }
        }

        return $"The conversation was handed over to the agent '{target}', which continues it from the next step.";
    }

    /// <summary>The agents that have held a run's conversation: the one it started with, the one that holds it, and every agent that wrote an
    /// answer of the run.</summary>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The agents, by name.</returns>
    public async ValueTask<HashSet<string>> HeldAsync(RunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var held = new HashSet<string>(StringComparer.Ordinal) { run.AgentName, run.ActiveAgent ?? run.AgentName };
        await foreach (var message in services.GetRequiredService<ISessionStore>().ReadMessagesAsync(run.Tenant, run.Session, MessageRange.All, ct))
        {
            if (message.Run == run.Id && message.AuthorAgent is { Length: > 0 } author && string.Equals(message.Role, ChatRole.Assistant.Value, StringComparison.Ordinal))
            {
                held.Add(author);
            }
        }

        return held;
    }

    // The root, whose limits bound the tree, and the number of the tree's other runs.
    private async ValueTask<(RunRecord Root, int Others)> TreeAsync(IRunStore runs, RunRecord run, CancellationToken ct)
    {
        var tree = await new TreeBudget(runs, services.GetRequiredService<IStepJournal>()).ReadAsync(run.Tenant, run.RootRun, ct);
        return (tree.Root, tree.Count - 1);
    }
}
