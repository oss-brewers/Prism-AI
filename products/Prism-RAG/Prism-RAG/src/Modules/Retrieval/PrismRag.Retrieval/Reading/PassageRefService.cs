using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using PrismRag.Abstractions.Access;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Reading;

/// <summary>
/// Passage handles protected by the host's data protection key ring with a lifetime (C1.6): the payload is the tenant,
/// the dataset, the document and the chunk, so that a handle is opaque, cannot be forged, expires, and names one tenant.
/// </summary>
/// <param name="protection">The host's data protection.</param>
/// <param name="context">The current tenant.</param>
internal sealed class PassageRefService(IDataProtectionProvider protection, IKnowledgeContext context) : IPassageRefs
{
    /// <summary>The purpose of the protector, which separates these handles from every other protected value.</summary>
    public const string Purpose = "Prism.Rag.PassageRefs.v1";

    /// <summary>How long a handle is valid unless the issuer says otherwise.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

    private readonly ITimeLimitedDataProtector _protector = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    /// <inheritdoc />
    public string Issue(PassageRef passage, TimeSpan? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(passage);
        var payload = string.Join('\n', passage.Tenant.ToString(), passage.Dataset.Value.ToString("N"), passage.Document.Value.ToString("N"), passage.ChunkId);
        return "pr_" + _protector.Protect(payload, lifetime ?? DefaultLifetime);
    }

    /// <inheritdoc />
    public Result<PassageRef> Resolve(string? handle)
    {
        if (handle is not { Length: > 3 } || !handle.StartsWith("pr_", StringComparison.Ordinal))
        {
            return Invalid();
        }

        string payload;
        try
        {
            payload = _protector.Unprotect(handle[3..], out _);
        }
        catch (CryptographicException)
        {
            return Invalid();
        }

        var parts = payload.Split('\n');
        if (parts.Length != 4 || !WorkspaceId.TryParse(parts[0], out var tenant) || !Guid.TryParse(parts[1], out var dataset) || !Guid.TryParse(parts[2], out var document))
        {
            return Invalid();
        }

        if (context.Current is not { } current || current != tenant)
        {
            return Error.Forbidden(PassageRefErrors.Foreign, "The passage handle was issued in another tenant.");
        }

        return new PassageRef(tenant, new DatasetId(dataset), new DocumentId(document), parts[3]);
    }

    private static Error Invalid() => Error.Validation(PassageRefErrors.Invalid, "The passage handle is not valid, or it has expired: read the passage again for a new one.");
}
