namespace Prism.Agents.Protocols.A2A;

/// <summary>How a governed agent is served over the Agent-to-Agent protocol (design 04, section 10.5): what its card says, the longest message
/// it takes, and how long a message waits for its run before the answer is the run as a task that is still working.</summary>
public sealed class A2AServingOptions
{
    /// <summary>The name the agent's card gives; the agent's own name when null.</summary>
    public string? Name { get; set; }

    /// <summary>What the agent's card says the agent does. Default: <c>An agent served by Prism-Agents.</c></summary>
    public string Description { get; set; } = "An agent served by Prism-Agents.";

    /// <summary>The version the agent's card gives. Default: <c>1.0.0</c>.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>The longest text a message may carry, in characters. Default: 32,768.</summary>
    public int MaxInputLength { get; set; } = 32_768;

    /// <summary>How long a message waits for its run to end. A run that has not ended by then, such as one that waits for an approval, is
    /// answered as a task that is still working, whose identifier is the run's, and is read later with <c>GetTask</c>. Default: 2 minutes.</summary>
    public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Checks the options.</summary>
    /// <exception cref="ArgumentException">A value is out of range, with the setting it concerns.</exception>
    internal void Validate()
    {
        if (Name is not null && string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException("Name must not be blank; leave it null for the agent's own name.", nameof(Name));
        }

        if (string.IsNullOrWhiteSpace(Description))
        {
            throw new ArgumentException("Description must say what the agent does.", nameof(Description));
        }

        if (string.IsNullOrWhiteSpace(Version))
        {
            throw new ArgumentException("Version must not be blank.", nameof(Version));
        }

        if (MaxInputLength is < 1 or > 1_048_576)
        {
            throw new ArgumentException("MaxInputLength must be between 1 and 1,048,576 characters.", nameof(MaxInputLength));
        }

        if (MaxWait <= TimeSpan.Zero || MaxWait > TimeSpan.FromMinutes(30))
        {
            throw new ArgumentException("MaxWait must be above zero and at most 30 minutes.", nameof(MaxWait));
        }
    }
}
