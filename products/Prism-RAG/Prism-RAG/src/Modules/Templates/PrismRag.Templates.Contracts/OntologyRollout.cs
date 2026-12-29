using PrismRag.SharedKernel.Ids;

namespace PrismRag.Templates.Contracts;

/// <summary>
/// Carries a published version of a tenant's ontology forward (design 04, section 11): the tenant templates whose latest
/// version pins an older version of it, and those that pin them in turn, are published again naming the new versions,
/// and the datasets that pin one of those ingestion templates are pinned to the new version.
/// </summary>
/// <param name="Version">The ontology's version carried forward; its current version when none is given.</param>
/// <param name="DryRun">True to say what it would publish and pin, and write nothing.</param>
/// <param name="Reapply">
/// True to have each dataset whose documents' configuration changes ingest them again, so that the compile backlog
/// recompiles what rests on the ontology; otherwise <c>POST /datasets/{id}/documents:reapply</c> does it.
/// </param>
public sealed record OntologyRolloutRequest(int? Version = null, bool DryRun = false, bool Reapply = true);

/// <summary>A template the roll-out publishes again, or would.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">Its name.</param>
/// <param name="FromVersion">The version that pinned the old references.</param>
/// <param name="ToVersion">The new version; null in a dry run, or when it could not be published.</param>
/// <param name="Problem">Why it could not be published, with its findings; null when it was.</param>
public sealed record RolledOutTemplate(string Kind, string Name, int FromVersion, int? ToVersion, string? Problem);

/// <summary>A dataset the roll-out pins again, or would.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="Pins">Its ingestion pins after the roll-out, in order.</param>
/// <param name="AffectedDocuments">How many documents' configuration the new pins change; null in a dry run or when not pinned.</param>
/// <param name="ReapplyRequested">Whether its changed documents are being ingested again.</param>
/// <param name="Problem">Why it was not pinned again (such as a dataset the caller may not edit); null when it was.</param>
public sealed record RolledOutDataset(DatasetId DatasetId, IReadOnlyList<string> Pins, int? AffectedDocuments, bool ReapplyRequested, string? Problem);

/// <summary>What a roll-out did, or would do.</summary>
/// <param name="Ontology">The ontology version carried forward, <c>name@version</c>.</param>
/// <param name="DryRun">Whether nothing was written.</param>
/// <param name="Templates">The templates published again, in the order they were.</param>
/// <param name="Datasets">The datasets pinned again.</param>
public sealed record OntologyRolloutResponse(string Ontology, bool DryRun, IReadOnlyList<RolledOutTemplate> Templates, IReadOnlyList<RolledOutDataset> Datasets);

/// <summary>A dataset's ingestion pins, as stored (<c>name@sha256:…</c>), in order.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="Pins">Its pins.</param>
public sealed record DatasetPins(DatasetId DatasetId, IReadOnlyList<string> Pins);
