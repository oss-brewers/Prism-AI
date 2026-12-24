using Prism.Agents.Sandbox;
using Prism.Agents.Testing.Sandbox;

/// <summary>A STAND-IN FOR A SANDBOX, so that the sample runs with no container engine: the testing package's fake provider, which runs no
/// code at all. It interprets a script of one directive a line (print, read, write), copies files in and out as a real provider does, and
/// declares Python only so that the code tool offers it. Use <c>--container</c> to run real Python.</summary>
internal static class StandIn
{
    /// <summary>What the scripted model sends to the stand-in: show the input, and write the chart a real program would draw.</summary>
    public const string Program = """
        read sales.csv
        write chart.svg <svg xmlns="http://www.w3.org/2000/svg" width="200" height="220"><rect x="10" y="20" width="40" height="170"/><text x="10" y="210">north</text></svg>
        print {'north': 160.0, 'east': 95.0, 'south': 80.0}
        """;

    public static ISandboxProvider Provider()
    {
        var fake = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "stand-in");
        fake.Descriptor = fake.Descriptor with { Languages = ["python"] };
        return fake;
    }
}
