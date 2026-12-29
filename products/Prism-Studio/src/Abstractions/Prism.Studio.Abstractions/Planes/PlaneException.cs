namespace Prism.Studio.Planes;

/// <summary>A plane's failure, translated to Studio's terms (L06, section 4): the error carries Studio's code or the component's, its
/// kind and whether a retry can succeed.</summary>
public class PlaneException(Error error, Exception? inner = null) : Exception(error?.Message, inner)
{
    /// <summary>The error.</summary>
    public Error Error { get; } = error ?? throw new ArgumentNullException(nameof(error));
}

/// <summary>A settings document changed since it was read: read it again and re-apply the edit (L06, section 4.1).</summary>
public sealed class PlaneConflictException(Error error, Exception? inner = null) : PlaneException(error, inner);
