namespace Prism.Studio.Apps.Management;

/// <summary>The design an app serves, with its solution's slug for the design's versions.</summary>
/// <param name="Id">The design.</param>
/// <param name="Slug">Its slug; empty for an app of the development command, whose design has no row.</param>
/// <param name="Kind">Its kind: agent, team, flow or context; empty when it has no row.</param>
/// <param name="Solution">Its solution's slug; empty when it has no row.</param>
public sealed record AppDesignView(Guid Id, string Slug, string Kind, string Solution);

/// <summary>An app as the apps area lists it (L09, section 3.5; design 08, section 2.4): its live version, the latest version of its design, and
/// whether they differ.</summary>
public sealed record AppInfoView
{
    /// <summary>The app.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its slug in the workspace.</summary>
    public required string Slug { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>How it is reached: chat, api, schedule, webhook, channel or search.</summary>
    public required string Kind { get; init; }

    /// <summary>The design it serves.</summary>
    public required AppDesignView Design { get; init; }

    /// <summary>The live version; absent when the app is not live.</summary>
    public int? LiveVersion { get; init; }

    /// <summary>The latest published version of its design; absent before the first.</summary>
    public int? LatestVersion { get; init; }

    /// <summary>Whether the live version is not the design's latest: a newer version waits to be made live, or an older one is live after a roll-back.</summary>
    public required bool Differs { get; init; }

    /// <summary>Whether it starts runs; a disabled app starts none.</summary>
    public required bool Enabled { get; init; }

    /// <summary>Who may use it: members, named, link or key.</summary>
    public required string Access { get; init; }

    /// <summary>When it last changed.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Its entity tag, for <c>If-Match</c>.</summary>
    public required string Etag { get; init; }

    /// <summary>The evaluation sets whose latest run against a version must have passed before the version is made live (T11.5).</summary>
    public IReadOnlyList<Guid> EvaluationGates { get; init; } = [];

    /// <summary>The input the live version takes, for a form that starts a run: a flow's Start form. Absent when the app is not live, when its
    /// design declares no form, and in a list of apps: one app's reading (<c>GET …/apps/{app}</c>) gives it.</summary>
    public AppInputView? Input { get; init; }
}

/// <summary>The input an app's live version takes, for a form that starts a run (<c>POST …/apps/{app}/runs</c>): the form its design declares on
/// its Start node, as the version that is live holds it. Each field is a property of the run's <c>input.fields</c>.</summary>
public sealed record AppInputView
{
    /// <summary>The version the description is of: the app's live version.</summary>
    public required int Version { get; init; }

    /// <summary>How the Start node takes a run: conversational, task or webhook.</summary>
    public string Mode { get; init; } = "conversational";

    /// <summary>The fields, in the order the design declares them.</summary>
    public required IReadOnlyList<AppInputFieldView> Fields { get; init; }
}

/// <summary>A field of an app's input (design 04, section 5.3): a value of <c>input.fields</c> by its name.</summary>
public sealed record AppInputFieldView
{
    /// <summary>Its name: the property of <c>input.fields</c> that holds its value.</summary>
    public required string Name { get; init; }

    /// <summary>Its type: text, paragraph, dropdown, number, boolean, file or json.</summary>
    public required string Type { get; init; }

    /// <summary>Whether a run must give it.</summary>
    public required bool Required { get; init; }

    /// <summary>What the form calls it, when the design says.</summary>
    public string? Label { get; init; }

    /// <summary>What it is for, when the design says.</summary>
    public string? Description { get; init; }

    /// <summary>The choices of a dropdown.</summary>
    public IReadOnlyList<string> Options { get; init; } = [];
}

/// <summary>The body of <c>POST …/apps</c>.</summary>
public sealed record CreateAppBody
{
    /// <summary>Its slug; made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>Its name.</summary>
    public string? Name { get; init; }

    /// <summary>How it is reached.</summary>
    public string? Kind { get; init; }

    /// <summary>The design: its identifier, <c>solution/design</c>, or a design's slug that one design of the workspace has.</summary>
    public string? Design { get; init; }

    /// <summary>Who may use it; members when absent.</summary>
    public string? Access { get; init; }
}

/// <summary>The body of <c>PATCH …/apps/{app}</c>: what is sent changes, what is absent stays.</summary>
public sealed record UpdateAppBody
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>False disables the app: it starts no run until it is enabled again.</summary>
    public bool? Enabled { get; init; }

    /// <summary>Who may use it.</summary>
    public string? Access { get; init; }

    /// <summary>The evaluation sets that gate its live version, by identifier or slug, each of the app's design; an empty list removes the gate.
    /// Changing them needs the permission to set the live version.</summary>
    public IReadOnlyList<string>? EvaluationGates { get; init; }
}

/// <summary>The body of <c>PUT …/apps/{app}/live</c> (L09, section 3.5).</summary>
public sealed record SetLiveBody
{
    /// <summary>The version of the app's design to make live.</summary>
    public int? Version { get; init; }

    /// <summary>Why, for the history and the audit trail.</summary>
    public string? Reason { get; init; }
}

/// <summary>A person, by id and name.</summary>
/// <param name="Id">The person.</param>
/// <param name="Name">Their name.</param>
public sealed record AppPersonView(string Id, string Name);

/// <summary>A change of an app's live version, as the history lists it: what was live from when, who made it so and why.</summary>
public sealed record LiveHistoryView
{
    /// <summary>The change.</summary>
    public required Guid Id { get; init; }

    /// <summary>The version made live.</summary>
    public required int Version { get; init; }

    /// <summary>The version live before; absent when the app was not live.</summary>
    public int? From { get; init; }

    /// <summary>When it took effect.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>Who asked for it.</summary>
    public required AppPersonView By { get; init; }

    /// <summary>Who approved it, where the workspace asks for a second approver.</summary>
    public AppPersonView? ApprovedBy { get; init; }

    /// <summary>Why.</summary>
    public string? Reason { get; init; }
}

/// <summary>A change of a live version that waits for a second approver (<c>202</c>): it is in the inbox as <c>st:{id}</c>.</summary>
public sealed record PendingLiveView
{
    /// <summary>The change; its inbox item is <c>st:{id}</c>.</summary>
    public required Guid Id { get; init; }

    /// <summary><c>live</c>.</summary>
    public string Kind { get; init; } = LiveVersions.PendingKind;

    /// <summary>The app's slug.</summary>
    public required string App { get; init; }

    /// <summary>The version asked for.</summary>
    public required int Version { get; init; }

    /// <summary>The version live when it was asked.</summary>
    public int? From { get; init; }

    /// <summary>Why.</summary>
    public string? Reason { get; init; }

    /// <summary>Who asked.</summary>
    public required string RequestedBy { get; init; }

    /// <summary>When.</summary>
    public required DateTimeOffset RequestedAt { get; init; }

    /// <summary>The inbox item that decides it.</summary>
    public required string InboxItem { get; init; }
}
