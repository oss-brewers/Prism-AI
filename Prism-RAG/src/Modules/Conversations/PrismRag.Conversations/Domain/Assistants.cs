using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Domain;

/// <summary>
/// The generation presets of FR-CHAT-002 and the values each stands for (design document 06, section 12): a preset sets
/// the temperature, top-p and penalties; the most output tokens is a setting of its own beside any preset.
/// </summary>
internal static class GenerationPresets
{
    public const string Precise = "precise";

    public const string Balanced = "balanced";

    public const string Creative = "creative";

    public const string Manual = "manual";

    /// <summary>The preset of an assistant that names none.</summary>
    public const string Default = Precise;

    /// <summary>The most output tokens of an assistant that names none.</summary>
    public const int DefaultMaxOutputTokens = 4096;

    public const int MaximumOutputTokens = 1_000_000;

    public static IReadOnlyList<string> Names { get; } = [Precise, Balanced, Creative, Manual];

    /// <summary>The temperature, top-p, presence and frequency penalty a preset stands for; null for <c>manual</c> and an unknown one.</summary>
    public static (double Temperature, double TopP, double PresencePenalty, double FrequencyPenalty)? Values(string preset) => preset switch
    {
        Precise => (0.2, 0.75, 0.5, 0.5),
        Balanced => (0.5, 0.85, 0.2, 0.3),
        Creative => (0.8, 0.9, 0.1, 0.1),
        _ => null,
    };

    /// <summary>
    /// The settings a request asks for: a preset's values, or for <c>manual</c> the values given, each in its range, the
    /// ones left out the default preset's; or the failures of the fields that are wrong.
    /// </summary>
    public static Result<GenerationSettings> Resolve(AssistantRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var named = request.Preset?.Trim() ?? Default;
        var failures = new List<KeyValuePair<string, string>>();
        if (Names.FirstOrDefault(name => string.Equals(name, named, StringComparison.OrdinalIgnoreCase)) is not { } preset)
        {
            return new ValidationError([new("preset", $"The preset is one of {string.Join(", ", Names)}.")], ConversationsErrors.AssistantInvalid);
        }

        var fallback = Values(Default)!.Value;
        var values = Values(preset) ?? (
            request.Temperature ?? fallback.Temperature,
            request.TopP ?? fallback.TopP,
            request.PresencePenalty ?? fallback.PresencePenalty,
            request.FrequencyPenalty ?? fallback.FrequencyPenalty);
        if (preset != Manual && (request.Temperature ?? request.TopP ?? request.PresencePenalty ?? request.FrequencyPenalty) is not null)
        {
            failures.Add(new("preset", "Values of their own need the preset manual."));
        }

        Check(failures, "temperature", values.Temperature, 0, 2);
        Check(failures, "topP", values.TopP, 0, 1);
        Check(failures, "presencePenalty", values.PresencePenalty, -2, 2);
        Check(failures, "frequencyPenalty", values.FrequencyPenalty, -2, 2);
        var maxTokens = request.MaxOutputTokens ?? DefaultMaxOutputTokens;
        if (maxTokens is < 1 or > MaximumOutputTokens)
        {
            failures.Add(new("maxOutputTokens", $"The most output tokens is 1 to {MaximumOutputTokens}."));
        }

        return failures.Count > 0
            ? new ValidationError(failures, ConversationsErrors.AssistantInvalid)
            : new GenerationSettings(preset, values.Temperature, values.TopP, values.PresencePenalty, values.FrequencyPenalty, maxTokens);
    }

    private static void Check(List<KeyValuePair<string, string>> failures, string field, double value, double from, double to)
    {
        if (double.IsNaN(value) || value < from || value > to)
        {
            failures.Add(new(field, $"The {field} is {from} to {to}."));
        }
    }
}

/// <summary>The system prompt of an assistant that names none (design document 06, section 12), with its citation instruction.</summary>
internal static class DefaultPrompts
{
    /// <summary>Where the retrieved passages go.</summary>
    public const string Knowledge = "{knowledge}";

    /// <summary>The default system prompt, from the module's resource.</summary>
    public static string SystemPrompt { get; } = Read("PrismRag.Conversations.Resources.system-prompt.en.txt");

    private static string Read(string name)
    {
        using var stream = typeof(DefaultPrompts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource {name} is missing from the module.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}

/// <summary>An assistant's web search as it is kept: the provider, the most results, and the reference of its key.</summary>
/// <param name="Provider">The web search provider's plugin id.</param>
/// <param name="MaxResults">The most results a message is given.</param>
/// <param name="Credential">The reference of its key in the secret store; null without one.</param>
internal sealed record AssistantWebSearch(string Provider, int MaxResults, string? Credential = null);

/// <summary>
/// An assistant (design document 02, section 4.6; FR-CHAT-001…005, 020): a chat model with its generation settings, a
/// system prompt with its variables, the datasets it answers from with its retrieval settings, a greeting and an empty
/// response, and its features. It is private to its creator (FR-ID-023). A deleted one is gone from every query.
/// </summary>
internal sealed class Assistant : AggregateRoot<AssistantId>, IWorkspaceOwned
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    public const int MaximumTextLength = 20_000;

    public const int MaximumDatasets = 32;

    public const int MaximumWebResults = 10;

    public const int MaximumVariables = 32;

    private Assistant(AssistantId id)
        : base(id)
    {
    }

    private Assistant()
        : base(default)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string ChatModel { get; private set; } = string.Empty;

    public GenerationSettings Generation { get; private set; } = new(GenerationPresets.Default, 0.2, 0.75, 0.5, 0.5, GenerationPresets.DefaultMaxOutputTokens);

    public string? Greeting { get; private set; }

    public IReadOnlyList<DatasetId> Datasets { get; private set; } = [];

    public string SystemPrompt { get; private set; } = string.Empty;

    public IReadOnlyList<PromptVariable> Variables { get; private set; } = [];

    public RetrievalSettings Retrieval { get; private set; } = RetrievalSettings.Default;

    public string? EmptyResponse { get; private set; }

    public AssistantFeatures Features { get; private set; } = new();

    /// <summary>How it answers in the agentic mode (FR-RET-050, FR-RET-051).</summary>
    public AgenticSettings Agentic { get; private set; } = new();

    /// <summary>Its own agentic instruction template, or null for the shipped one (FR-RET-052).</summary>
    public string? AgenticTemplate { get; private set; }

    /// <summary>The web search a message may turn on (FR-CHAT-012), with the reference of its key in the secret store; null without one.</summary>
    public AssistantWebSearch? WebSearch { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>Whether its public page and widget are open to embed tokens (FR-CHAT-019).</summary>
    public bool IsPublic { get; private set; }

    /// <summary>The blob key of its avatar, if it has one (FR-CHAT-001).</summary>
    public string? AvatarBlob { get; private set; }

    /// <summary>Gives the assistant an avatar, or takes it away with none; the caller stores the image and removes the old one.</summary>
    public void ChangeAvatar(string? blob, DateTimeOffset now)
    {
        AvatarBlob = blob;
        UpdatedAt = Stored(now);
    }

    /// <summary>What looks wrong but is allowed: a system prompt without <c>{knowledge}</c> for an assistant with datasets.</summary>
    public IReadOnlyList<string> Warnings =>
        Datasets.Count > 0 && !SystemPrompt.Contains(DefaultPrompts.Knowledge, StringComparison.Ordinal)
            ? ["The system prompt has no {knowledge}, so the passages retrieved from the datasets do not reach the model."]
            : [];

    /// <summary>A new assistant with the settings given, checked; the chat model is resolved by the caller.</summary>
    public static Result<Assistant> Create(AssistantId id, WorkspaceId workspace, UserId owner, AssistantRequest request, string chatModel, DateTimeOffset now)
    {
        var assistant = new Assistant(id) { WorkspaceId = workspace, OwnerUserId = owner, CreatedAt = Stored(now) };
        var applied = assistant.Apply(request, chatModel, now);
        return applied.IsFailure ? applied.Error : assistant;
    }

    /// <summary>Replaces every setting with the request's, its defaults for those it leaves out.</summary>
    public Result Replace(AssistantRequest request, string chatModel, DateTimeOffset now) => Apply(request, chatModel, now);

    /// <summary>A copy with every setting and a name of its own, for the same creator.</summary>
    public Result<Assistant> Duplicate(AssistantId id, string? name, DateTimeOffset now)
    {
        var copy = new Assistant(id) { WorkspaceId = WorkspaceId, OwnerUserId = OwnerUserId, CreatedAt = Stored(now), AgenticTemplate = AgenticTemplate };
        var named = name ?? $"{Name} (copy)";
        var applied = copy.Apply(ToRequest(named.Length > MaximumNameLength ? named[..MaximumNameLength] : named), ChatModel, now);
        if (applied.IsFailure)
        {
            return applied.Error;
        }

        // The copy searches the web with the original's key until its own is set.
        copy.WebSearch = WebSearch;
        return copy;
    }

    /// <summary>Keeps an agentic template of its own, or goes back to the shipped one when given none.</summary>
    public Result ChangeAgenticTemplate(string? template, DateTimeOffset now)
    {
        if (template is { Length: > PrismRag.AI.Agents.AgenticTemplate.MaximumLength })
        {
            return new ValidationError([new("template", $"A template has at most {PrismRag.AI.Agents.AgenticTemplate.MaximumLength} characters.")], ConversationsErrors.AssistantInvalid);
        }

        AgenticTemplate = Blank(template);
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>Keeps the reference of the web search's key, which the caller stored.</summary>
    public void KeepWebSearchKey(string credential)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        if (WebSearch is { } search)
        {
            WebSearch = search with { Credential = credential };
        }
    }

    /// <summary>Deletes the assistant: it is gone from every query.</summary>
    public void Delete(DateTimeOffset now) => DeletedAt ??= Stored(now);

    /// <summary>Opens or closes its public page and widget.</summary>
    public void Publishing(bool isPublic, DateTimeOffset now)
    {
        IsPublic = isPublic;
        UpdatedAt = Stored(now);
    }

    /// <summary>The request that would give an assistant these settings.</summary>
    public AssistantRequest ToRequest(string name) => new(name)
    {
        Description = Description,
        ChatModel = ChatModel,
        Preset = Generation.Preset,
        Temperature = Generation.Preset == GenerationPresets.Manual ? Generation.Temperature : null,
        TopP = Generation.Preset == GenerationPresets.Manual ? Generation.TopP : null,
        PresencePenalty = Generation.Preset == GenerationPresets.Manual ? Generation.PresencePenalty : null,
        FrequencyPenalty = Generation.Preset == GenerationPresets.Manual ? Generation.FrequencyPenalty : null,
        MaxOutputTokens = Generation.MaxOutputTokens,
        Greeting = Greeting,
        Datasets = Datasets,
        SystemPrompt = SystemPrompt,
        Variables = Variables,
        Retrieval = Retrieval,
        EmptyResponse = EmptyResponse,
        Features = Features,
        Agentic = Agentic,
        WebSearch = WebSearch is { } search ? new WebSearchSettings(search.Provider, search.MaxResults) : null,
    };

    private Result Apply(AssistantRequest request, string chatModel, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"Give the assistant a name of at most {MaximumNameLength} characters."));
        }

        if (request.Description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        foreach (var (field, text) in new[] { ("greeting", request.Greeting), ("systemPrompt", request.SystemPrompt), ("emptyResponse", request.EmptyResponse) })
        {
            if (text is { Length: > MaximumTextLength })
            {
                failures.Add(new(field, $"It has at most {MaximumTextLength} characters."));
            }
        }

        var generation = GenerationPresets.Resolve(request);
        if (generation.IsFailure)
        {
            failures.AddRange(((ValidationError)generation.Error).Errors.SelectMany(error => error.Value.Select(message => new KeyValuePair<string, string>(error.Key, message))));
        }

        var datasets = (request.Datasets ?? []).Distinct().ToList();
        if (datasets.Count > MaximumDatasets || datasets.Any(dataset => dataset.IsEmpty))
        {
            failures.Add(new("datasets", $"Name at most {MaximumDatasets} datasets, none of them empty."));
        }

        var variables = request.Variables ?? [];
        CheckVariables(variables, failures);
        var retrieval = request.Retrieval ?? RetrievalSettings.Default;
        if (retrieval.Problem() is { } problem)
        {
            failures.Add(new($"retrieval.{problem[..problem.IndexOf(':', StringComparison.Ordinal)]}", problem[(problem.IndexOf(':', StringComparison.Ordinal) + 2)..]));
        }

        var agentic = request.Agentic ?? new AgenticSettings();
        if (PrismRag.AI.Agents.EffortBudget.Parse(agentic.Effort) is not { } effort)
        {
            failures.Add(new("agentic.effort", "The effort is low, medium, high or ultra."));
        }
        else
        {
            agentic = agentic with { Effort = PrismRag.AI.Agents.EffortBudget.Name(effort), Model = Blank(agentic.Model) };
        }

        var webSearch = request.WebSearch;
        if (webSearch is not null && (string.IsNullOrWhiteSpace(webSearch.Provider) || webSearch.Provider.Trim().Length > 64))
        {
            failures.Add(new("webSearch.provider", "Name the web search provider by its plugin id."));
        }

        if (webSearch is not null && webSearch.MaxResults is < 1 or > MaximumWebResults)
        {
            failures.Add(new("webSearch.maxResults", $"A message is given 1 to {MaximumWebResults} web results."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, ConversationsErrors.AssistantInvalid);
        }

        // The key kept stays with the same provider; another provider needs its own.
        WebSearch = webSearch is null
            ? null
            : new AssistantWebSearch(webSearch.Provider.Trim(), webSearch.MaxResults, WebSearch is { } kept && kept.Provider == webSearch.Provider.Trim() ? kept.Credential : null);
        Name = name;
        Description = Blank(request.Description);
        ChatModel = chatModel;
        Generation = generation.Value;
        Greeting = Blank(request.Greeting);
        Datasets = datasets;
        SystemPrompt = string.IsNullOrWhiteSpace(request.SystemPrompt) ? DefaultPrompts.SystemPrompt : request.SystemPrompt.Trim();
        Variables = [.. variables.Select(variable => variable with { Key = variable.Key.Trim() })];
        Retrieval = retrieval;
        EmptyResponse = Blank(request.EmptyResponse);
        Features = request.Features ?? new AssistantFeatures();
        Agentic = agentic;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    private static void CheckVariables(IReadOnlyList<PromptVariable> variables, List<KeyValuePair<string, string>> failures)
    {
        if (variables.Count > MaximumVariables)
        {
            failures.Add(new("variables", $"An assistant has at most {MaximumVariables} variables."));
            return;
        }

        var keys = variables.Select(variable => variable?.Key?.Trim() ?? string.Empty).ToList();
        if (keys.Any(key => !IsVariableKey(key)))
        {
            failures.Add(new("variables", "A variable's key is a letter or an underscore, then letters, digits or underscores, at most 64 in all."));
        }
        else if (keys.Contains("knowledge", StringComparer.OrdinalIgnoreCase))
        {
            failures.Add(new("variables", "knowledge is the place of the retrieved passages, not a variable."));
        }
        else if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count)
        {
            failures.Add(new("variables", "Each variable has a key of its own."));
        }
    }

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    private static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // A letter or an underscore, then letters, digits or underscores, at most 64 in all.
    private static bool IsVariableKey(string key) =>
        key.Length is > 0 and <= 64
        && (char.IsAsciiLetter(key[0]) || key[0] == '_')
        && key.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
