namespace Prism.Agents;

/// <summary>The adapter cannot do what was asked. A retry cannot succeed.</summary>
public sealed class CapabilityNotSupportedException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="capability">The capability that is missing.</param>
    /// <param name="message">What was asked; a message naming the capability when null.</param>
    public CapabilityNotSupportedException(string capability, string? message = null)
        : base(message ?? $"The adapter does not support '{capability}'.", null)
    {
        Capability = capability ?? throw new ArgumentNullException(nameof(capability));
    }

    /// <summary>The capability that is missing.</summary>
    public string Capability { get; }

    /// <inheritdoc />
    public override bool Retryable => false;
}
