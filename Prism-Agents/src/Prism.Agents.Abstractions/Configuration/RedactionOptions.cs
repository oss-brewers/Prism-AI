namespace Prism.Agents;

/// <summary>The settings of redaction, under <c>Prism:Agents:Redaction</c> (design 02, section 9; design 11, section 8; SEC-8).</summary>
public sealed class RedactionOptions
{
    /// <summary>Redact what a resumed step needs exactly, the model's response and the arguments of calls that have not run, as soon as it is
    /// recorded, rather than keeping it exact and encrypted until the step's commit. Needed to run a redactor with no key provider under a
    /// durable run host: a call whose arguments the redactor changed, and whose step a restart interrupted, is then not executed after the
    /// restart (ADR-017). Default: false.</summary>
    public bool AllowLossyResume { get; set; }
}
