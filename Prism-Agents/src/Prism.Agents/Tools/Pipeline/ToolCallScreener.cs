using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>Screens one call (design 06, section 3): the stages run in order, each on the arguments the ones before it left, and the first that
/// does not allow the call decides. A stage that throws, answers nothing, or does not answer within its time denies the call with a reason
/// that names it (SEC-9): screening never lets a call through because a check could not be made. Arguments that a stage changed after
/// validation are validated again, so that no stage can hand the tool what its schema refuses.</summary>
internal sealed class ToolCallScreener(IReadOnlyList<IToolScreeningStage> stages, TimeSpan stageTimeout, TimeProvider time, ILogger logger)
{
    /// <summary>The verdict of a call, and the arguments it runs with.</summary>
    /// <param name="call">The call, with the model's arguments.</param>
    /// <param name="ct">Cancels the screening; a cancellation is not a verdict.</param>
    /// <returns>The verdict, and the arguments as the stages left them.</returns>
    public async ValueTask<(ToolVerdict Verdict, JsonElement Arguments)> ScreenAsync(ToolScreeningCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var arguments = call.Arguments;
        foreach (var stage in stages)
        {
            var verdict = await RunAsync(stage, call with { Arguments = arguments }, ct);
            switch (verdict)
            {
                case ToolVerdict.Allow { ChangedArguments: { } changed }:
                    arguments = changed.Clone();
                    break;
                case ToolVerdict.Allow:
                    break;
                case ToolVerdict.NeedsApproval or ToolVerdict.NeedsInput:
                    return (Revalidate(call, arguments) ?? verdict, arguments);
                default:
                    return (verdict, arguments);
            }
        }

        return ((ToolVerdict?)Revalidate(call, arguments) ?? new ToolVerdict.Allow(Changed(call, arguments)), arguments);
    }

    private static JsonElement? Changed(ToolScreeningCall call, JsonElement arguments) =>
        JsonElement.DeepEquals(arguments, call.Arguments) ? null : arguments;

    // Arguments that a stage changed are checked again before the call may run or wait; the model's were checked by the validation stage.
    private static ToolVerdict.Invalid? Revalidate(ToolScreeningCall call, JsonElement arguments) =>
        !JsonElement.DeepEquals(arguments, call.Arguments) && call.Binding is { } binding && JsonSchemaChecker.Check(binding.Descriptor.ParameterSchema, arguments) is { Count: > 0 } errors ? new ToolVerdict.Invalid(errors) : null;

    private async ValueTask<ToolVerdict> RunAsync(IToolScreeningStage stage, ToolScreeningCall call, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // The deadline starts before the stage is asked, so that the stage's time is counted from the moment it could begin.
        var deadline = Task.Delay(stage.TimeLimit(call, stageTimeout), time, budget.Token);
        Task<ToolVerdict> work;
        try
        {
            work = stage.ScreenAsync(call, budget.Token).AsTask();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await budget.CancelAsync();
            return Failed(stage, call, exception, timedOut: false);
        }

        var first = await Task.WhenAny(work, deadline);
        ct.ThrowIfCancellationRequested();
        await budget.CancelAsync();
        if (first != work)
        {
            // The stage is abandoned; what it throws later is observed here, so that it is not an unobserved exception.
            _ = work.ContinueWith(static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return Failed(stage, call, null, timedOut: true);
        }

        try
        {
            return await work ?? Failed(stage, call, null, timedOut: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Failed(stage, call, exception, timedOut: false);
        }
    }

    private ToolVerdict.Deny Failed(IToolScreeningStage stage, ToolScreeningCall call, Exception? exception, bool timedOut)
    {
        logger.LogWarning(exception, "Screening of the call {CallId} of {Tool} in step {Step} of the run {Run} failed closed: {Stage} {Failure}.",
            call.CallId, call.Tool, call.Step, call.Run.Id, stage.Name, timedOut ? "did not answer in time" : "failed");
        return DenialResult.Unavailable(stage, call.Tool, timedOut);
    }
}
