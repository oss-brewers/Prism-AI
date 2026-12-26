using PrismRag.Abstractions.Access;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Agents;
using PrismRag.AI.Context;
using PrismRag.AI.Conversations;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Text;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Completions;

/// <summary>A question to an assistant, as the completion service takes it.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Assistant">The assistant.</param>
/// <param name="Request">The request.</param>
internal sealed record CompletionCommand(WorkspaceId Workspace, AssistantId Assistant, CompletionRequest Request)
{
    /// <summary>The user a visitor's question is answered as: the assistant's owner (FR-CHAT-019); the caller when null.</summary>
    public UserId? Actor { get; init; }

    /// <summary>The visitor the conversation is for, as <see cref="Domain.Conversation.ExternalUser"/> keeps it.</summary>
    public string? ExternalUser { get; init; }
}

/// <summary>Asks the last question of a conversation again, in place of its last answer (FR-CHAT-014).</summary>
internal sealed record RegenerateCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, IReadOnlyDictionary<string, string>? Variables)
{
    public CompletionCommand ToCompletion(bool stream) => new(Workspace, Assistant, new CompletionRequest { Conversation = Conversation, Variables = Variables, ReplaceLast = true, Stream = stream });
}

/// <summary>Asks a changed question in place of the conversation's last exchange (FR-CHAT-014).</summary>
internal sealed record EditAndResendCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, string Question, IReadOnlyDictionary<string, string>? Variables)
{
    public CompletionCommand ToCompletion(bool stream) => new(Workspace, Assistant, new CompletionRequest(Question) { Conversation = Conversation, Variables = Variables, ReplaceLast = true, Stream = stream });
}

/// <summary>
/// Answers a question to an assistant (design document 06, section 12): it loads the assistant and the conversation,
/// resolves the chat model and shares out its context window, retrieves the knowledge and stops early when nothing is
/// found and the assistant has an empty response, runs the agent streaming, attributes the citations, and stores the
/// question and the answer in one transaction with the event <see cref="MessageCompleted"/>. The answer runs apart from
/// the request that asked for it, so that a client may reconnect; its events are kept by <see cref="CompletionRuns"/>.
/// </summary>
internal sealed partial class CompletionService(IServiceScopeFactory scopes, CompletionRuns runs, IWorkspaceContext workspace, TimeProvider timeProvider, IOptions<CompletionOptions> options, ILogger<CompletionService> logger)
{
    /// <summary>The source of the completion traces; a turn is one trace from retrieval to the stored answer.</summary>
    public static readonly ActivitySource Telemetry = new("Prism.Rag.Conversations");

    /// <summary>The feature the model calls are counted against.</summary>
    public const string Feature = "chat.completion";

    /// <summary>One retrieval, then the answer (FR-CHAT-011).</summary>
    public const string NaiveMode = "naive";

    /// <summary>An investigation with tools, then the answer (FR-RET-050).</summary>
    public const string AgenticMode = "agentic";

    /// <summary>The turns before a question that retrieval's multi-turn rewrite reads.</summary>
    public const int MultiTurnRewriteTurns = 6;

    /// <summary>
    /// Starts the answer and waits until its first event, or until it is refused; the answer then runs on its own.
    /// </summary>
    public async Task<Result<CompletionRun>> StartAsync(CompletionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if ((command.Actor ?? workspace.User) is not { } user)
        {
            return Assistants.NotFound;
        }

        var conversation = command.Request.Conversation ?? ConversationId.New(new IdFactory(timeProvider));
        if (runs.TryBegin(conversation, command.Assistant, user) is not { } run)
        {
            return Error.Conflict(CompletionErrors.InProgress, "The conversation is answering a question already. Wait for the answer, or cancel it.");
        }

        var role = workspace.Role;
        var activity = Activity.Current;
        _ = Task.Run(() => ExecuteAsync(command, conversation, user, role, activity, run), CancellationToken.None);
        var started = await run.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
        return started.IsFailure ? started.Error : run;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The answer of conversation {Conversation} failed.")]
    private static partial void LogFailed(ILogger logger, Exception exception, ConversationId conversation);

    private async Task ExecuteAsync(CompletionCommand command, ConversationId conversationId, UserId user, WorkspaceRole? role, Activity? parent, CompletionRun run)
    {
        using var activity = Telemetry.StartActivity("chat.completion", ActivityKind.Internal, parent?.Context ?? default);
        activity?.SetTag("prism.rag.assistant", command.Assistant.ToString());
        activity?.SetTag("prism.rag.conversation", conversationId.ToString());
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            using var acting = WorkspaceScope.Begin(command.Workspace, user, role);
            var turn = new CompletionTurn(scope.ServiceProvider, command, conversationId, run, timeProvider, options.Value);
            run.Finish(await turn.RunAsync(run.Cancellation).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (run.Cancellation.IsCancellationRequested)
        {
            // Cancelled before the model was reached; nothing was stored.
            var cancelled = Error.Conflict(CompletionErrors.Cancelled, "The answer was cancelled.");
            if (run.Started.IsCompleted)
            {
                run.Add(CompletionEvents.Error, new CompletionEvent { Code = cancelled.Code, Detail = cancelled.Message });
            }

            run.Finish(cancelled);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            LogFailed(logger, exception, conversationId);
            var error = Error.Unexpected(CompletionErrors.ModelFailed, "The answer failed.");
            if (run.Started.IsCompleted)
            {
                run.Add(CompletionEvents.Error, new CompletionEvent { Code = error.Code, Detail = error.Message });
            }

            run.Finish(error);
        }
        finally
        {
            runs.Retire(run);
        }
    }
}

/// <summary>One answer, step by step, in the scope of its own run.</summary>
internal sealed class CompletionTurn(IServiceProvider services, CompletionCommand command, ConversationId conversationId, CompletionRun run, TimeProvider timeProvider, CompletionOptions options)
{
    private readonly ConversationsDbContext _context = services.GetRequiredService<ConversationsDbContext>();
    private readonly IWorkspaceContext _workspace = services.GetRequiredService<IWorkspaceContext>();
    private readonly CompletionEventProjector _projector = new();
    private readonly IdFactory _ids = new(timeProvider);
    private int _reserved;

    public async Task<Result<CompletionResponse>> RunAsync(CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (await Assistants.FindOwnAsync(_context, _workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Refuse(Assistants.NotFound);
        }

        if (Check(request) is { } invalid)
        {
            return Refuse(invalid);
        }

        // The agentic mode investigates the assistant's datasets, with its own model when it has one (FR-RET-050).
        var agentic = request.Mode == CompletionService.AgenticMode;
        if (agentic && assistant.Datasets.Count == 0)
        {
            return Refuse(new ValidationError([new("mode", "The agentic mode investigates the assistant's datasets, and it has none.")], CompletionErrors.Invalid));
        }

        if (agentic && services.GetService<AgenticRetrievalAgentBuilder>() is null)
        {
            return Refuse(Error.Unprocessable(CompletionErrors.Invalid, "The agentic mode is not available: the agentic retrieval tools are not installed."));
        }

        var effort = EffortBudget.Parse(request.Effort) ?? EffortBudget.Parse(assistant.Agentic.Effort) ?? EffortLevel.Medium;

        // The web is searched only for an assistant that has a web search (FR-CHAT-012); a client hides the toggle otherwise.
        if (request.WebSearch && (assistant.WebSearch is null || agentic))
        {
            return Refuse(new ValidationError([new("webSearch", agentic ? "The agentic mode searches the datasets only." : "The assistant has no web search.")], CompletionErrors.Invalid));
        }

        // The conversation to continue, or a new one; a replacement needs an exchange to replace.
        Conversation conversation;
        var isNew = request.Conversation is null;
        if (isNew)
        {
            var started = Conversation.Start(conversationId, command.Workspace, assistant.Id, assistant.OwnerUserId, null, timeProvider.GetUtcNow());
            conversation = started.Value;
            conversation.External(command.ExternalUser);
        }
        else if (await Application.Conversations.FindAsync(_context, _workspace, assistant.Id, conversationId, withMessages: true, cancellationToken, command.ExternalUser).ConfigureAwait(false) is { } found)
        {
            conversation = found;
        }
        else
        {
            return Refuse(Application.Conversations.NotFound);
        }

        var replaced = request.ReplaceLast ? LastExchange(conversation) : [];
        if (request.ReplaceLast && replaced.Count == 0)
        {
            return Refuse(new ValidationError([new("replaceLast", "The conversation has no exchange to replace.")], CompletionErrors.Invalid));
        }

        var question = request.Question?.Trim() is { Length: > 0 } asked ? asked : replaced.FirstOrDefault(message => message.Role == Message.UserRole)?.Content ?? string.Empty;
        if (question.Length is 0 or > Conversation.MaximumContentLength)
        {
            return Refuse(new ValidationError([new("question", $"Ask a question of 1 to {Conversation.MaximumContentLength} characters.")], CompletionErrors.Invalid));
        }

        var declared = assistant.Variables.Select(variable => new PromptVariableSpec(variable.Key, variable.Optional)).ToList();
        var prompt = VariableContextProvider.Resolve(assistant.SystemPrompt, declared, request.Variables, null);
        if (prompt.IsFailure)
        {
            return Refuse(prompt.Error);
        }

        // The chat model, and how its context window is shared out (design document 06, section 12, step 4).
        var models = services.GetRequiredService<IPlatformModelResolver>();
        // A comparison of models names the one that answers (FR-CHAT-018); otherwise the assistant's, or its agentic model.
        var model = request.ChatModel is { Length: > 0 } chosen ? ModelRef.Parse(chosen) : ModelRef.Parse(agentic && assistant.Agentic.Model is { Length: > 0 } decision ? decision : assistant.ChatModel);
        IChatClient client;
        ModelDescriptor descriptor;
        try
        {
            descriptor = await models.DescribeAsync(model, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return Refuse(failure.Error);
        }

        if (!descriptor.Capabilities.HasFlag(ModelCapabilities.Chat))
        {
            return Refuse(Error.Unprocessable(ModelsErrorCodes.CapabilityMissing, $"{model} is not a chat model."));
        }

        // The files attached for this question (FR-CHAT-013): documents as text within a budget, images for a model that reads them.
        var attached = await ChatAttachments.ForQuestionAsync(services, assistant.Id, command.ExternalUser, request.Attachments, cancellationToken).ConfigureAwait(false);
        if (attached.IsFailure)
        {
            return Refuse(attached.Error);
        }

        var images = AttachmentContextProvider.Images(attached.Value.Images, descriptor.Capabilities);
        if (images.IsFailure)
        {
            return Refuse(images.Error);
        }

        try
        {
            client = await models.GetChatClientAsync(model, new ModelUse(CompletionService.Feature, assistant.Id.ToString()) { Lane = ModelLane.Interactive }, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return Refuse(failure.Error);
        }

        using var ownedClient = client;

        var counter = services.GetRequiredService<ITokenCounterProvider>().For(descriptor);
        var window = descriptor.ContextWindow ?? options.DefaultContextWindow;
        var output = Math.Min(request.Generation?.MaxOutputTokens ?? assistant.Generation.MaxOutputTokens, descriptor.MaxOutputTokens ?? int.MaxValue);
        var fitter = new MessageFitter(counter);
        var exclude = replaced.Select(message => message.Id).ToHashSet();

        // The stored history, or the one a client that keeps its own sent with a new conversation.
        IReadOnlyList<HistoryMessage> given = isNew && request.History is { Count: > 0 } sent
            ? [.. sent.Select(message => new HistoryMessage(message.Role, message.Content))]
            : [.. conversation.Messages.Where(message => !exclude.Contains(message.Id)).Select(message => new HistoryMessage(message.Role, message.Content))];
        var reader = isNew && request.History is { Count: > 0 }
            ? new GivenHistoryReader(given)
            : (IConversationHistoryReader)new ExcludingHistoryReader(services.GetRequiredService<IConversationHistoryReader>(), exclude, _context);
        var history = given.Select(message => new ChatMessage(message.Role == Message.UserRole ? ChatRole.User : ChatRole.Assistant, message.Content)).ToList();
        // The answer may take at most half the window, so that a small window still leaves room for the question.
        _reserved = Math.Min(output, Math.Max(window / 2, 1));
        var allocation = TokenBudget.For(window, _reserved, counter)
            .Allocate(counter.Count(KnowledgeFormatter.Place(prompt.Value, assistant.Datasets.Count > 0 ? KnowledgeFormatter.CitationInstruction : null)), history.Sum(fitter.Cost), counter.Count(question));
        if (allocation.IsFailure)
        {
            return Refuse(allocation.Error);
        }

        var answerId = _ids.NewGuid();
        run.Start(new CompletionStart(conversation.Id, answerId));
        run.Add(CompletionEvents.Started, new CompletionEvent
        {
            Conversation = conversation.Id,
            Message = answerId,
            Mode = agentic ? CompletionService.AgenticMode : CompletionService.NaiveMode,
            Effort = agentic ? EffortBudget.Name(effort) : null,
        });

        if (agentic)
        {
            var attachedText = new AttachmentContextProvider(attached.Value.Texts, allocation.Value.Knowledge, counter.Count);
            var investigated = await InvestigateAsync(assistant, client, effort, window, attachedText, conversation.Id, history.Count == 0 ? null : allocation.Value.History, reader, counter, new ChatMessage(ChatRole.User, [new TextContent(question), .. images.Value]), cancellationToken).ConfigureAwait(false);
            if (investigated.IsFailure)
            {
                return Fail(investigated.Error);
            }

            var citedAgentic = await CiteAgenticAsync(assistant, investigated.Value, cancellationToken).ConfigureAwait(false);
            run.Add(CompletionEvents.Citations, new CompletionEvent { Citations = citedAgentic.Citations, References = citedAgentic.Sources });
            await SuggestAsync(assistant, question, citedAgentic.Text, run, cancellationToken).ConfigureAwait(false);
            var agenticUsage = _projector.Usage;
            var storedAgentic = await StoreAsync(conversation, isNew, replaced, question, answerId, citedAgentic, agenticUsage, CompletionService.AgenticMode).ConfigureAwait(false);
            if (storedAgentic.IsFailure)
            {
                return Fail(storedAgentic.Error);
            }

            run.Add(CompletionEvents.Usage, new CompletionEvent { Usage = agenticUsage });
            run.Add(CompletionEvents.Completed, new CompletionEvent { FinishReason = _projector.FinishReason ?? "stop", Answer = storedAgentic.Value.Answer });
            return storedAgentic.Value;
        }

        // The knowledge, retrieved before the model is called, so that an empty result can stop early.
        // The attached text shares the knowledge's budget: all of it without datasets, half of it with them.
        var attachmentBudget = attached.Value.Texts.Count == 0 ? 0 : assistant.Datasets.Count > 0 ? allocation.Value.Knowledge / 2 : allocation.Value.Knowledge;
        var attachments = new AttachmentContextProvider(attached.Value.Texts, attachmentBudget, counter.Count);
        var knowledge = new KnowledgeContextProvider(services.GetRequiredService<IRetrievalService>(), new KnowledgeSettings(assistant.Datasets, assistant.Retrieval), counter)
        {
            Budget = allocation.Value.Knowledge - (attachments.Text is { } text ? counter.Count(text) : 0),
            PlacedInInstructions = true,
            Sql = services.GetService<ISqlAnswerService>(),
            Web = request.WebSearch && assistant.WebSearch is { } search ? WebKnowledge.For(services, search) : null,
        };
        KnowledgeContext prepared;
        if (knowledge.HasKnowledge)
        {
            // The turns before the question, for the multi-turn rewrite when the assistant turns it on (FR-RET-010).
            IReadOnlyList<RetrievalTurn> turns = [.. given.TakeLast(CompletionService.MultiTurnRewriteTurns).Select(message => new RetrievalTurn(message.Role, message.Content))];
            var retrieved = await knowledge.RetrieveAsync(question, cancellationToken, turns).ConfigureAwait(false);
            if (retrieved.IsFailure)
            {
                return Fail(retrieved.Error);
            }

            prepared = retrieved.Value;
            run.Add(CompletionEvents.RetrievalCompleted, Retrieval(prepared));
        }
        else
        {
            prepared = KnowledgeContext.None(question);
        }

        if (knowledge.HasDatasets && prepared.IsEmpty && assistant.EmptyResponse is { } emptyResponse)
        {
            _projector.Answer(emptyResponse);
            run.Add(CompletionEvents.ContentDelta, new CompletionEvent { Text = _projector.Text });
        }
        else
        {
            var generated = await GenerateAsync(assistant, client, counter, knowledge, attachments, declared, conversation.Id, history.Count == 0 ? null : allocation.Value.History, reader, new ChatMessage(ChatRole.User, [new TextContent(question), .. images.Value]), cancellationToken).ConfigureAwait(false);
            if (generated is { } failure)
            {
                return Fail(failure);
            }
        }

        // The citations (design document 06, section 13), then the exchange stored with its event.
        var cited = await CiteAsync(assistant, prepared, cancellationToken).ConfigureAwait(false);
        run.Add(CompletionEvents.Citations, new CompletionEvent { Citations = cited.Citations, References = cited.Sources });
        await SuggestAsync(assistant, question, cited.Text, run, cancellationToken).ConfigureAwait(false);
        var usage = _projector.Usage;
        var stored = await StoreAsync(conversation, isNew, replaced, question, answerId, cited, usage, CompletionService.NaiveMode).ConfigureAwait(false);
        if (stored.IsFailure)
        {
            return Fail(stored.Error);
        }

        run.Add(CompletionEvents.Usage, new CompletionEvent { Usage = usage });
        run.Add(CompletionEvents.Completed, new CompletionEvent { FinishReason = _projector.FinishReason ?? "stop", Answer = stored.Value.Answer });
        return stored.Value;
    }

    private static ValidationError? Check(CompletionRequest request)
    {
        var failures = new List<KeyValuePair<string, string>>();
        if (request.Generation is { } generation)
        {
            Range(failures, "generation.temperature", generation.Temperature, 0, 2);
            Range(failures, "generation.topP", generation.TopP, 0, 1);
            Range(failures, "generation.presencePenalty", generation.PresencePenalty, -2, 2);
            Range(failures, "generation.frequencyPenalty", generation.FrequencyPenalty, -2, 2);
            if (generation.MaxOutputTokens is < 1)
            {
                failures.Add(new("generation.maxOutputTokens", "The most tokens of an answer is at least 1."));
            }
        }

        if (request.History is { } history && history.Any(message => message.Role is not (Message.UserRole or Message.AssistantRole) || string.IsNullOrWhiteSpace(message.Content)))
        {
            failures.Add(new("history", "A message of the history is a user's or an assistant's, and says something."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, CompletionErrors.Invalid);
        }

        if (request.ChatModel is { Length: > 0 } chosen && !ModelRef.TryParse(chosen, out _))
        {
            return new ValidationError([new("chatModel", "Write the model as model@instance@provider, such as gpt-4o@main@openai.")], CompletionErrors.Invalid);
        }

        if (request.Mode is not (null or CompletionService.NaiveMode or CompletionService.AgenticMode))
        {
            return new ValidationError([new("mode", "The mode is naive or agentic.")], CompletionErrors.Invalid);
        }

        return request.Effort is not null && EffortBudget.Parse(request.Effort) is null
            ? new ValidationError([new("effort", "The effort is low, medium, high or ultra.")], CompletionErrors.Invalid)
            : null;
    }

    private static void Range(List<KeyValuePair<string, string>> failures, string field, double? value, double low, double high)
    {
        if (value is { } given && (given < low || given > high || double.IsNaN(given)))
        {
            failures.Add(new(field, $"Give a value from {low} to {high}."));
        }
    }

    // The last question and its answer.
    private static List<Message> LastExchange(Conversation conversation)
    {
        var messages = conversation.Messages;
        var last = messages.Count - 1;
        while (last >= 0 && messages[last].Role != Message.UserRole)
        {
            last--;
        }

        return last < 0 ? [] : [.. messages.Skip(last)];
    }

    private static CompletionEvent Retrieval(KnowledgeContext knowledge) => new()
    {
        Query = knowledge.Question,
        Retrieved = knowledge.Retrieved.Count,
        Supplied = knowledge.Sources.Count,
        Total = knowledge.Total,
        Table = knowledge.Sql,
        Note = knowledge.Note,
        Documents = [.. knowledge.Sources.Where(source => source.Document is not null)
            .GroupBy(source => source.Document!.Value)
            .Select(group => new CompletionDocument(group.Key, group.First().DocumentName ?? string.Empty, group.Count()))],
    };

    private async Task<Error?> GenerateAsync(Assistant assistant, IChatClient client, ITokenCounter counter, KnowledgeContextProvider knowledge, AttachmentContextProvider attachments, IReadOnlyList<PromptVariableSpec> declared, ConversationId conversation, int? historyBudget, IConversationHistoryReader reader, ChatMessage question, CancellationToken cancellationToken)
    {
        var generation = assistant.Generation;
        var overrides = command.Request.Generation;
        var spec = new AgentSpec(assistant.Name)
        {
            Generation = new AgentGeneration(
                (float)(overrides?.Temperature ?? generation.Temperature),
                (float)(overrides?.TopP ?? generation.TopP),
                (float)(overrides?.PresencePenalty ?? generation.PresencePenalty),
                (float)(overrides?.FrequencyPenalty ?? generation.FrequencyPenalty),
                _reserved),
            ContextProviders = [knowledge, new VariableContextProvider(assistant.SystemPrompt, declared, command.Request.Variables, () => knowledge.HasDatasets ? knowledge.Prepared?.Text : null), attachments],
            History = historyBudget is { } budget ? new ConversationHistoryProvider(reader, conversation, budget, text => counter.Count(text) + TokenCounterBase.PerMessage) : null,
            MaximumIterations = 1,
        };
        var agent = services.GetRequiredService<AgentFactory>().Create(client, spec);
        try
        {
            var session = await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            await foreach (var update in agent.RunStreamingAsync(question, session, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                foreach (var (name, data) in _projector.Project(update))
                {
                    run.Add(name, data);
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error.Conflict(CompletionErrors.Cancelled, "The answer was cancelled.");
        }
        catch (KnowledgeRetrievalException failure)
        {
            return failure.Error;
        }
        catch (Exception failure) when (failure is PortException or HttpRequestException)
        {
            return failure is PortException port ? ModelErrors.From(port) : Error.DependencyFailed(CompletionErrors.ModelFailed, "The model could not be reached.");
        }
    }

    // The investigation (design document 04, section 11): the agent's tool calls as progress, its last turn as the answer.
    private async Task<Result<IReadOnlyList<SuppliedSource>>> InvestigateAsync(Assistant assistant, IChatClient client, EffortLevel effort, int window, AttachmentContextProvider attachments, ConversationId conversation, int? historyBudget, IConversationHistoryReader reader, ITokenCounter counter, ChatMessage question, CancellationToken cancellationToken)
    {
        var generation = assistant.Generation;
        var overrides = command.Request.Generation;
        var sources = new RunSourceCollector();
        var builder = services.GetRequiredService<AgenticRetrievalAgentBuilder>();

        // The navigation tools are offered when the datasets have compiled artifacts (design document 06, section 14.1).
        var hasArtifacts = services.GetService<PrismRag.Abstractions.Documents.INavigationService>() is { } navigation
            && await navigation.HasArtifactsAsync(assistant.Datasets, cancellationToken).ConfigureAwait(false);
        using var investigation = await builder.BuildAsync(
            new AgenticAgentRequest(client, new AgenticToolsetRequest(assistant.Datasets, sources) { HasArtifacts = hasArtifacts })
            {
                Instructions = AgenticTemplate.Effective(assistant.AgenticTemplate),
                Effort = effort,
                ContextWindow = window,
                Generation = new AgentGeneration(
                    (float)(overrides?.Temperature ?? generation.Temperature),
                    (float)(overrides?.TopP ?? generation.TopP),
                    (float)(overrides?.PresencePenalty ?? generation.PresencePenalty),
                    (float)(overrides?.FrequencyPenalty ?? generation.FrequencyPenalty),
                    _reserved),
                History = historyBudget is { } budget ? new ConversationHistoryProvider(reader, conversation, budget, text => counter.Count(text) + TokenCounterBase.PerMessage) : null,
                ContextProviders = [attachments],
            },
            cancellationToken).ConfigureAwait(false);
        try
        {
            var session = await investigation.Agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            await foreach (var update in investigation.Agent.RunStreamingAsync(question, session, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                foreach (var (name, data) in _projector.ProjectAgentic(update, investigation.Progress))
                {
                    run.Add(name, data);
                }
            }

            var (answerEvent, answer) = _projector.EndAgentic();
            run.Add(answerEvent, answer);
            return Result.Success(sources.Sources);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error.Conflict(CompletionErrors.Cancelled, "The answer was cancelled.");
        }
        catch (Exception failure) when (failure is PortException or HttpRequestException)
        {
            return failure is PortException port ? ModelErrors.From(port) : Error.DependencyFailed(CompletionErrors.ModelFailed, "The model could not be reached.");
        }
    }

    // The agent read its evidence itself: its markers are checked against what its tools returned, and no sentence is
    // attributed by similarity (design document 06, section 14.3).
    private async Task<CitedAnswer> CiteAgenticAsync(Assistant assistant, IReadOnlyList<SuppliedSource> sources, CancellationToken cancellationToken)
    {
        var citations = services.GetRequiredService<ICitationService>();
        var options = new CitationOptions { Enabled = assistant.Features.Citations && sources.Count > 0, Similarity = false };
        return await citations.AttributeAsync(_projector.Text, sources, options, cancellationToken).ConfigureAwait(false);
    }

    // The follow-up questions, when the assistant suggests them (FR-CHAT-017); a failure leaves them out.
    private async Task SuggestAsync(Assistant assistant, string question, string answer, CompletionRun run, CancellationToken cancellationToken)
    {
        if (!assistant.Features.RelatedQuestions || string.IsNullOrWhiteSpace(answer))
        {
            return;
        }

        var questions = await RelatedQuestions.SuggestAsync(services.GetRequiredService<IPlatformModelResolver>(), assistant, question, answer, cancellationToken).ConfigureAwait(false);
        if (questions.Count > 0)
        {
            run.Add(CompletionEvents.RelatedQuestions, new CompletionEvent { Questions = questions });
        }
    }

    private async Task<CitedAnswer> CiteAsync(Assistant assistant, KnowledgeContext knowledge, CancellationToken cancellationToken)
    {
        var citations = services.GetRequiredService<ICitationService>();
        var options = new CitationOptions { Enabled = assistant.Features.Citations && knowledge.Sources.Count > 0, EmbeddingModel = knowledge.EmbeddingModel };
        return await citations.AttributeAsync(_projector.Text, knowledge.Sources, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<CompletionResponse>> StoreAsync(Conversation conversation, bool isNew, List<Message> replaced, string question, Guid answerId, CitedAnswer cited, CompletionUsage usage, string mode)
    {
        // Stored even when the client left: the answer is complete, and it is cancelled only before this point.
        var now = timeProvider.GetUtcNow();
        if (replaced.Count > 0)
        {
            var removed = conversation.DeleteExchange(replaced[0].Id).Value;
            _context.Messages.RemoveRange(removed);
        }

        var asked = conversation.AppendUser(_ids.NewGuid(), question, now);
        if (asked.IsFailure)
        {
            return asked.Error;
        }

        var stored = new MessageUsage(usage.InputTokens, usage.OutputTokens);
        var answered = conversation.AppendAssistant(answerId, cited.Text, _projector.Reasoning, mode, stored, _projector.FinishReason ?? "stop", cited.Citations, cited.Sources, now);
        if (answered.IsFailure)
        {
            return answered.Error;
        }

        var response = new CompletionResponse(Application.Conversations.ToDto(conversation), Application.Conversations.ToDto(asked.Value), Application.Conversations.ToDto(answered.Value));
        if (!command.Request.Store)
        {
            // A client that keeps its own history asked for the exchange to be left unstored.
            return response;
        }

        conversation.Completed(answered.Value, now);
        if (isNew)
        {
            _context.Conversations.Add(conversation);
        }

        ConversationTitleJob.ScheduleAfterFirstExchange(services.GetRequiredService<IJobScheduler>(), _context, conversation, _ids);
        try
        {
            await _context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict(CompletionErrors.InProgress, "The conversation changed while it was answered. Ask again.");
        }

        return response;
    }

    private Result<CompletionResponse> Refuse(Error error)
    {
        run.Refuse(error);
        return error;
    }

    // Nothing of the answer is stored; the event says why.
    private Result<CompletionResponse> Fail(Error error)
    {
        run.Add(CompletionEvents.Error, new CompletionEvent { Code = error.Code, Detail = error.Message });
        return error;
    }

    /// <summary>The history a client sent with a conversation that is not stored.</summary>
    private sealed class GivenHistoryReader(IReadOnlyList<HistoryMessage> messages) : IConversationHistoryReader
    {
        public Task<IReadOnlyList<HistoryMessage>> ReadAsync(ConversationId conversation, CancellationToken cancellationToken) => Task.FromResult(messages);
    }

    /// <summary>The stored history without the exchange a replacement takes the place of.</summary>
    private sealed class ExcludingHistoryReader(IConversationHistoryReader inner, HashSet<Guid> exclude, ConversationsDbContext context) : IConversationHistoryReader
    {
        public async Task<IReadOnlyList<HistoryMessage>> ReadAsync(ConversationId conversation, CancellationToken cancellationToken)
        {
            if (exclude.Count == 0)
            {
                return await inner.ReadAsync(conversation, cancellationToken).ConfigureAwait(false);
            }

            return await context.Messages.AsNoTracking().Where(message => message.ConversationId == conversation && !exclude.Contains(message.Id)).OrderBy(message => message.Seq)
                .Select(message => new HistoryMessage(message.Role, message.Content, message.Reasoning)).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
