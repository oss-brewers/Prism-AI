using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Server.Tests;

/// <summary>T5.3: what can be drawn is data that the server gives, by kind and by what is installed (design 03, section 3; L09, section 2.4).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class CatalogueRouteTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Plugin : INodeDescriptorSource
    {
        public IReadOnlyList<NodeDescriptor> Describe() =>
            [new NodeDescriptor { TypeId = "acme.translate", DisplayName = "Translate", Category = "ai", Provider = "acme-pack", Kinds = [CanvasKind.Flow] }];
    }

    private static IEnumerable<string> Types(JsonElement catalogue) => catalogue.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("typeId").GetString()!);

    [Fact]
    public async Task Each_kind_lists_its_types_with_the_categories_and_the_capabilities()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        var (response, agent) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=agent");

        response.StatusCode.Should().Be(HttpStatusCode.OK, agent.ToString());
        Types(agent).Should().Contain(["agent", "tool", "guardrail", "skill"]).And.NotContain(["begin", "lead"]);
        var hub = agent.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("typeId").GetString() == "agent");
        hub.GetProperty("role").GetString().Should().Be("hub");
        hub.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()).Should().Equal("agent");
        hub.GetProperty("configSchema").GetProperty("properties").GetProperty("instructions").GetProperty("x-accepts").GetString().Should().Be("template");
        hub.GetProperty("enabled").GetBoolean().Should().BeTrue();
        agent.GetProperty("categories").EnumerateArray().Select(c => c.GetProperty("id").GetString()).Should().Contain(["attachments", "control"]);
        agent.GetProperty("etag").GetString().Should().Be(response.Headers.ETag!.Tag);

        var (_, all) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes");
        Types(all).Should().Contain(["begin", "lead", "tool"]);
        (await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=robot")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_the_context_plane_its_types_are_absent_and_a_policy_without_sandboxes_disables_code()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: new DeploymentPolicy { Sandbox = new SandboxPolicyRules { Allowed = false } });

        var (_, flow) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=flow");
        var (_, capabilities) = await rig.SendAsync(HttpMethod.Get, "catalog/capabilities");

        Types(flow).Should().NotContain(["retrieval", "answer", "memory-read"]);
        var code = flow.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("typeId").GetString() == "code");
        code.GetProperty("enabled").GetBoolean().Should().BeFalse();
        code.GetProperty("disabledReason").GetString().Should().Contain("sandboxes");
        capabilities.GetProperty("context").GetBoolean().Should().BeFalse();
        capabilities.GetProperty("sandbox").GetBoolean().Should().BeFalse();
        capabilities.GetProperty("bindings").GetArrayLength().Should().Be(0);
        flow.GetProperty("capabilities").GetProperty("sandbox").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task With_a_context_plane_its_types_are_present()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IContextPlane>(new FakeContextPlane()));

        var (_, context) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=context");
        var (_, capabilities) = await rig.SendAsync(HttpMethod.Get, "catalog/capabilities");

        Types(context).Should().Contain(["dataset", "parse", "chunk", "index", "strategy"]);
        capabilities.GetProperty("context").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("sandbox").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_entity_tag_changes_when_a_plugin_adds_a_type_and_otherwise_the_answer_is_not_modified()
    {
        string tag;
        await using (var rig = await ServerRig.CreateAsync(postgres))
        {
            var (first, _) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=flow");
            tag = first.Headers.ETag!.Tag;

            using var again = rig.Request(HttpMethod.Get, "catalog/nodes?kind=flow");
            again.Headers.IfNoneMatch.ParseAdd(tag);
            var unchanged = await rig.Client.SendAsync(again, Ct);
            unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
            unchanged.Headers.ETag!.Tag.Should().Be(tag);
        }

        await using var withPlugin = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<INodeDescriptorSource, Plugin>());
        using var request = withPlugin.Request(HttpMethod.Get, "catalog/nodes?kind=flow");
        request.Headers.IfNoneMatch.ParseAdd(tag);
        var changed = await withPlugin.Client.SendAsync(request, Ct);

        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        changed.Headers.ETag!.Tag.Should().NotBe(tag);
        var body = JsonElement.Parse(await changed.Content.ReadAsStringAsync(Ct));
        Types(body).Should().Contain("acme.translate");
        body.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("typeId").GetString() == "acme.translate").GetProperty("provider").GetString().Should().Be("acme-pack");
    }
}
