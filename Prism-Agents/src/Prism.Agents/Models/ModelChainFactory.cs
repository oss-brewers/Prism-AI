using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Gateway;

namespace Prism.Agents.Models;

/// <summary>The model chain of one run, outermost first (design 04, section 5.2; design 05, section 2): the framework's function-invoking
/// client, the step journal, the context strategy, the budget, and beneath it the client that Prism Gateway returns for each call.</summary>
/// <param name="Client">The outermost client, which the inner agent is given as is (<c>UseProvidedChatClientAsIs</c>).</param>
/// <param name="FunctionInvoking">Decorator 1, the framework's loop; its <c>FunctionInvoker</c> is the tool pipeline.</param>
/// <param name="Journal">Decorator 2.</param>
/// <param name="Context">Decorator 3.</param>
/// <param name="Budget">Decorator 4.</param>
internal sealed record ModelChain(IChatClient Client, FunctionInvokingChatClient FunctionInvoking, StepJournalChatClient Journal,
    ContextStrategyChatClient Context, BudgetChatClient Budget);

/// <summary>Builds the model chain of a run (WP-1.4), in the order <c>FunctionInvokingChatClient</c> → <see cref="StepJournalChatClient"/> →
/// <see cref="ContextStrategyChatClient"/> → <see cref="BudgetChatClient"/> → the gateway's client, with the function-invoking client set as
/// design 04, section 5.2 says: one iteration per request, no detailed errors to the model, an unknown call answered as a failed one. Prism
/// Gateway is required: <c>AddPrismGateway</c> registers it, and the host fails at start-up without it (design 05, section 7).</summary>
internal sealed class ModelChainFactory(IServiceProvider services)
{
    /// <summary>Builds the chain for a run.</summary>
    /// <param name="context">The run's chain context.</param>
    /// <param name="journal">Where the step's response is found and recorded.</param>
    /// <param name="configure">Changes to the function-invoking client: its invoker, which is the tool pipeline, and concurrency (AGT-8).</param>
    /// <param name="beneathJournal">A client to put beneath the journal client, over the context strategy, such as the model-call hooks of an
    /// agent that has them (WP-1.10): a replayed step never reaches it, and the journal records what it returns. None by default.</param>
    /// <returns>The chain.</returns>
    /// <exception cref="AgentException"><c>configuration.invalid</c>: no <see cref="IModelGateway"/> is registered.</exception>
    public ModelChain Create(RunModelContext context, IStepResponseJournal journal, Action<FunctionInvokingChatClient>? configure = null,
        Func<IChatClient, IChatClient>? beneathJournal = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(journal);
        var gateway = services.GetService<IModelGateway>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid, MissingGateway));
        var models = new StepModelClientFactory(gateway, services.GetService<IModelCatalogue>());
        var budget = new BudgetChatClient(context, models, services.GetService<Storage.IFileStore>(), services.GetService<ILoggerFactory>()?.CreateLogger<BudgetChatClient>());
        var window = new ContextStrategyChatClient(budget, context, models, services.GetService<ILoggerFactory>()?.CreateLogger<ContextStrategyChatClient>());
        var recorder = new StepJournalChatClient(beneathJournal?.Invoke(window) ?? window, context, journal);
        var invoking = new FunctionInvokingChatClient(recorder, services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance, services)
        {
            MaximumIterationsPerRequest = 1,
            IncludeDetailedErrors = false,
            TerminateOnUnknownCalls = false,
            AllowConcurrentInvocation = false,
        };
        configure?.Invoke(invoking);
        return new ModelChain(invoking, invoking, recorder, window, budget);
    }

    /// <summary>The message of a host without Prism Gateway, with its fix.</summary>
    internal const string MissingGateway =
        "No IModelGateway is registered, and every model call of an agent goes to Prism Gateway (decision D14). Call services.AddPrismGateway(configuration) and add a provider, such as .AddAnthropic(), .AddOpenAI() or .AddOllama(), before the host starts.";
}
