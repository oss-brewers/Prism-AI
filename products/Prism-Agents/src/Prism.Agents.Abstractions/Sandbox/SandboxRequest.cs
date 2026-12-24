using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents.Sandbox;

/// <summary>One execution in a sandbox (design 10, sections 1 and 6): the language, the program, and its inputs, which the program reads from a
/// JSON file beside it. Equal by value.</summary>
public sealed record SandboxRequest
{
    private readonly IReadOnlyDictionary<string, JsonElement> _inputs = new Dictionary<string, JsonElement>();

    /// <summary>Creates a request.</summary>
    /// <param name="language">The language, such as <c>python</c>.</param>
    /// <param name="code">The program.</param>
    public SandboxRequest(string language, string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentNullException.ThrowIfNull(code);
        Language = language;
        Code = code;
    }

    /// <summary>The language.</summary>
    public string Language { get; }

    /// <summary>The program.</summary>
    public string Code { get; }

    /// <summary>The inputs, by name.</summary>
    public IReadOnlyDictionary<string, JsonElement> Inputs { get => _inputs; init => _inputs = Frozen.Json(value); }

    /// <summary>The wall-clock limit of this execution, below the sandbox's; the sandbox's when null.</summary>
    public TimeSpan? TimeLimit { get; init; }

    /// <inheritdoc />
    public bool Equals(SandboxRequest? other) =>
        other is not null && string.Equals(Language, other.Language, StringComparison.Ordinal) && string.Equals(Code, other.Code, StringComparison.Ordinal)
        && TimeLimit == other.TimeLimit && Frozen.SameJson(Inputs, other.Inputs);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Language, Code, TimeLimit);
}
