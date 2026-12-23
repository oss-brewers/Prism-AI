using Microsoft.Extensions.AI;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>Obtains the chat client for one step from Prism Gateway (design 05, section 2; GWY-1, GWY-3, GWY-7): a <see cref="ModelRequest"/>
/// with the run's tenant, the agent's model as the target and its fallbacks in order, what the step needs of the model, the instant at which
/// the run's active time ends, and the run, the session, the user, the agent and the step as tags. A client is asked for once for each step
/// that reaches a model; a replayed step asks for none. Refusals of the gateway (an unknown model, a model the tenant may not use, a missing
/// capability) are thrown here, before any provider is called. Nothing here retries: retry and fallback are the gateway's (ADR-014).</summary>
internal sealed class StepModelClientFactory(IModelGateway gateway, IModelCatalogue? catalogue)
{
    /// <summary>The catalogue the chain estimates and checks with, where one is registered.</summary>
    public IModelCatalogue? Catalogue => catalogue;

    /// <summary>The request for the step in flight.</summary>
    /// <param name="context">The run's chain context, after <see cref="RunModelContext.BeginStep"/>.</param>
    /// <param name="messages">The messages the step sends.</param>
    /// <param name="options">The options the step sends.</param>
    /// <returns>The request.</returns>
    public static ModelRequest CreateRequest(RunModelContext context, IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(messages);
        if (context.Step < 0)
        {
            throw new InvalidOperationException("The chain asks for a model only within a step: call BeginStep first.");
        }

        return new ModelRequest
        {
            Tenant = context.Tenant.Value,
            Target = context.Agent.Model,
            Fallbacks = context.Agent.FallbackModels,
            Requires = RequirementsOf(messages, options),
            Deadline = context.Deadline,
            Use = new ModelUse(context.Feature)
            {
                Lane = ModelLane.Interactive,
                Tags = new ModelCallTags
                {
                    RunId = context.Run.ToString(),
                    SessionId = context.Session.ToString(),
                    UserId = context.User?.ToString(),
                    Agent = context.Agent.Name,
                    Step = context.Step,
                },
            },
        };
    }

    /// <summary>What a request needs of every model that could answer it (design 05, section 2): tools where it declares any, structured output
    /// where it asks for a schema, image or file input where its messages carry such parts, and prompt caching where it carries the hint.</summary>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The options.</param>
    /// <returns>The capabilities.</returns>
    public static ModelCapabilities RequirementsOf(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var needs = ModelCapabilities.None;
        if (options?.Tools?.Any(t => t is AIFunctionDeclaration) == true)
        {
            needs |= ModelCapabilities.Tools;
        }

        if (options?.ResponseFormat is ChatResponseFormatJson { Schema: not null })
        {
            needs |= ModelCapabilities.StructuredOutput;
        }

        if (options?.AdditionalProperties?.ContainsKey(GatewayKeys.PromptCacheHint) == true)
        {
            needs |= ModelCapabilities.PromptCaching;
        }

        foreach (var content in messages.SelectMany(m => m.Contents))
        {
            needs |= content switch
            {
                DataContent data when data.HasTopLevelMediaType("image") => ModelCapabilities.ImageInput,
                UriContent uri when uri.HasTopLevelMediaType("image") => ModelCapabilities.ImageInput,
                DataContent or UriContent or HostedFileContent => ModelCapabilities.FileInput,
                _ => ModelCapabilities.None,
            };
        }

        return needs;
    }

    /// <summary>Asks the gateway for the step's client.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="messages">The messages the step sends.</param>
    /// <param name="options">The options the step sends.</param>
    /// <param name="ct">Cancels the resolution.</param>
    /// <returns>The client, for this call only.</returns>
    /// <exception cref="ModelException">The gateway refused the request.</exception>
    public ValueTask<IChatClient> GetChatClientAsync(RunModelContext context, IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        var request = CreateRequest(context, messages, options);
        context.CountRequest();
        return gateway.GetChatClientAsync(request, ct);
    }

    /// <summary>The descriptors of the models the step could be answered from, the target first, asked of the catalogue once in a step.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The descriptors; none where no catalogue is registered.</returns>
    public async ValueTask<IReadOnlyList<ModelDescriptor>> ResolveAsync(RunModelContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (catalogue is null)
        {
            return [];
        }

        if (context.Route is { } known)
        {
            return known.Models;
        }

        var route = await catalogue.ResolveAsync(context.Tenant.Value, context.Agent.Model, context.Agent.FallbackModels, ct);
        context.Remember(route);
        return route.Models;
    }
}
