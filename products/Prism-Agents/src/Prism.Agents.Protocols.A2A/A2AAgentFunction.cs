using System.Globalization;
using System.Text;
using System.Text.Json;
using A2A;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Protocols.A2A;

/// <summary>A remote agent as the tool pipeline invokes it (design 04, section 10.5): the model's message is sent as the calling run's tenant to
/// the registered address, through the outbound guard, with the call id, the idempotency key and the declared cost limit in the request's
/// metadata (<c>prism/callId</c>, <c>prism/idempotencyKey</c>, <c>prism/maxCost</c>); the message's identifier is the idempotency key, so a
/// remote agent that keeps them sees a repeat as one. The answer is the tool's result, which the pipeline bounds, masks and delimits as data.
/// A failure goes to the pipeline as a <see cref="ToolException"/>, which the model reads as a failed result: the remote agent's error, a task
/// that failed or did not finish, a remote agent that cannot be reached, a refusal of the guard (recorded), and a call that the calling run's
/// cost budget cannot cover. Nothing is retried: the remote agent may have acted.</summary>
internal sealed class A2AAgentFunction(A2AConnector connector, A2AAgentRegistration registration, ToolDescriptor descriptor) : AIFunction
{
    /// <summary>The key of the call id in a request's metadata.</summary>
    public const string CallIdMetadata = "prism/callId";

    /// <summary>The key of the idempotency key in a request's metadata.</summary>
    public const string IdempotencyKeyMetadata = "prism/idempotencyKey";

    /// <summary>The key of the declared cost limit in a request's metadata.</summary>
    public const string MaxCostMetadata = "prism/maxCost";

    /// <summary>The longest part of a remote agent's error text that the model is told.</summary>
    public const int MaxErrorLength = 2048;

    public override string Name => descriptor.Name;

    public override string Description => descriptor.Description;

    public override JsonElement JsonSchema => descriptor.ParameterSchema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = ToolContext.From(arguments)
            ?? throw new InvalidOperationException($"The remote agent '{Name}' is invoked by the tool pipeline, which binds the call's context; it had none.");
        var message = MessageOf(arguments);
        await CheckCostAsync(context, cancellationToken);

        var metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [CallIdMetadata] = A2AJson.Value(context.CallId),
            [IdempotencyKeyMetadata] = A2AJson.Value(context.IdempotencyKey),
        };
        if (registration.MaxCostPerCall is { } maxCost)
        {
            metadata[MaxCostMetadata] = A2AJson.Value(maxCost);
        }

        var request = new SendMessageRequest
        {
            Message = new Message { Role = Role.User, MessageId = context.IdempotencyKey, Parts = [Part.FromText(message)] },
            Metadata = metadata,
        };

        try
        {
            using var http = await connector.ClientAsync(context.Tenant, cancellationToken);
            var client = connector.Create(http);
            try
            {
                return Result(await client.SendMessageAsync(request, cancellationToken));
            }
            finally
            {
                (client as IDisposable)?.Dispose();
            }
        }
        catch (Exception failure) when (A2AConnector.Blocked(failure) is { } blocked)
        {
            await connector.RecordBlockedAsync(context.Tenant, blocked);
            throw new ToolException($"The remote agent '{Name}' is at an address the outbound guard refuses ({blocked.Reason}); the call did not run.",
                AgentErrorCodes.OutboundBlocked, blocked);
        }
        catch (A2AException failure)
        {
            throw new ToolException($"The remote agent '{Name}' refused the call ({failure.ErrorCode}): {Cut(failure.Message)}", AgentErrorCodes.ToolFailed, failure);
        }
        catch (HttpRequestException failure)
        {
            var status = failure.StatusCode is { } code ? string.Create(CultureInfo.InvariantCulture, $" (HTTP {(int)code})") : string.Empty;
            throw new ToolException($"The remote agent '{Name}' could not be reached{status}; the call may or may not have run, and is not made again.",
                AgentErrorCodes.ToolFailed, failure);
        }
        catch (TaskCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ToolException($"The remote agent '{Name}' did not answer within {registration.Timeout}; the call may or may not have run.", AgentErrorCodes.ToolFailed, failure);
        }
        catch (JsonException failure)
        {
            throw new ToolException($"The remote agent '{Name}' answered with something that is not the protocol's.", AgentErrorCodes.ToolFailed, failure);
        }
    }

    /// <summary>The answer as the tool's result: a message's text, or a completed task's artifacts or status text. A task that failed, was
    /// cancelled or rejected, or that did not finish, is a failure.</summary>
    internal string Result(SendMessageResponse response)
    {
        if (response.Message is { } answer)
        {
            return A2AMessages.TextOf(answer);
        }

        if (response.Task is not { } task)
        {
            throw new ToolException($"The remote agent '{Name}' answered with neither a message nor a task.", AgentErrorCodes.ToolFailed);
        }

        var state = task.Status?.State ?? TaskState.Unspecified;
        var said = A2AMessages.TextOf(task.Status?.Message);
        switch (state)
        {
            case TaskState.Completed:
                var output = new StringBuilder();
                foreach (var artifact in task.Artifacts ?? [])
                {
                    var text = A2AMessages.TextOf(new Message { Parts = artifact.Parts });
                    if (text.Length > 0)
                    {
                        output.Append(output.Length > 0 ? "\n" : string.Empty).Append(text);
                    }
                }

                return output.Length > 0 ? output.ToString() : said;
            case TaskState.Failed or TaskState.Canceled or TaskState.Rejected:
                throw new ToolException($"The remote agent '{Name}' reported that its task ended {state.ToString().ToLowerInvariant()}: {Cut(said.Length == 0 ? "(no message)" : said)}",
                    AgentErrorCodes.ToolFailed);
            default:
                throw new ToolException($"The remote agent '{Name}' did not finish its task (it is {state.ToString().ToLowerInvariant()}); a task that needs more is not followed.",
                    AgentErrorCodes.ToolFailed);
        }
    }

    // A remote agent's spend is outside the tree's budget, which cannot see it; the declared limit stands in for it: a run with a cost budget
    // calls only a remote agent that declares one, and only while the run has at least that much left.
    private async ValueTask CheckCostAsync(ToolContext context, CancellationToken ct)
    {
        if (context.Services.GetService<IRunStore>() is not { } runs || await runs.GetAsync(context.Tenant, context.Run, ct) is not { Limits.MaxCost: { } budget } run)
        {
            return;
        }

        if (registration.MaxCostPerCall is not { } declared)
        {
            throw new ToolException($"The remote agent '{Name}' declares no limit on the cost of a call, and this run has a cost budget; it is not called.", AgentErrorCodes.RunCostBudget);
        }

        var left = budget - (run.Cost ?? 0);
        if (left < declared)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture,
                $"A call of the remote agent '{Name}' may cost up to {declared}, and this run has {left} of its cost budget left; it is not called."), AgentErrorCodes.RunCostBudget);
        }
    }

    private string MessageOf(AIFunctionArguments arguments)
    {
        var value = arguments.TryGetValue("message", out var raw) ? raw switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null,
        } : null;
        return string.IsNullOrWhiteSpace(value)
            ? throw new ToolException($"The remote agent '{Name}' takes a 'message': the request, as text.", AgentErrorCodes.ToolArgumentsInvalid)
            : value;
    }

    private static string Cut(string text) => text.Length > MaxErrorLength ? text[..MaxErrorLength] + " [cut]" : text;
}
