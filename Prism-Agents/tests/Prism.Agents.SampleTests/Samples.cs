using System.Diagnostics;
using System.Reflection;

namespace Prism.Agents.SampleTests;

/// <summary>Where the samples are, and a sample run as its own process: the program the sample's project built with this project, in the
/// development environment, with no model key in its environment, so that it answers from the scripted model.</summary>
internal static class Samples
{
    public static readonly IReadOnlyList<string> All =
        ["QuickStart", "Approvals", "DurableApprovals", "KnowledgeAgent", "CodeInterpreter", "MultiAgent", "ThirdPartyProvider", "Server", "Evaluation"];

    public static string Root { get; } = FindRoot();

    private static string Configuration { get; } = typeof(Samples).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";

    public static string Folder(string sample) => Path.Combine(Root, "samples", sample);

    public static string Program(string sample) => Path.Combine(Folder(sample), "bin", Configuration, "net11.0", $"{sample}.dll");

    /// <summary>Runs the sample's program with the arguments; its exit code and what it wrote, with LF line endings.</summary>
    public static async Task<SampleRun> RunAsync(string sample, string[]? arguments = null, IReadOnlyDictionary<string, string>? environment = null, TimeSpan? patience = null)
    {
        var program = Program(sample);
        File.Exists(program).Should().BeTrue($"the sample {sample} is built with the tests ({program})");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(program)!,
        };
        start.ArgumentList.Add(program);
        foreach (var argument in arguments ?? [])
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment.Remove("Prism__Gateway__Secrets__anthropic");
        start.Environment.Remove("PrismRag__Endpoint");
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(patience ?? TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The sample {sample} did not end within its time: {await output}{await error}");
        }

        return new SampleRun(sample, process.ExitCode, (await output).ReplaceLineEndings("\n"), (await error).ReplaceLineEndings("\n"));
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The solution root (Prism.Agents.slnx) was not found.");
    }
}

/// <summary>What a sample's process did.</summary>
internal sealed record SampleRun(string Sample, int ExitCode, string Output, string Error)
{
    /// <summary>Asserts that the process ended with exit code 0, and returns what it wrote.</summary>
    public string Succeeded()
    {
        ExitCode.Should().Be(0, $"the sample {Sample} runs to its end; it wrote:\n{Output}\n{Error}");
        return Output;
    }
}
