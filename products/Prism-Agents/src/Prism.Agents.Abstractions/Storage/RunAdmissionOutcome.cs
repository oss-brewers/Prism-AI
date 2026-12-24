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

    /// <summary>The run is a child, and its tree changed since its reservation was computed (<see cref="NewRun.ExpectedTreeVersion"/>); nothing
    /// was created. The caller computes the reservation again.</summary>
    TreeChanged,

    /// <summary>The run asked for its session alone (<see cref="NewRun.ExclusiveSession"/>), and another run of the session has not ended; nothing
    /// was created. <see cref="RunAdmission.Run"/> is that run, when it was found.</summary>
    SessionBusy,
}
