using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Probe;

/// <summary>WP-0.5, PLT-8: the framework behaves at the pinned version as design 04, section 12, assumes. One case for each behaviour B1 to B11,
/// asserting the statements the design relies on; the members the design names; and the whole summary against the record of the pinned version
/// (<c>results/&lt;version&gt;/summary.txt</c>). Set <c>PRISM_UPDATE_SNAPSHOTS=1</c> to write the record of a new version.</summary>
[Trait("Category", "Unit")]
public sealed class FrameworkProbeTests
{
    private static readonly Lazy<Task<IReadOnlyList<ProbeStatement>>> Statements = new(() => ProbeRunner.RunAsync(CancellationToken.None));

    public static TheoryData<string> Behaviours => new() { "B1", "B2", "B3", "B4", "B5", "B6", "B7", "B8", "B9", "B10", "B11" };

    /// <summary>The Agent Framework version loaded, without its build metadata.</summary>
    public static string FrameworkVersion { get; } = typeof(AIAgent).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    [Theory]
    [MemberData(nameof(Behaviours))]
    public async Task Each_behaviour_holds_as_the_design_relies_on_it(string behaviour)
    {
        var statements = (await Statements.Value).Where(s => s.Behaviour == behaviour).ToList();
        statements.Should().NotBeEmpty();
        statements.Where(s => s.Relied is { } relied && s.Observed != relied).Select(s => s.Line).Should().BeEmpty($"design 04, section 12, relies on {behaviour}");
    }

    [Fact]
    public async Task The_summary_matches_the_record_of_the_pinned_version()
    {
        var current = string.Join('\n', (await Statements.Value).Select(s => s.Line)) + "\n";
        var name = Path.Combine("results", FrameworkVersion, "summary.txt");
        if (Environment.GetEnvironmentVariable("PRISM_UPDATE_SNAPSHOTS") == "1")
        {
            var target = Path.Combine(SourceFolder(), name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, Header() + current, TestContext.Current.CancellationToken);
            return;
        }

        var path = Path.Combine(AppContext.BaseDirectory, name);
        Assert.SkipWhen(!File.Exists(path) && Environment.GetEnvironmentVariable("PRISM_PROBE_ALLOW_UNRECORDED") == "1",
            $"No record of Agent Framework {FrameworkVersion} yet: the nightly matrix runs the behaviours at a newer release before its record is reviewed.");
        File.Exists(path).Should().BeTrue($"a record of Agent Framework {FrameworkVersion} is committed; run once with PRISM_UPDATE_SNAPSHOTS=1 and review it");
        var recorded = (await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken)).Where(l => l.StartsWith('[')).ToList();
        var observed = current.TrimEnd('\n').Split('\n');
        recorded.Except(observed).Concat(observed.Except(recorded).Select(l => "now: " + l)).Should()
            .BeEmpty($"the probe at Agent Framework {FrameworkVersion} observes what its record says; a difference is a changed behaviour to log in STATUS.md");
    }

    [Fact]
    public void The_members_the_design_relies_on_exist_at_the_pinned_version()
    {
        // Design 04, section 12: the members marked with an asterisk, which Prism-RAG's probe did not cover.
        (Type Type, string Member)[] members =
        [
            (typeof(ChatClientAgentOptions), nameof(ChatClientAgentOptions.UseProvidedChatClientAsIs)),
            (typeof(ChatClientAgentOptions), nameof(ChatClientAgentOptions.ChatHistoryProvider)),
            (typeof(ChatClientAgentOptions), nameof(ChatClientAgentOptions.AIContextProviders)),
            (typeof(ChatClientAgentRunOptions), nameof(ChatClientAgentRunOptions.ChatClientFactory)),
            (typeof(FunctionInvokingChatClient), nameof(FunctionInvokingChatClient.FunctionInvoker)),
            (typeof(FunctionInvokingChatClient), nameof(FunctionInvokingChatClient.AllowConcurrentInvocation)),
            (typeof(FunctionInvokingChatClient), nameof(FunctionInvokingChatClient.MaximumIterationsPerRequest)),
            (typeof(FunctionInvokingChatClient), nameof(FunctionInvokingChatClient.IncludeDetailedErrors)),
            (typeof(FunctionInvokingChatClient), nameof(FunctionInvokingChatClient.TerminateOnUnknownCalls)),
            (typeof(FunctionInvocationContext), nameof(FunctionInvocationContext.Terminate)),
            (typeof(FunctionInvocationContext), nameof(FunctionInvocationContext.FunctionCallIndex)),
            (typeof(FunctionInvocationContext), nameof(FunctionInvocationContext.FunctionCount)),
            (typeof(FunctionInvocationContext), nameof(FunctionInvocationContext.CallContent)),
            (typeof(FunctionInvocationContext), nameof(FunctionInvocationContext.Arguments)),
            (typeof(AIFunctionArguments), nameof(AIFunctionArguments.Context)),
            (typeof(AIFunctionFactoryOptions), nameof(AIFunctionFactoryOptions.ConfigureParameterBinding)),
            (typeof(FunctionCallContent), nameof(FunctionCallContent.InformationalOnly)),
            (typeof(AgentSession), nameof(AgentSession.StateBag)),
            (typeof(AIAgent), nameof(AIAgent.SerializeSessionAsync)),
            (typeof(AIAgent), nameof(AIAgent.DeserializeSessionAsync)),
            (typeof(AIAgent), nameof(AIAgent.CreateSessionAsync)),
        ];
        members.Where(m => m.Type.GetMember(m.Member, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Length == 0)
            .Select(m => $"{m.Type.Name}.{m.Member}").Should().BeEmpty();
        new[] { typeof(IChatReducer), typeof(ToolApprovalRequestContent), typeof(ToolApprovalResponseContent), typeof(DelegatingAIAgent), typeof(AIAgentMetadata),
            typeof(AIContextProvider), typeof(ChatHistoryProvider) }.Should().OnlyContain(t => t.IsPublic);
    }

    [Fact]
    public void The_probe_runs_at_the_pinned_versions()
    {
        var requested = typeof(FrameworkProbeTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "FrameworkVersion").Value;
        FrameworkVersion.Should().Be(requested, "the probe runs at the version the build asked for: Directory.Packages.props pins 1.29.0, the nightly matrix sets others");
        Directory.Exists(Path.Combine(AppContext.BaseDirectory, "results", "1.29.0")).Should().BeTrue("the suite's pin, 1.29.0, has a committed record (WP-0.5)");
        typeof(IChatClient).Assembly.GetName().Version!.Major.Should().Be(11);
    }

    private static string Header() =>
        $"# The statements of the framework probe (tests/Prism.Agents.Probe) at Microsoft Agent Framework {FrameworkVersion} and Microsoft.Extensions.AI " +
        $"{typeof(IChatClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]}, on {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}.\n" +
        "# [TRUE ] observed, [FALSE] not observed. A [FALSE] is not a failure: FrameworkProbeTests says which value the design relies on.\n";

    private static string SourceFolder([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}
