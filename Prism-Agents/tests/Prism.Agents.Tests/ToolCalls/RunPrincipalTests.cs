using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.1: the principal a tool receives is the end user the run acts for (design 09, section 6; SEC-6), and never the identity of the
/// process: a run with no user is anonymous.</summary>
[Trait("Category", "Component")]
public sealed class RunPrincipalTests
{
    [Fact]
    public async Task The_principal_is_the_requests_user()
    {
        var probe = new ContextProbe();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("whoami", null, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddTool(probe.Function, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync(new RunPrincipal(new UserId("ana@example.com")) { DisplayName = "Ana" });

        await rig.RunAsync(cursor);

        var user = probe.Contexts.Single().User;
        user.Should().NotBeNull();
        user!.Id.Should().Be(new UserId("ana@example.com"));
        (await rig.RecordAsync(cursor)).User.Should().Be(new UserId("ana@example.com"), "the run keeps the user it acts for, which every later step reads");
    }

    [Fact]
    public async Task A_run_with_no_user_is_anonymous_and_never_the_process_identity()
    {
        var probe = new ContextProbe();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("whoami", null, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddTool(probe.Function, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync(user: null);

        await rig.RunAsync(cursor);

        var context = probe.Contexts.Single();
        context.User.Should().BeNull("an anonymous run has no principal; the process's account is never put in its place");
    }
}
