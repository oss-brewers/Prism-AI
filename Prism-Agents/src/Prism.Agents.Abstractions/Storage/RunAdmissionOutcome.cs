namespace Prism.Agents.Storage;

/// <summary>What creating a run did (design 02, section 3).</summary>
public enum RunAdmissionOutcome
{
    /// <summary>The run was created.</summary>
    Created,

    /// <summary>A run with the same identifier, or the same idempotency key and request, existed; it is returned and nothing was created.</summary>
    Existing,

    /// <summary>The idempotency key was used for another request; nothing was created.</summary>
    IdempotencyConflict,

    /// <summary>The quota on concurrent runs is reached; nothing was created.</summary>
    QuotaExceeded,
}
