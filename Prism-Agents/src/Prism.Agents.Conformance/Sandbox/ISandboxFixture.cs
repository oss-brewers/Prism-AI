using Prism.Agents.Sandbox;

namespace Prism.Agents.Conformance.Sandbox;

/// <summary>What a sandbox provider supplies to run <c>TCK-SANDBOX</c> (design 03, section 6; design 10, section 16): the provider over its real
/// runtime, and the suite's programs written in a language it runs. A fixture that cannot start its runtime fails; it does not skip.</summary>
public interface ISandboxFixture
{
    /// <summary>Makes the provider. Each case uses tenants and sessions of its own, so cases may share one provider.</summary>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The provider.</returns>
    ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct);

    /// <summary>The suite's programs, in a language the provider runs.</summary>
    SandboxPrograms Programs { get; }
}

/// <summary>The programs the cases of <c>TCK-SANDBOX</c> run, in one language of the provider.</summary>
public sealed record SandboxPrograms
{
    /// <summary>The language, such as <c>python</c>.</summary>
    public required string Language { get; init; }

    /// <summary>Writes the line <c>hello</c> to its output and exits with 0.</summary>
    public required string PrintHello { get; init; }

    /// <summary>Writes a line to its error stream and exits with 3.</summary>
    public required string ExitThree { get; init; }

    /// <summary>Runs until it is stopped.</summary>
    public required string RunForever { get; init; }

    /// <summary>Returns, as its result, the JSON of its input named <c>value</c>.</summary>
    public required string ReturnInput { get; init; }

    /// <summary>Writes the file <c>out.txt</c> with the text <c>done</c>.</summary>
    public required string WriteFile { get; init; }

    /// <summary>Writes the content of the file <c>in.txt</c> to its output.</summary>
    public required string ReadFile { get; init; }

    /// <summary>Writes far more than 1 KiB to its output.</summary>
    public required string Flood { get; init; }
}
