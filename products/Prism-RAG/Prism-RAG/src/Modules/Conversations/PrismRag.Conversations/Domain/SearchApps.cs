using PrismRag.Abstractions.Access;
using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Domain;

/// <summary>
/// A search app (FR-SRCH-001…004; table <c>search_apps</c>): the datasets it searches with its retrieval settings, the
/// chat model and temperature of its generated features, which are each on or off, its sharing scope, and whether its
/// public page and widget are open to embed tokens. A generated feature needs a chat model.
/// </summary>
internal sealed class SearchApp : AggregateRoot<Guid>, IWorkspaceOwned, IShareable
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    public const int MaximumDatasets = 32;

    public const double DefaultTemperature = 0.2;

    private SearchApp(Guid id)
        : base(id)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public SharingScope SharingScope { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public IReadOnlyList<DatasetId> Datasets { get; private set; } = [];

    public RetrievalSettings Retrieval { get; private set; } = RetrievalSettings.Default;

    public string? ChatModel { get; private set; }

    public double Temperature { get; private set; } = DefaultTemperature;

    public SearchFeatures Features { get; private set; } = new();

    public bool IsPublic { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>A new search app, or the problems of its request.</summary>
    public static Result<SearchApp> Create(Guid id, WorkspaceId workspace, UserId owner, SearchAppRequest request, DateTimeOffset now)
    {
        var app = new SearchApp(id) { WorkspaceId = workspace, OwnerUserId = owner, CreatedAt = now };
        var applied = app.Apply(request, now);
        return applied.IsFailure ? applied.Error : app;
    }

    /// <summary>Replaces its settings with the request's; a sharing scope left out keeps its own.</summary>
    public Result Replace(SearchAppRequest request, DateTimeOffset now) => Apply(request, now);

    /// <summary>Opens it to the public, or closes it.</summary>
    public void Publishing(bool open, DateTimeOffset now)
    {
        IsPublic = open;
        UpdatedAt = now;
    }

    public SearchAppDto ToDto() =>
        new(Id, Name, Description, Datasets, Retrieval, ChatModel, Temperature, Features, SharingScope.ToWireName(), IsPublic, OwnerUserId, CreatedAt, UpdatedAt);

    private Result Apply(SearchAppRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"Give the search app a name of at most {MaximumNameLength} characters."));
        }

        if (request.Description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        var datasets = (request.Datasets ?? []).Distinct().ToList();
        if (datasets.Count is 0 or > MaximumDatasets || datasets.Any(dataset => dataset.IsEmpty))
        {
            failures.Add(new("datasets", $"Name 1 to {MaximumDatasets} datasets to search, none of them empty."));
        }

        var retrieval = request.Retrieval ?? RetrievalSettings.Default;
        if (retrieval.Problem() is { } problem)
        {
            failures.Add(new($"retrieval.{problem[..problem.IndexOf(':', StringComparison.Ordinal)]}", problem[(problem.IndexOf(':', StringComparison.Ordinal) + 2)..]));
        }

        var chatModel = string.IsNullOrWhiteSpace(request.ChatModel) ? null : request.ChatModel.Trim();
        if (chatModel is not null && (chatModel.Length > 500 || !Models.Contracts.ModelRef.TryParse(chatModel, out _)))
        {
            failures.Add(new("chatModel", "Write the model as model@instance@provider, such as gpt-4o-mini@main@openai."));
        }

        var features = request.Features ?? new SearchFeatures();
        if (features.Any && chatModel is null)
        {
            failures.Add(new("chatModel", "A summary, related searches and a mind map are written by a chat model: name one."));
        }

        var temperature = request.Temperature ?? DefaultTemperature;
        if (!double.IsFinite(temperature) || temperature is < 0 or > 2)
        {
            failures.Add(new("temperature", "The temperature is from 0 to 2."));
        }

        var scope = SharingScope;
        if (request.SharingScope is { } named && !SharingScopes.TryParse(named, out scope))
        {
            failures.Add(new("sharingScope", "The sharing scope is private or workspace."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, SearchAppErrors.Invalid);
        }

        Name = name;
        Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        Datasets = datasets;
        Retrieval = retrieval;
        ChatModel = chatModel;
        Temperature = temperature;
        Features = features;
        SharingScope = scope;
        UpdatedAt = now;
        return Result.Success();
    }
}
