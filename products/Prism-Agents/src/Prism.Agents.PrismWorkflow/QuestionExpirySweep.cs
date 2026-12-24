using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Ends the questions to the user whose time limit passed (design 08, section 4.6; <c>Prism:Agents:Approvals:QuestionExpiry</c>). A
/// request port of Prism AI Workflow has no expiry, so the host sweeps: in a process that executes runs, every
/// <see cref="PrismWorkflowRunHostOptions.ProjectionSweepInterval"/>, it reads the run graphs' instances that wait for input, and answers each
/// pending question whose <see cref="TurnSignal.ExpiresAt"/> has passed with "no answer was given in time", through
/// <see cref="IRunHost.AnswerAsync"/> as <c>system:expiry</c>, which the model reads as the call's result. A question a person answered first is
/// no longer pending; one two processes reach at once is answered once (the host answers only a pending request).</summary>
internal sealed class QuestionExpirySweep(IServiceProvider services, PrismWorkflowHostRole role, IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time,
    ILogger<QuestionExpirySweep>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>The answer a question receives when its time limit passes.</summary>
    public static System.Text.Json.JsonElement NoAnswer { get; } = System.Text.Json.JsonSerializer.SerializeToElement("No answer was given in time.",
        Microsoft.Extensions.AI.AIJsonUtilities.DefaultOptions.GetTypeInfo<string>());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!role.Role.HasFlag(RunHostRole.Worker))
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.ProjectionSweepInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await SweepOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "The sweep of the questions whose time limit passed failed; it runs again in {Interval}.", options.Value.ProjectionSweepInterval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Answers every pending question of a waiting run whose time limit has passed.</summary>
    /// <param name="ct">Stops the sweep.</param>
    /// <returns>The number of questions answered.</returns>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var expired = new List<TurnSignal>();
        using (TenantScope.BeginSystem("prism-agents: question expiry sweep"))
        {
            var waiting = (await services.GetRequiredService<IInstanceStore>().QueryAsync(new InstanceQuery { Statuses = [InstanceStatus.AwaitingInput], Limit = 1000 }, ct)).Items;
            var requests = services.GetRequiredService<IExternalRequestStore>();
            foreach (var instance in waiting.Where(i => AgentRunWorkflow.AgentOf(i.WorkflowName) is not null))
            {
                foreach (var request in await requests.ListForInstanceAsync(instance.InstanceId, ct))
                {
                    if (request is { PortId: AgentRunWorkflow.InputId, State: ExternalRequestState.Pending }
                        && PrismWorkflowRunHost.QuestionOf(request) is { InputRequestId: not null, ExpiresAt: { } expiresAt } signal && expiresAt <= now
                        && !expired.Any(e => e.InputRequestId == signal.InputRequestId))
                    {
                        expired.Add(signal);
                    }
                }
            }
        }

        var answered = 0;
        var host = services.GetRequiredService<IRunHost>();
        foreach (var signal in expired)
        {
            try
            {
                await host.AnswerAsync(signal.Cursor.Tenant, signal.Cursor.Run, new RequestAnswer(signal.InputRequestId!, null, NoAnswer, AgentTurnExecutor.ExpiryDecider, now), ct);
                answered++;
                _logger.LogInformation("The question {Request} of the run {Run} was not answered in time; the run goes on without an answer.", signal.InputRequestId, signal.Cursor.Run);
            }
            catch (AgentException e)
            {
                // Answered, cancelled or erased meanwhile: nothing waits for it.
                _logger.LogDebug(e, "The question {Request} of the run {Run} no longer waited when its time limit passed.", signal.InputRequestId, signal.Cursor.Run);
            }
        }

        return answered;
    }
}
