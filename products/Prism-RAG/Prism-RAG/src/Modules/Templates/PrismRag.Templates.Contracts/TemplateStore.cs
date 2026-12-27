using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Templates.Contracts;

/// <summary>The error codes of the template routes (L10, section 7; L04, section 6).</summary>
public static class TemplateErrorCodes
{
    /// <summary>No template, or no version, of that kind and name that the caller may read.</summary>
    public const string NotFound = "template.not_found";

    /// <summary>The draft changed since the hash the caller sent; the current draft is in the problem.</summary>
    public const string DraftChanged = "template.draft_changed";

    /// <summary>The document has an error; the findings are in the problem.</summary>
    public const string Invalid = "template.invalid";

    /// <summary>A retired version was named for a new pin or reference.</summary>
    public const string Retired = "template.retired";

    /// <summary>The template has a published version that something pins, so it cannot be deleted.</summary>
    public const string InUse = "template.in_use";
}

/// <summary>How much a finding matters; <c>error</c>, <c>warning</c> or <c>info</c> on the wire.</summary>
[JsonConverter(typeof(FindingSeverityConverter))]
public enum FindingSeverity
{
    /// <summary>Blocks publication.</summary>
    Error = 0,

    /// <summary>Allowed, but worth fixing.</summary>
    Warning = 1,

    /// <summary>For information.</summary>
    Info = 2,
}

/// <summary>Writes a severity in lower case, as L10 shows it.</summary>
public sealed class FindingSeverityConverter : JsonStringEnumConverter<FindingSeverity>
{
    /// <summary>Creates the converter.</summary>
    public FindingSeverityConverter()
        : base(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    {
    }
}

/// <summary>When a document is validated: a draft is stored whatever is found; publication refuses on any error.</summary>
public enum ValidationStage
{
    /// <summary>Saving a draft.</summary>
    Draft = 0,

    /// <summary>Publishing.</summary>
    Publish = 1,
}

/// <summary>A fault in a template (L04, section 5).</summary>
/// <param name="Code">The rule's code, <c>TPL-nnn</c>.</param>
/// <param name="Pointer">A JSON Pointer into the document as the author wrote it.</param>
/// <param name="Message">What is wrong, for a person.</param>
public sealed record TemplateFinding(string Code, string Pointer, string Message)
{
    /// <summary>How much it matters; an error unless said otherwise.</summary>
    public FindingSeverity Severity { get; init; } = FindingSeverity.Error;

    /// <summary>How to fix it, when there is one way.</summary>
    public string? Fix { get; init; }
}

/// <summary>The wire names of finding severities and version states.</summary>
public static class TemplateWire
{
    /// <summary>A published version.</summary>
    public const string Published = "published";

    /// <summary>A retired version.</summary>
    public const string Retired = "retired";

    /// <summary>The wire name of a severity.</summary>
    public static string ToWire(this FindingSeverity severity) => severity switch
    {
        FindingSeverity.Error => "error",
        FindingSeverity.Warning => "warning",
        _ => "info",
    };
}

/// <summary>A template as a list shows it.</summary>
/// <param name="Id">The template's id.</param>
/// <param name="Kind">Its kind's wire name.</param>
/// <param name="Name">Its name; a built-in template's starts with <c>builtin/</c>.</param>
/// <param name="Description">Its description.</param>
/// <param name="LatestVersion">The number of its latest published version.</param>
/// <param name="CurrentVersion">The number a reference without a version resolves to.</param>
/// <param name="HasDraft">Whether it has a draft.</param>
/// <param name="Owner">Its owner's subject.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record TemplateSummaryResponse(string Id, string Kind, string Name, string? Description, int? LatestVersion, int? CurrentVersion, bool HasDraft, string Owner, DateTimeOffset UpdatedAt);

/// <summary>A version as the template's page lists it.</summary>
/// <param name="Number">Its number.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>.</param>
/// <param name="State"><c>published</c> or <c>retired</c>.</param>
/// <param name="PublishedAt">When it was published.</param>
public sealed record TemplateVersionSummary(int Number, string Identity, string State, DateTimeOffset PublishedAt);

/// <summary>A template with its draft and its versions.</summary>
/// <param name="Id">The template's id.</param>
/// <param name="Kind">Its kind's wire name.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Owner">Its owner's subject.</param>
/// <param name="Draft">The draft, as the author wrote it.</param>
/// <param name="DraftHash">The draft's hash, to send back with the next save.</param>
/// <param name="DraftUpdatedAt">When the draft was last saved.</param>
/// <param name="LatestVersion">The latest version's number.</param>
/// <param name="CurrentVersion">The current version's number.</param>
/// <param name="Versions">Its versions, newest first.</param>
public sealed record TemplateResponse(string Id, string Kind, string Name, string? Description, string Owner, JsonElement? Draft, string? DraftHash, DateTimeOffset? DraftUpdatedAt, int? LatestVersion, int? CurrentVersion, IReadOnlyList<TemplateVersionSummary> Versions);

/// <summary>A published version.</summary>
/// <param name="Id">The version's id, which a pin stores.</param>
/// <param name="Kind">The template's kind.</param>
/// <param name="Name">The template's name.</param>
/// <param name="Version">Its number.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>.</param>
/// <param name="State"><c>published</c> or <c>retired</c>.</param>
/// <param name="Document">The resolved document, or the author's form with <c>?form=source</c>.</param>
/// <param name="Refs">What it pinned.</param>
/// <param name="Notes">The publisher's notes.</param>
/// <param name="PublishedBy">Who published it.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="RetiredAt">When it was retired, if it was.</param>
public sealed record TemplateVersionResponse(string Id, string Kind, string Name, int Version, string Identity, string State, JsonElement Document, JsonElement Refs, string? Notes, string PublishedBy, DateTimeOffset PublishedAt, DateTimeOffset? RetiredAt);

/// <summary>A draft to save (L10, section 2).</summary>
/// <param name="BaseHash">The hash of the draft the change starts from; null for a template's first draft.</param>
/// <param name="Document">The document, as JSON.</param>
public sealed record SaveDraftRequest(string? BaseHash, JsonElement Document);

/// <summary>A saved draft and what was found in it.</summary>
/// <param name="Name">The template's name.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="DraftHash">The saved draft's hash.</param>
/// <param name="UpdatedAt">When it was saved.</param>
/// <param name="Findings">What the draft-stage validation found.</param>
public sealed record DraftResponse(string Name, string Kind, string DraftHash, DateTimeOffset UpdatedAt, IReadOnlyList<TemplateFinding> Findings);

/// <summary>A request to publish the draft.</summary>
/// <param name="DraftHash">The hash of the draft the caller means to publish.</param>
/// <param name="Notes">Notes for the version.</param>
public sealed record PublishRequest(string DraftHash, string? Notes = null);

/// <summary>What publishing gave.</summary>
/// <param name="Name">The template's name.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Version">The version's number.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>.</param>
/// <param name="Unchanged">True when the draft had the latest version's identity, which is returned.</param>
/// <param name="Refs">What it pinned.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="PublishedBy">Who.</param>
/// <param name="Findings">Warnings the publication found.</param>
public sealed record PublishResponse(string Name, string Kind, int Version, string Identity, bool Unchanged, JsonElement Refs, DateTimeOffset PublishedAt, string PublishedBy, IReadOnlyList<TemplateFinding> Findings);

/// <summary>A request to make a version the current one.</summary>
/// <param name="Version">The version's number.</param>
public sealed record SetCurrentRequest(int Version);

/// <summary>A request to retire or restore a version.</summary>
/// <param name="Version">The version's number.</param>
public sealed record VersionStateRequest(int Version);

/// <summary>What pins a template's versions (L04, section 6).</summary>
/// <param name="Versions">For each version that something pins, what does.</param>
public sealed record TemplateUsageResponse(IReadOnlyList<TemplateVersionUsage> Versions);

/// <summary>What pins one version.</summary>
/// <param name="Version">The version's number.</param>
/// <param name="Templates">Other templates' versions whose references pinned it, as <c>kind/name@n</c>.</param>
/// <param name="Datasets">Datasets that pin it.</param>
/// <param name="Documents">How many documents were ingested with it.</param>
public sealed record TemplateVersionUsage(int Version, IReadOnlyList<string> Templates, IReadOnlyList<string> Datasets, long Documents);

/// <summary>
/// Resolves a template reference to its stored, resolved version (L04, section 6), for the modules that use templates.
/// A version does not change, so a result may be kept by its id.
/// </summary>
public interface ITemplateResolver
{
    /// <summary>The version a reference names, in the current tenant or among the built-in templates.</summary>
    /// <param name="kind">The kind the place needs.</param>
    /// <param name="reference">The reference: <c>name</c>, <c>name@3</c>, <c>name@sha256:…</c> or <c>builtin/name@1</c>.</param>
    /// <param name="forNewPin">True when the result will be pinned anew, which a retired version refuses.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken);

    /// <summary>A version by the id a pin stored.</summary>
    /// <param name="id">The version's id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken);
}

/// <summary>A template version was published (L04, section 6).</summary>
/// <param name="Workspace">The tenant.</param>
/// <param name="Template">The template's id.</param>
/// <param name="Kind">Its kind's wire name.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">The version's number.</param>
/// <param name="VersionId">The version's id.</param>
/// <param name="Identity">Its identity.</param>
public sealed record TemplatePublished(WorkspaceId Workspace, Guid Template, string Kind, string Name, int Version, Guid VersionId, string Identity) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "templates.published";
}

/// <summary>A document to validate without saving it (L10, section 2).</summary>
/// <param name="Document">The document.</param>
/// <param name="Stage"><c>draft</c> or <c>publish</c>; publish when absent.</param>
public sealed record ValidateTemplateRequest(JsonElement Document, string? Stage = null);

/// <summary>What validating a document found.</summary>
/// <param name="Findings">The findings.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>, when it has no error.</param>
/// <param name="Resolved">The resolved document, when it could be resolved.</param>
public sealed record ValidateTemplateResponse(IReadOnlyList<TemplateFinding> Findings, string? Identity, JsonElement? Resolved);
