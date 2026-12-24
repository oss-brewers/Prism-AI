using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.2: a run keeps the version it started with, and is never migrated to another (design 04, section 2.2; STA-16).</summary>
[Trait("Category", "Component")]
public sealed class AgentVersionGoneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_whose_version_is_gone_must_end_with_AgentVersionUnavailable()
    {
        var source = new DictionarySource().Add(Agents.Support().WithVersion("1").Build());
        await using var host = await Host(source);
        var handle = await host.Runner.StartAsync(Request(), Ct);
        source.Remove("support", "1");
        await using var fresh = await Host(source);
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(handle.Tenant, handle.Id, Ct);
        var resolution = await new RunAgentResolver(fresh.Services.GetRequiredService<IAgentCatalog>()).ResolveAsync(run!, Ct);
        resolution.Agent.Should().BeNull();
        resolution.EndReason.Should().Be(RunEndReason.AgentVersionUnavailable);
        resolution.Error!.Code.Should().Be(AgentErrorCodes.AgentVersionUnavailable);
    }

    [Fact]
    public async Task A_run_whose_version_now_has_another_configuration_is_not_migrated()
    {
        var source = new DictionarySource().Add(Agents.Support().WithVersion("1").Build());
        await using var host = await Host(source);
        var handle = await host.Runner.StartAsync(Request(), Ct);
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(handle.Tenant, handle.Id, Ct);
        var changed = run! with { ConfigHash = new string('0', 64) };
        var resolution = await new RunAgentResolver(host.Services.GetRequiredService<IAgentCatalog>()).ResolveAsync(changed, Ct);
        resolution.EndReason.Should().Be(RunEndReason.AgentVersionUnavailable);
        resolution.Error!.Message.Should().Contain("not migrated");
    }

    [Fact]
    public async Task A_run_in_flight_keeps_its_version_and_a_new_run_takes_the_newest()
    {
        var source = new DictionarySource().Add(Agents.Support().WithVersion("1").WithInstructions("Version one.").Build());
        await using var host = await Host(source);
        var runs = host.Services.GetRequiredService<IRunStore>();
        var first = await runs.GetAsync(host.Tenant, (await host.Runner.StartAsync(Request(), Ct)).Id, Ct);
        source.Add(Agents.Support().WithVersion("2").WithInstructions("Version two.").Build());
        var second = await runs.GetAsync(host.Tenant, (await host.Runner.StartAsync(Request(), Ct)).Id, Ct);
        (first!.AgentVersion, second!.AgentVersion).Should().Be(("1", "2"));
        var resolver = new RunAgentResolver(host.Services.GetRequiredService<IAgentCatalog>());
        (await resolver.ResolveAsync(first, Ct)).Agent!.Definition.Instructions.Should().Be("Version one.");
        (await resolver.ResolveAsync(second, Ct)).Agent!.Definition.Instructions.Should().Be("Version two.");
    }

    [Fact]
    public async Task Changing_the_instructions_yields_a_new_version_with_no_code_change()
    {
        await using var before = await AgentTestHost.Create().WithModel("helper").WithAgent("support", a => a.WithInstructions("Be brief.").UseModel("scripted/helper")).Idle().BuildAsync(Ct);
        await using var after = await AgentTestHost.Create().WithModel("helper").WithAgent("support", a => a.WithInstructions("Be thorough.").UseModel("scripted/helper")).Idle().BuildAsync(Ct);
        var one = await before.Services.GetRequiredService<IRunStore>().GetAsync(before.Tenant, (await before.Runner.StartAsync(Request(), Ct)).Id, Ct);
        var two = await after.Services.GetRequiredService<IRunStore>().GetAsync(after.Tenant, (await after.Runner.StartAsync(Request(), Ct)).Id, Ct);
        one!.AgentVersion.Should().NotBe(two!.AgentVersion);
        (one.AgentVersion[0], two.AgentVersion[0]).Should().Be(('h', 'h'));
    }

    private static RunRequest Request() => new() { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is my order?")] };

    private static Task<AgentTestHost> Host(DictionarySource source) =>
        AgentTestHost.Create().WithModel("helper").WithServices(s => s.AddSingleton<IAgentDefinitionSource>(source)).Idle().BuildAsync(Ct);
}
