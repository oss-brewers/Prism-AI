using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Knowledge;
using Prism.Agents.Memory;

namespace Prism.Studio.Nodes.Context.Knowledge;

/// <summary>An agent's knowledge, retrieved before the model is called (the plan's mode <c>provider</c>): the user's latest message is the question,
/// sent through the context plane as the run's principal with the layer's pinned retrieval template and datasets; the passages are numbered in the
/// run's source registry and handed to the model as one block of data with their sources, which Prism-Agents journals with it. The runtime asks it
/// once a run, so a step entered again retrieves nothing again. When Prism-RAG cannot be had, it does what the design says: ends the run, goes on
/// without the passages, or has the model say that the documents could not be consulted.</summary>
public sealed class KnowledgeContextProvider : AIContextProvider
{
    private readonly KnowledgeRuntime _runtime;

    /// <summary>Creates the provider.</summary>
    /// <param name="runtime">What knowledge shares at run time.</param>
    /// <param name="knowledge">The layer, as the plan names it.</param>
    /// <param name="key">The provider's key, which its passages' origin is.</param>
    public KnowledgeContextProvider(KnowledgeRuntime runtime, KnowledgeBinding knowledge, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        Knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        Key = key;
    }

    /// <summary>The layer, as the plan names it.</summary>
    public KnowledgeBinding Knowledge { get; }

    /// <summary>The provider's key.</summary>
    public string Key { get; }

    /// <inheritdoc />
    /// <remarks>Its key, so that two layers' knowledge in one agent keep their state apart.</remarks>
    public override IReadOnlyList<string> StateKeys => ["studio-" + Key];

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (MemoryScope.Of(context.Agent) is not { } scope)
        {
            return new AIContext();
        }

        var question = (context.AIContext.Messages ?? [])
            .LastOrDefault(m => m.Role == ChatRole.User && m.GetAgentRequestMessageSourceType() != AgentRequestMessageSourceType.ChatHistory)?.Text;
        if (string.IsNullOrWhiteSpace(question))
        {
            return new AIContext();
        }

        try
        {
            var registry = context.Agent.GetService<ISourceRegistry>();
            var found = await _runtime.RetrieveAsync(Knowledge, question, topN: null, new RetrievalCall(scope.Tenant, scope.Run, scope.User, registry, Key, Key), cancellationToken);
            if (found.Passages.Count == 0)
            {
                return new AIContext();
            }

            return new AIContext { Messages = [KnowledgeSources.Attach(new ChatMessage(ChatRole.User, KnowledgeRuntime.Format(found)), found.Sources)] };
        }
        catch (KnowledgeUnavailableException) when (Knowledge.OnFailure != KnowledgeFailureMode.Fail)
        {
            return Knowledge.OnFailure == KnowledgeFailureMode.Say
                ? new AIContext { Messages = [new ChatMessage(ChatRole.User, KnowledgeRuntime.SayUnavailable)] }
                : new AIContext();
        }
    }
}
