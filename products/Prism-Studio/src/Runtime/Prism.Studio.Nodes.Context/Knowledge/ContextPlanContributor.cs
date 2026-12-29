using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Studio.Nodes.Context.Memory;
using Prism.Studio.Plans;
using Prism.Studio.Runtime;

namespace Prism.Studio.Nodes.Context.Knowledge;

/// <summary>The agent builder's handling of <c>context[]</c> (L05, section 3.2; T10.5): for knowledge, the provider that retrieves before the model is
/// called, the tool the model calls, or both, as the plan's mode says, each bound to the plan's binding, pinned retrieval template and datasets with
/// its <c>onFailure</c>; for memory, the memory provider with the plan's access. Everything is added in the plan's order, with nothing from the clock
/// or the request, so that two builds of one artefact hash alike.</summary>
public sealed class ContextPlanContributor(KnowledgeRuntime runtime) : IAgentPlanContributor
{
    /// <summary>The time a retrieval may take before Prism-Agents gives up on the provider; the plane's own timeouts come first.</summary>
    public static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(40);

    /// <inheritdoc />
    public bool Handles(AgentPlan plan) => plan?.Context.Count > 0;

    /// <inheritdoc />
    public ValueTask ApplyAsync(AgentPlan plan, AgentBuilder builder, AgentBuildContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(builder);
        var knowledge = 0;
        var tools = 0;
        var memories = 0;
        foreach (var entry in plan.Context)
        {
            switch (entry.Kind)
            {
                case "knowledge":
                    var bound = new KnowledgeBinding(entry.Binding, entry.Retrieval, entry.Datasets, KnowledgeBinding.Mode(entry.OnFailure));
                    knowledge++;
                    if (entry.Mode is "provider" or "both")
                    {
                        var key = knowledge == 1 ? "knowledge" : $"knowledge-{knowledge}";
                        builder.AddContextProvider(new KnowledgeContextProvider(runtime, bound, key), new ContextProviderOptions
                        {
                            Key = key,
                            Cadence = ContextCadence.Run,
                            Timeout = ProviderTimeout,
                            OnFailure = bound.OnFailure == KnowledgeFailureMode.Fail ? ContextProviderFailure.FailRun : ContextProviderFailure.Continue,
                        });
                    }

                    if (entry.Mode is "tools" or "both")
                    {
                        tools++;
                        builder.AddTools(new KnowledgeToolProvider(runtime, bound, tools == 1 ? "knowledge_search" : $"knowledge_search_{tools}"));
                    }

                    break;
                case "memory" when entry.Memory is { Length: > 0 } memory:
                    memories++;
                    builder.AddMemory(new ContextMemoryProvider(runtime, entry.Binding, memory, entry.Access), new ContextProviderOptions
                    {
                        Key = memories == 1 ? "memory" : $"memory-{memories}",
                        Cadence = ContextCadence.Run,
                        Timeout = ProviderTimeout,
                        OnFailure = ContextProviderFailure.Continue,
                    });
                    break;
                default:
                    throw new AgentBuildException(new Error(AgentPlanBuilderV1.UnsupportedPart,
                        $"The agent '{plan.Name}' has a context entry of kind '{entry.Kind}' that this runtime cannot build: knowledge, or memory with a memory.", ErrorKind.Unprocessable));
            }
        }

        return ValueTask.CompletedTask;
    }
}
