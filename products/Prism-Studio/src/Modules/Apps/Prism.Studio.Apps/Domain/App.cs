using System.Text.Json;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Apps.Domain;

/// <summary>What an app runs: an artefact by kind, name and version.</summary>
public sealed record AppEntry(ArtefactKind Kind, string Name, string Version);

/// <summary>An app (L02, section 6; design 06): a design served in one way, at its live version. Until designs exist (T5.6) its design reference
/// has no row behind it, and its entry is in <c>settings.entry</c>, a field that T6.5 replaces with the live version's own.</summary>
public sealed class App
{
    private App(Guid id, WorkspaceId workspace, Guid solution, Guid design, string slug, string name, AppKind kind, Guid owner, DateTimeOffset at)
    {
        Id = id;
        Workspace = workspace;
        SolutionId = solution;
        DesignId = design;
        Slug = slug;
        Name = name;
        Kind = kind;
        OwnerUserId = owner;
        CreatedAt = at;
        UpdatedAt = at;
    }

    /// <summary>The app.</summary>
    public Guid Id { get; }

    /// <summary>Its workspace.</summary>
    public WorkspaceId Workspace { get; }

    /// <summary>The solution of its design.</summary>
    public Guid SolutionId { get; }

    /// <summary>The design it serves.</summary>
    public Guid DesignId { get; }

    /// <summary>Its slug in the workspace.</summary>
    public string Slug { get; }

    /// <summary>Its name.</summary>
    public string Name { get; private set; }

    /// <summary>How it is reached.</summary>
    public AppKind Kind { get; }

    /// <summary>The live version; null when the app is not live.</summary>
    public int? LiveVersion { get; private set; }

    /// <summary>Who may use it.</summary>
    public AppAccess Access { get; private set; } = AppAccess.Members;

    /// <summary>Whether it is disabled.</summary>
    public bool Disabled { get; private set; }

    /// <summary>The settings of its kind.</summary>
    public JsonElement Settings { get; private set; } = Plans.PlanJson.EmptyObject;

    /// <summary>Who owns it.</summary>
    public Guid OwnerUserId { get; }

    /// <summary>When it was made.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Makes an app of a kind for a design of a kind; refused when the kind does not serve the design, or the slug or name is not valid.</summary>
    public static Result<App> Create(Guid id, WorkspaceId workspace, Guid solution, Guid design, DesignKind designKind, string slug, string name, AppKind kind,
        Guid owner, DateTimeOffset at)
    {
        if (!AppKinds.Serves(kind, designKind))
        {
            return StudioErrors.Create(StudioErrors.DesignInvalid, $"An app of kind {AppKinds.Name(kind)} does not serve a design of kind {AppKinds.Name(designKind)}.");
        }

        if (!ArtefactNames.IsValidSlug(slug, 40))
        {
            return new Error("studio.app.invalid", $"'{slug}' is not a valid slug for an app.", ErrorKind.Validation) { Fields = [new FieldError("slug", "studio.app.invalid", "lower-case letters, digits and single hyphens")] };
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
        {
            return new Error("studio.app.invalid", "An app's name has 1 to 100 characters.", ErrorKind.Validation) { Fields = [new FieldError("name", "studio.app.invalid", "1 to 100 characters")] };
        }

        return new App(id, workspace, solution, design, slug, name.Trim(), kind, owner, at);
    }

    /// <summary>An app as the store holds it.</summary>
    public static App Restore(Guid id, WorkspaceId workspace, Guid solution, Guid design, string slug, string name, AppKind kind, int? liveVersion, AppAccess access,
        bool disabled, JsonElement settings, Guid owner, DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(id, workspace, solution, design, slug, name, kind, owner, createdAt)
        {
            LiveVersion = liveVersion,
            Access = access,
            Disabled = disabled,
            Settings = settings,
            UpdatedAt = updatedAt,
        };

    /// <summary>What the app runs now: refused when it is disabled or not live.</summary>
    public Result<AppEntry> Entry()
    {
        if (Disabled)
        {
            return StudioErrors.Create(StudioErrors.AppDisabled, $"The app '{Slug}' is disabled.");
        }

        if (LiveVersion is null || !Settings.TryGetProperty("entry", out var entry) || entry.ValueKind != JsonValueKind.Object)
        {
            return StudioErrors.Create(StudioErrors.AppNotLive, $"The app '{Slug}' has no live version.");
        }

        return new AppEntry(entry.GetProperty("kind").GetString() == "workflow" ? ArtefactKind.Workflow : ArtefactKind.Agent,
            entry.GetProperty("name").GetString()!, entry.GetProperty("version").GetString()!);
    }

    /// <summary>Makes an artefact the live version of a hand-published app (T3.1 until T6.5).</summary>
    public void PublishEntry(AppEntry entry, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Settings = With("entry", JsonSerializer.SerializeToNode(new
        {
            kind = entry.Kind == ArtefactKind.Workflow ? "workflow" : "agent",
            name = entry.Name,
            version = entry.Version,
        }));
        LiveVersion = (LiveVersion ?? 0) + 1;
        UpdatedAt = at;
    }

    /// <summary>Makes a version of its design the live one (T9.3): what the app runs from the next run on is that version's entry, so an entry a
    /// development command left in its settings is dropped.</summary>
    public void SetLive(int version, DateTimeOffset at)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        if (Settings.ValueKind == JsonValueKind.Object && Settings.TryGetProperty("entry", out _))
        {
            var settings = System.Text.Json.Nodes.JsonObject.Create(Settings)!;
            settings.Remove("entry");
            Settings = JsonSerializer.SerializeToElement(settings);
        }

        LiveVersion = version;
        UpdatedAt = at;
    }

    /// <summary>Renames it.</summary>
    public Result<App> Rename(string name, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100)
        {
            return new Error("studio.app.invalid", "An app's name has 1 to 100 characters.", ErrorKind.Validation) { Fields = [new FieldError("name", "studio.app.invalid", "1 to 100 characters")] };
        }

        Name = name.Trim();
        UpdatedAt = at;
        return this;
    }

    /// <summary>Sets one of its kind's options, such as a chat app's <c>cancelOnLeave</c>, keeping the others.</summary>
    public void SetOption(string name, bool value, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name == "entry")
        {
            throw new ArgumentException("The entry is set by publishing.", nameof(name));
        }

        Settings = With(name, System.Text.Json.Nodes.JsonValue.Create(value));
        UpdatedAt = at;
    }

    /// <summary>Replaces the settings of its kind (T9.1), such as a chat's greeting, fields and attachment rules, keeping the entry that publishing set.</summary>
    public void Configure(JsonElement settings, DateTimeOffset at)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("An app's settings are an object.", nameof(settings));
        }

        var replaced = System.Text.Json.Nodes.JsonObject.Create(settings.Clone())!;
        replaced.Remove("entry");
        if (Settings.ValueKind == JsonValueKind.Object && Settings.TryGetProperty("entry", out var entry))
        {
            replaced["entry"] = System.Text.Json.Nodes.JsonNode.Parse(entry.GetRawText());
        }

        Settings = JsonSerializer.SerializeToElement(replaced);
        UpdatedAt = at;
    }

    private JsonElement With(string name, System.Text.Json.Nodes.JsonNode? value)
    {
        var settings = Settings.ValueKind == JsonValueKind.Object ? System.Text.Json.Nodes.JsonObject.Create(Settings)! : [];
        settings[name] = value;
        return JsonSerializer.SerializeToElement(settings);
    }

    /// <summary>Disables the app: it starts nothing.</summary>
    public void Disable(DateTimeOffset at)
    {
        Disabled = true;
        UpdatedAt = at;
    }

    /// <summary>Enables the app.</summary>
    public void Enable(DateTimeOffset at)
    {
        Disabled = false;
        UpdatedAt = at;
    }

    /// <summary>Sets who may use it.</summary>
    public void SetAccess(AppAccess access, DateTimeOffset at)
    {
        Access = access;
        UpdatedAt = at;
    }
}
