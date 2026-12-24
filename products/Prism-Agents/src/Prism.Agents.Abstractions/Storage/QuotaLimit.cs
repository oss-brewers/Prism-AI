namespace Prism.Agents.Storage;

/// <summary>A tenant's limit for a quota (design 02, section 4.1). Without one the deployment's default applies.</summary>
/// <param name="Kind">The quota.</param>
/// <param name="Limit">The limit.</param>
public sealed record QuotaLimit(QuotaKind Kind, long Limit);
