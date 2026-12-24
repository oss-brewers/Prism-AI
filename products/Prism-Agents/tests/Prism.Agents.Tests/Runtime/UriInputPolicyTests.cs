using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>Design 04, section 9.2 (AGT-11) and design 09, section 2: a part by reference (<see cref="UriContent"/>) is fetched by the model's
/// provider, not by Prism-Agents, so it is allowed only where the tenant's settings allow it, and a tenant's switch widens nothing: it takes effect
/// only when the deployment's <c>Prism:Agents:Files:AllowUriInput</c> is on too. A refusal comes before the run starts, with
/// <c>policy.not_permitted</c>.</summary>
[Trait("Category", "Component")]
public sealed class UriInputPolicyTests
{
    public static TheoryData<bool, bool, bool> Switches => new()
    {
        { false, false, false },
        { true, false, false },
        { false, true, false },
        { true, true, true },
    };

    [Theory]
    [MemberData(nameof(Switches))]
    public async Task A_part_by_reference_is_allowed_only_when_the_deployment_and_the_tenant_both_allow_it(bool deployment, bool tenant, bool allowed)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("A parcel.")], host: h => h.WithOptions(o => o.Files.AllowUriInput = deployment));
        if (tenant)
        {
            await WriteAsync(rig, new TenantSettings { AllowUriInput = true });
        }

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [ByReference()] }, Ct).AsTask();

        if (allowed)
        {
            var handle = await start();
            await rig.RunAsync(RunCursor.Start(handle.Tenant, handle.Id));
            rig.Model.Requests.Single().Messages.SelectMany(m => m.Contents).OfType<UriContent>().Single().Uri.Should().Be(new Uri("https://example.test/parcel.jpg"));
        }
        else
        {
            var refusal = (await start.Should().ThrowAsync<RunRefusedException>()).Which;
            refusal.Error.Code.Should().Be(AgentErrorCodes.PolicyNotPermitted);
            refusal.Error.Message.Should().Contain("AllowUriInput");
            rig.ModelCalls.Should().Be(0);
            var listed = await rig.Host.Services.GetRequiredService<IRunStore>().ListAsync(rig.Host.Tenant, new RunQuery(), Ct);
            listed.Items.Should().BeEmpty("a refused start creates no run");
        }
    }

    [Fact]
    public void A_tenant_cannot_turn_input_by_reference_on_when_the_deployment_has_it_off_and_a_stored_switch_is_clamped()
    {
        var off = DeploymentPolicy.From(new PrismAgentsOptions());
        var on = DeploymentPolicy.From(new PrismAgentsOptions { Files = { AllowUriInput = true } });
        var tenant = new TenantSettings { AllowUriInput = true };

        SettingsNarrowing.Check(tenant, off).Should().ContainSingle(e => e.Code == AgentErrorCodes.SettingsExceedsDeployment && e.Setting == "AllowUriInput");
        SettingsNarrowing.Check(tenant, on).Should().BeEmpty();
        var (narrowed, clamped) = SettingsNarrowing.Narrow(tenant, off);
        (narrowed.AllowUriInput, clamped).Should().BeEquivalentTo((false, new[] { "AllowUriInput" }));
        SettingsNarrowing.Narrow(tenant, on).Settings.AllowUriInput.Should().BeTrue();
        SettingsNarrowing.ChangedFields(new TenantSettings(), tenant).Should().Equal("AllowUriInput");
    }

    private static async Task WriteAsync(Rig rig, TenantSettings settings) =>
        await rig.Host.Services.GetRequiredService<ITenantStore>().WriteSettingsAsync(rig.Host.Tenant, settings, 0, "operator", Ct);

    private static ChatMessage ByReference() => new(ChatRole.User, [new TextContent("What is this?"), new UriContent(new Uri("https://example.test/parcel.jpg"), "image/jpeg")]);
}
