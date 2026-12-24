using Prism.Agents.Tools;

namespace Prism.Agents.Conformance.Tools;

/// <summary>A call of one tool with its arguments, as <c>TCK-TOOL</c> makes it.</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="Arguments">Its arguments.</param>
public sealed record ToolKitCall(string Tool, IReadOnlyDictionary<string, object?> Arguments);

/// <summary>An outbound request that a tool made during the kit, as the fixture's scripted service saw it.</summary>
/// <param name="Uri">Where it went.</param>
/// <param name="ThroughGuard">Whether it came through a client of the host's guarded factory.</param>
public sealed record ToolKitRequest(Uri Uri, bool ThroughGuard);

/// <summary>What a tool provider is tested with by <c>TCK-TOOL</c> (design 06, section 1; design 03, section 6): the provider, the services its
/// tools are given (the guarded client factory and the credentials among them), the calls that must succeed offline, and those that must be
/// refused.</summary>
public abstract class ToolProviderFixture
{
    /// <summary>The provider under test.</summary>
    public abstract IToolProvider Provider { get; }

    /// <summary>Calls that succeed against the fixture's scripted services; at least one.</summary>
    public abstract IReadOnlyList<ToolKitCall> ValidCalls { get; }

    /// <summary>Calls with missing or wrong arguments, which must give a message or a tool's failure.</summary>
    public virtual IReadOnlyList<ToolKitCall> InvalidCalls => [];

    /// <summary>The credential values revealed to the tools; none may appear in a result.</summary>
    public virtual IReadOnlyList<string> Credentials => [];

    /// <summary>The host's services, which a tool reaches through its <see cref="ToolContext"/> and its activation.</summary>
    public abstract IServiceProvider Services { get; }

    /// <summary>Whether the valid calls call out, so that every request they make must come through the guarded factory.</summary>
    public virtual bool CallsOut => false;

    /// <summary>The requests the fixture's scripted services received.</summary>
    public virtual IReadOnlyList<ToolKitRequest> Requests => [];

    /// <summary>How long a call may take before the kit counts it as hung.</summary>
    public virtual TimeSpan CallTimeout => TimeSpan.FromSeconds(30);
}
