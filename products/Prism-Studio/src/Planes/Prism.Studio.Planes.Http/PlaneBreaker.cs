namespace Prism.Studio.Planes.Http;

/// <summary>The circuit of one plane over HTTP (L06, section 4): open after a number of consecutive failures, then half-open after a while, when one
/// call is let through to try; a success closes it and a failure opens it again. While it is open every call fails at once with
/// <c>studio.plane.unavailable</c>, and the health page shows it.</summary>
public sealed class PlaneBreaker(int failures, TimeSpan openFor, TimeProvider time)
{
    private readonly Lock _gate = new();
    private int _consecutive;
    private DateTimeOffset? _openUntil;
    private bool _trying;

    /// <summary>Whether the circuit refuses calls now.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _openUntil is { } until && (time.GetUtcNow() < until || _trying);
            }
        }
    }

    /// <summary>Whether a call may go: always while closed; once, to try, when an open circuit's time is up.</summary>
    public bool TryEnter()
    {
        lock (_gate)
        {
            if (_openUntil is not { } until)
            {
                return true;
            }

            if (time.GetUtcNow() < until || _trying)
            {
                return false;
            }

            _trying = true;
            return true;
        }
    }

    /// <summary>A call succeeded: the circuit closes.</summary>
    public void Succeeded()
    {
        lock (_gate)
        {
            _consecutive = 0;
            _openUntil = null;
            _trying = false;
        }
    }

    /// <summary>A call failed: the circuit opens at the threshold, or again at once after a failed try.</summary>
    public void Failed()
    {
        lock (_gate)
        {
            _consecutive++;
            if (_trying || _consecutive >= failures)
            {
                _openUntil = time.GetUtcNow() + openFor;
            }

            _trying = false;
        }
    }
}
