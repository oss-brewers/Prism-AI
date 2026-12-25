namespace Prism.Studio.Planes;

/// <summary>Edits a versioned settings document (L06, section 4.1): read, apply the edit, write with the version read; on a conflict read
/// again and re-apply, three times at most. The edit must be a function of the document it is given ("add this connection", not "replace
/// with what the screen showed"), so that it can be applied again to a newer one.</summary>
public static class SettingsEdit
{
    /// <summary>The attempts before a conflict is the caller's.</summary>
    public const int Attempts = 3;

    /// <summary>Applies an edit.</summary>
    public static async Task<Result<Versioned<T>>> EditAsync<T>(
        Func<CancellationToken, ValueTask<Versioned<T>?>> read,
        Func<T, int, CancellationToken, ValueTask<Versioned<T>>> write,
        Func<T, Result<T>> edit,
        T initial,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(edit);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var current = await read(ct) ?? new Versioned<T>(initial, 0);
            var edited = edit(current.Value);
            if (edited.IsFailure)
            {
                return edited.Error;
            }

            try
            {
                return await write(edited.Value, current.Version, ct);
            }
            catch (PlaneConflictException)
            {
                // read again and re-apply the edit
            }
        }

        return StudioErrors.Create(StudioErrors.PlaneVersionConflict, "The settings kept changing while they were being edited; try again.");
    }
}
