using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Runs;
using Prism.Agents.Tools;

namespace Prism.Agents.Hooks;

/// <summary>What the hooks of one operation decided (design 04, section 8): the operation's value as they left it, the reason of a veto, and
/// the hooks that changed it, by name, in order.</summary>
/// <typeparam name="T">The value the hooks act on, such as the arguments of a tool call.</typeparam>
/// <param name="Value">The value as the hooks left it; the value given when none changed it, or when one vetoed.</param>
/// <param name="Veto">Why a hook vetoed the operation; null when none did.</param>
/// <param name="ChangedBy">The hooks that changed the value.</param>
internal readonly record struct HookOutcome<T>(T Value, string? Veto, IReadOnlyList<string> ChangedBy)
{
    /// <summary>Whether a hook vetoed the operation, or failed: either way it does not proceed.</summary>
    public bool Vetoed => Veto is not null;

    /// <summary>Whether a hook changed the value.</summary>
    public bool Changed => ChangedBy.Count > 0;
}

/// <summary>Runs the hooks of an agent (design 04, section 8; AGT-9, SEC-9): those registered for the deployment, then the agent's own, in
/// registration order before an operation and in the reverse order after it, so that the first hook registered is the outermost. Each change
/// feeds the next hook. A veto stops the operation at once. A hook that throws, answers with a decision that is not one, or does not answer
/// within the agent's hook time limit is taken to have vetoed: no failure of a hook lets its operation through, and none is reported as an
/// approval. The caller writes what the hooks produced with the operation, so that a replay never asks them again.</summary>
internal sealed class HookPipeline
{
    private readonly IReadOnlyList<IRunHook> _run;
    private readonly IReadOnlyList<IModelCallHook> _modelCalls;
    private readonly IReadOnlyList<IToolCallHook> _toolCalls;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    private HookPipeline(IReadOnlyList<IRunHook> run, IReadOnlyList<IModelCallHook> modelCalls, IReadOnlyList<IToolCallHook> toolCalls, TimeSpan timeout,
        TimeProvider time, ILogger logger)
    {
        _run = run;
        _modelCalls = modelCalls;
        _toolCalls = toolCalls;
        _timeout = timeout;
        _time = time;
        _logger = logger;
    }

    /// <summary>Whether a hook runs before and after the agent's runs.</summary>
    public bool HasRunHooks => _run.Count > 0;

    /// <summary>Whether a hook runs before and after the agent's model calls.</summary>
    public bool HasModelCallHooks => _modelCalls.Count > 0;

    /// <summary>Whether a hook runs before and after the agent's tool calls.</summary>
    public bool HasToolCallHooks => _toolCalls.Count > 0;

    /// <summary>The hooks of an agent: the deployment's, registered in the container, then the agent's own.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="services">The host's services.</param>
    /// <returns>The pipeline.</returns>
    public static HookPipeline For(AgentDefinition agent, IServiceProvider services)
    {
        var hooks = agent.Hooks;
        return new HookPipeline(
            [.. services.GetServices<IRunHook>(), .. hooks.Run],
            [.. services.GetServices<IModelCallHook>(), .. hooks.ModelCalls],
            [.. services.GetServices<IToolCallHook>(), .. hooks.ToolCalls],
            hooks.Timeout > TimeSpan.Zero ? hooks.Timeout : HookSet.DefaultTimeout,
            services.GetService<TimeProvider>() ?? TimeProvider.System,
            services.GetService<ILoggerFactory>()?.CreateLogger<HookPipeline>() ?? (ILogger)NullLogger.Instance);
    }

    /// <summary>The before-run hooks, on the run's input.</summary>
    /// <param name="context">The run, with the request's input.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The input as the hooks left it, or a veto.</returns>
    public ValueTask<HookOutcome<IReadOnlyList<ChatMessage>>> BeforeRunAsync(RunHookContext context, CancellationToken ct)
    {
        return RunAsync<IRunHook, RunEdit, IReadOnlyList<ChatMessage>>(_run, context.Input, "the run",
            (hook, input, token) => hook.BeforeRunAsync(context with { Input = input }, token), static (_, edit) => edit.Input, ct);
    }

    /// <summary>The after-run hooks, on a final answer that passed its schema.</summary>
    /// <param name="context">The run.</param>
    /// <param name="result">The run's result as it stands before the last commit.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The result with the output as the hooks left it, or a veto.</returns>
    public ValueTask<HookOutcome<RunResult>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct)
    {
        return RunAsync<IRunHook, RunOutputEdit, RunResult>(_run.Reverse(), result, "the run's output",
            (hook, current, token) => hook.AfterRunAsync(context, current, token),
            static (current, edit) => current with { Output = edit.Output, StructuredOutput = edit.StructuredOutput ?? current.StructuredOutput }, ct);
    }

    /// <summary>The after-run hooks, told how a run without an answer ended. Their decisions are ignored, and a hook that fails is logged.</summary>
    /// <param name="context">The run.</param>
    /// <param name="result">How the run ended.</param>
    /// <param name="ct">Cancels the hooks.</param>
    /// <returns>A task that completes when every hook has been told.</returns>
    public async ValueTask ObserveRunAsync(RunHookContext context, RunResult result, CancellationToken ct)
    {
        foreach (var hook in _run.Reverse())
        {
            await AskAsync(hook, "the run's end", token => hook.AfterRunAsync(context, result, token), ct);
        }
    }

    /// <summary>The before-model-call hooks, on the request.</summary>
    /// <param name="context">The call, with the messages and the options the model is to be sent.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The messages and the options as the hooks left them, or a veto.</returns>
    public ValueTask<HookOutcome<(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)>> BeforeModelCallAsync(ModelCallHookContext context, CancellationToken ct)
    {
        return RunAsync<IModelCallHook, ModelRequestEdit, (IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)>(_modelCalls, (context.Messages, context.Options), "the model call",
            (hook, request, token) => hook.BeforeModelCallAsync(context with { Messages = request.Messages, Options = request.Options }, token),
            static (request, edit) => (edit.Messages ?? request.Messages, edit.Options ?? request.Options), ct);
    }

    /// <summary>The after-model-call hooks, on the response.</summary>
    /// <param name="context">The call, with the messages and the options the model was sent.</param>
    /// <param name="response">The model's response.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The response as the hooks left it, or a veto.</returns>
    public ValueTask<HookOutcome<ChatResponse>> AfterModelCallAsync(ModelCallHookContext context, ChatResponse response, CancellationToken ct)
    {
        return RunAsync<IModelCallHook, ModelResponseEdit, ChatResponse>(_modelCalls.Reverse(), response, "the model's response",
            (hook, current, token) => hook.AfterModelCallAsync(context, current, token), static (_, edit) => edit.Response, ct);
    }

    /// <summary>The before-tool-call hooks, on the call's arguments.</summary>
    /// <param name="context">The call, with its arguments.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The arguments as the hooks left them, or a veto.</returns>
    public ValueTask<HookOutcome<JsonElement>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct)
    {
        return RunAsync<IToolCallHook, ToolCallEdit, JsonElement>(_toolCalls, context.Arguments, $"the call of '{context.Tool}'",
            (hook, arguments, token) => hook.BeforeToolCallAsync(context with { Arguments = arguments }, token), static (_, edit) => edit.Arguments.Clone(), ct);
    }

    /// <summary>The after-tool-call hooks, on the tool's result.</summary>
    /// <param name="context">The call, with the arguments it ran with.</param>
    /// <param name="result">What the tool gave.</param>
    /// <param name="ct">Cancels the hooks; a cancellation is not a decision.</param>
    /// <returns>The result as the hooks left it, or a veto.</returns>
    public ValueTask<HookOutcome<ToolResult>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct)
    {
        return RunAsync<IToolCallHook, ToolResultEdit, ToolResult>(_toolCalls.Reverse(), result, $"the result of '{context.Tool}'",
            (hook, current, token) => hook.AfterToolCallAsync(context, current, token), static (current, edit) => current with { Content = edit.Result.Clone() }, ct);
    }

    private async ValueTask<HookOutcome<TState>> RunAsync<THook, TEdit, TState>(IEnumerable<THook> hooks, TState state, string operation,
        Func<THook, TState, CancellationToken, ValueTask<HookDecision<TEdit>>> ask, Func<TState, TEdit, TState> apply, CancellationToken ct)
        where THook : class
        where TEdit : class
    {
        var changedBy = new List<string>();
        foreach (var hook in hooks)
        {
            var current = state;
            var (decision, failure) = await AskAsync(hook, operation, token => ask(hook, current, token), ct);
            if (failure is not null)
            {
                return new(state, failure, changedBy);
            }

            switch (decision.Kind)
            {
                case HookDecisionKind.Continue:
                    break;
                case HookDecisionKind.Change when decision.Edit is { } edit:
                    state = apply(state, edit);
                    changedBy.Add(NameOf(hook));
                    break;
                case HookDecisionKind.Veto when decision.Reason is { } reason:
                    return new(state, reason, changedBy);
                default:
                    return new(state, Failed(hook, operation, null, timedOut: false), changedBy);
            }
        }

        return new(state, null, changedBy);
    }

    // One hook, under its time limit on the host's clock. A throw, a missing answer and the limit all fail closed.
    private async ValueTask<(HookDecision<TEdit> Decision, string? Failure)> AskAsync<THook, TEdit>(THook hook, string operation,
        Func<CancellationToken, ValueTask<HookDecision<TEdit>>> ask, CancellationToken ct)
        where THook : class
        where TEdit : class
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var deadline = Task.Delay(_timeout, _time, budget.Token);
        Task<HookDecision<TEdit>> work;
        try
        {
            work = ask(budget.Token).AsTask();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await budget.CancelAsync();
            return (default, Failed(hook, operation, exception, timedOut: false));
        }

        var first = await Task.WhenAny(work, deadline);
        ct.ThrowIfCancellationRequested();
        await budget.CancelAsync();
        if (first != work)
        {
            // The hook is abandoned; what it throws later is observed here, so that it is not an unobserved exception.
            _ = work.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return (default, Failed(hook, operation, null, timedOut: true));
        }

        try
        {
            return (await work, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (default, Failed(hook, operation, exception, timedOut: false));
        }
    }

    private string Failed(object hook, string operation, Exception? exception, bool timedOut)
    {
        var name = NameOf(hook);
        _logger.LogWarning(exception, "The hook {Hook} on {Operation} failed closed: it {Failure}.", name, operation, timedOut ? "did not answer in time" : "failed");
        return timedOut
            ? string.Create(CultureInfo.InvariantCulture, $"The hook '{name}' did not answer within {_timeout.TotalSeconds:0.###} seconds, so {operation} did not proceed.")
            : $"The hook '{name}' failed, so {operation} did not proceed.";
    }

    private static string NameOf(object hook) => hook.GetType().Name;
}
