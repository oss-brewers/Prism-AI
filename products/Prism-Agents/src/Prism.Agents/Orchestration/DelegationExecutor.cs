using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Orchestration;

/// <summary>Runs a delegation (design 04, section 10.2; ORC-2): the call of a delegation tool starts the delegate as a child run of the calling
/// run, with its lineage and its reservation from the tree's budget (<see cref="ChildRuns"/>, WP-7.1), and advances it inside the calling
/// step, under the host that holds the caller, through the caller's segment. The caller's step waits for the child as for any tool.</summary>
/// <remarks>
/// <para><b>Result.</b> A child that completed gives its structured output, where it has one, or its output, as the call's result; the tool's
/// result limit bounds it. A child that failed, was cancelled, or was refused (by <c>MaxDepth</c>, <c>MaxAgents</c> or the budget) fails the
/// call with a <see cref="ToolException"/> whose code is the child's, so the calling model reads why.</para>
/// <para><b>Context.</b> The child is given the task, and the conversation of the caller's session as text only where the delegate says so;
/// its session is its own.</para>
/// <para><b>Replay.</b> The child's identifier is derived from the calling run, step and call, so a call run again after a stop finds the child
/// it started and goes on from the child's journal: no second child, no step of the child twice.</para>
/// <para><b>Waits and faults.</b> A child that waits makes the calling step wait with the child's requests
/// (<see cref="ChildRunWaitsException"/>); a child that cannot be advanced fails the calling step (<see cref="ChildRunFaultException"/>).
/// Neither records a result for the call.</para>
/// </remarks>
/// <param name="services">The host's services.</param>
internal sealed class DelegationExecutor(IServiceProvider services)
{
    private TimeProvider Time => services.GetService<TimeProvider>() ?? TimeProvider.System;

    /// <summary>Delegates a task.</summary>
    /// <param name="binding">The delegate.</param>
    /// <param name="task">The task.</param>
    /// <param name="context">The call's context.</param>
    /// <param name="ct">The call's cancellation: when it is cancelled, the child ends cancelled.</param>
    /// <returns>The call's result: the child's structured output or its output.</returns>
    public async ValueTask<object?> ExecuteAsync(DelegateBinding binding, string task, ToolContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(context);
        var scope = RunScope.Current;
        if (scope is null || scope.Run.Id != context.Run)
        {
            throw new ToolException($"The agent '{binding.Agent}' can be delegated to only from a step of a run, by the model's call.", AgentErrorCodes.ToolNotAvailable);
        }

        try
        {
            return await DelegateAsync(binding, task, context, scope, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException and not StepSignalException and not ToolException)
        {
            // A write of the child's creation, its start or its journal failed: the calling step fails with it, and the call runs again when
            // the step is entered again.
            throw new ChildRunFaultException(e);
        }
    }

    private async ValueTask<object?> DelegateAsync(DelegateBinding binding, string task, ToolContext context, RunScope scope, CancellationToken ct)
    {
        var runs = services.GetRequiredService<IRunStore>();
        var children = new ChildRuns(services);
        var input = await InputAsync(binding, task, context, ct);
        ChildStart start;
        try
        {
            start = await children.StartAsync(context.Tenant, context.Run, context.Step, context.CallId, binding.Agent, input, ct);
        }
        catch (AgentException unknown) when (unknown.Error.Code == AgentErrorCodes.AgentUnknown)
        {
            throw new ToolException($"The agent '{binding.Agent}' is not registered; the task was not delegated.", AgentErrorCodes.AgentUnknown);
        }

        if (start.Error is { } refused)
        {
            throw new ToolException($"The task was not delegated to the agent '{binding.Agent}': {refused.Message}", refused.Code);
        }

        var child = start.Run!;
        var events = await RunEventWriter.ForAsync(scope.Segment, scope.Run, runs, Time, ct);
        if (child.Status == RunStatus.Pending)
        {
            // Emitted before the child begins, so that a stop between the child's creation and its start still announces it.
            await events.DelegationStartedAsync(context.Step, context.CallId, child, ct);
        }

        var outcome = await children.RunAsync(child, scope.Segment, ct);
        switch (outcome)
        {
            case StepOutcome.Finished finished:
                await events.DelegationCompletedAsync(context.Step, context.CallId, child, finished.Completion, ct);
                return Result(binding, finished.Completion);
            case StepOutcome.Wait wait:
                throw new ChildRunWaitsException([.. wait.Requests.Select(r => r.Run is null ? r with { Run = child.Id } : r)]);
            default:
                throw new ChildRunFaultException(new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                    $"The child run '{child.Id}' stopped without an end ({outcome.GetType().Name}); the calling step is entered again.")));
        }
    }

    // The child's answer, or why it gave none.
    private static object? Result(DelegateBinding binding, RunCompletion completion)
    {
        if (completion.Status == RunStatus.Completed)
        {
            return completion.StructuredOutput is { } structured ? structured : completion.Output ?? string.Empty;
        }

        var code = completion.Error?.Code ?? AgentErrorCodes.ToolFailed;
        var why = completion.Error?.Message ?? completion.Reason.ToString();
        throw new ToolException(string.Create(CultureInfo.InvariantCulture,
            $"The agent '{binding.Agent}' did not complete the task ({completion.Status.ToString().ToLowerInvariant()}, {code}): {why}"), code);
    }

    // The task; with the caller's conversation as text before it where the delegate asks for it. Tool calls and their results stay the caller's.
    private async ValueTask<IReadOnlyList<ChatMessage>> InputAsync(DelegateBinding binding, string task, ToolContext context, CancellationToken ct)
    {
        var request = new ChatMessage(ChatRole.User, task);
        if (!binding.PassConversation)
        {
            return [request];
        }

        var input = new List<ChatMessage>();
        await foreach (var stored in services.GetRequiredService<ISessionStore>().ReadMessagesAsync(context.Tenant, context.Session, MessageRange.All, ct))
        {
            var message = stored.ToChatMessage();
            if ((message.Role == ChatRole.User || message.Role == ChatRole.Assistant) && !string.IsNullOrWhiteSpace(message.Text))
            {
                input.Add(new ChatMessage(message.Role, message.Text));
            }
        }

        input.Add(request);
        return input;
    }
}
