using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Knowledge;
using Prism.Agents.Memory;

namespace Prism.Agents.PrismRag;

/// <summary>Retrieves passages from the tenant's Prism-RAG for the user's latest message before the model is called, and supplies them as one
/// delimited block of data (design 07, section 6.4; CTX-2, CTX-3). It sends the message and the definition's options to Prism-RAG's retrieval
/// route, as the run's user (CTX-5) and within the agent's datasets narrowed by the tenant's (CTX-6); keeps the passages in Prism-RAG's order up
/// to <see cref="PrismRagRetrievalOptions.PassageTokenBudget"/>; numbers each in the run's source registry; and hands their sources to the
/// journal with the block (CTX-7). The runtime asks it once per run and journals what it supplied, so a replayed step retrieves nothing again.
/// When Prism-RAG cannot be had, the run ends with <c>knowledge.unavailable</c> or, under <see cref="KnowledgeFailure.Continue"/>, goes on with
/// a note to the model that says why (CTX-10). Every retrieval has its span, metrics and audit record (CTX-11).</summary>
public sealed class PrismRagContextProvider : AIContextProvider
{
    /// <summary>The origin of the provider's passages in the source registry and the audit trail: <c>provider</c>.</summary>
    public const string Origin = "provider";

    /// <summary>Creates the provider.</summary>
    /// <param name="options">The definition's retrieval options.</param>
    /// <exception cref="AgentConfigurationException">The options are not valid.</exception>
    public PrismRagContextProvider(PrismRagRetrievalOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Problems() is { Count: > 0 } problems)
        {
            throw new AgentConfigurationException(problems);
        }

        Options = options;
    }

    /// <summary>The definition's retrieval options.</summary>
    public PrismRagRetrievalOptions Options { get; }

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (MemoryScope.Of(context.Agent) is not { Run: { } run } scope)
        {
            return new AIContext();
        }

        // No retrieval without a message of the user's to retrieve for.
        var question = (context.AIContext.Messages ?? []).LastOrDefault(m => m.Role == ChatRole.User && m.GetAgentRequestMessageSourceType() != AgentRequestMessageSourceType.ChatHistory)?.Text;
        if (string.IsNullOrWhiteSpace(question))
        {
            return new AIContext();
        }

        var runtime = Runtime(context.Agent);
        var connection = await runtime.ConnectionAsync(scope.Tenant, cancellationToken);
        if (connection is null)
        {
            return new AIContext();
        }

        var datasets = connection.Scope(Options.Datasets);
        if (datasets.Count == 0)
        {
            return new AIContext();
        }

        var registry = context.Agent.GetService<ISourceRegistry>();
        var facts = new RetrievalFacts { Tenant = scope.Tenant, Run = run, Step = registry?.StepIndex, Agent = scope.Agent, User = scope.User, Origin = Origin, Datasets = datasets, Query = question };
        var capture = await runtime.CapturesAsync(scope.Tenant, cancellationToken);
        var span = runtime.StartSpan(facts, capture);
        var started = runtime.Time.GetTimestamp();
        PrismRagIdentityKind? identity = null;
        try
        {
            IReadOnlyList<RetrievedPassage> found;
            using (var call = await runtime.OpenAsync(connection, run, scope.User, Options.AllowServiceIdentity, Options.Timeout, cancellationToken))
            {
                identity = call.Identity;
                found = await call.Api.RetrieveAsync(PrismRagRequests.Retrieval(question, datasets, Options), cancellationToken);
            }

            // Prism-RAG's order, up to the budget; the passages are numbered in the run's registry before they reach the model.
            var kept = new List<RetrievedPassage>();
            var tokens = 0;
            foreach (var passage in found.Where(p => datasets.Contains(p.Dataset, StringComparer.Ordinal)))
            {
                var cost = KnowledgeFormatter.Tokens(passage.Text) + 16;
                if (tokens + cost > Options.PassageTokenBudget)
                {
                    break;
                }

                tokens += cost;
                kept.Add(passage);
            }

            var sources = await Register(registry, kept, cancellationToken);
            var text = KnowledgeFormatter.Knowledge([.. sources.Select((s, i) => (s, kept[i].Text))], Options.Cite ? Options.CitationInstruction ?? PrismRagRetrievalOptions.DefaultCitationInstruction : null);
            await runtime.EndAsync(facts, span, started, identity, kept.Count, null, capture ? text : null, cancellationToken);
            var message = KnowledgeSources.Attach(new ChatMessage(ChatRole.User, text), sources);
            return new AIContext { Messages = [message] };
        }
        catch (KnowledgeUnavailableException failure)
        {
            runtime.LogFailure(facts, failure);
            await runtime.EndAsync(facts, span, started, identity, 0, failure, null, cancellationToken);
            if (Options.OnUnavailable == KnowledgeFailure.FailRun)
            {
                throw;
            }

            // Continue: the run goes on, and the model is told that knowledge was not available and why (design 07, section 6.8).
            return new AIContext { Messages = [new ChatMessage(ChatRole.User, Note(failure))] };
        }
    }

    /// <summary>What the model is told when knowledge was not available and the run goes on.</summary>
    /// <param name="failure">Why.</param>
    /// <returns>The note.</returns>
    internal static string Note(KnowledgeUnavailableException failure) =>
        $"Knowledge was not available for this question ({KnowledgeUnavailableException.CauseName(failure.Cause)}). Say that you could not consult the documents, and do not invent their content.";

    internal static PrismRagRuntime Runtime(AIAgent agent) =>
        agent.GetService<IServiceProvider>()?.GetService<PrismRagRuntime>()
        ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            "The agent retrieves from Prism-RAG, and the host has not added the connection. Call AddPrismRag on the builder of Prism-Agents."));

    private static async ValueTask<IReadOnlyList<SourceReference>> Register(ISourceRegistry? registry, List<RetrievedPassage> kept, CancellationToken ct)
    {
        var passages = kept.Select(Passage).ToList();
        if (registry is not null)
        {
            return await registry.RegisterAsync(Origin, "context", passages, [], ct);
        }

        // Outside a run of Prism-Agents' journal, the passages are numbered in their order.
        return [.. passages.Select((p, i) => new SourceReference(i + 1, p.Dataset, p.Document, p.DocumentName, p.Chunk, p.Pages, p.Positions, p.Score, p.Url) { Origin = Origin })];
    }

    internal static SourcePassage Passage(RetrievedPassage p) =>
        new(p.Dataset, p.Document, p.Chunk) { DocumentName = p.DocumentName, Pages = p.Pages, Positions = p.Positions, Score = p.Score, Url = p.Url };
}
