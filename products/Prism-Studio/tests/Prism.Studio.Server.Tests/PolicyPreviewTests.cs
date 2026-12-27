using System.Net;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.PublishRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary><c>POST /policy:preview</c> (L08, section 4.3; STU-GOV-2): the live apps a policy about to be saved would refuse, judged on the plans
/// their live versions run, and nothing saved.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PolicyPreviewTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_preview_names_the_live_apps_a_policy_would_refuse_and_saves_nothing()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _, design) = await DesignAsync(rig);
        var hash = await SaveAsync(builder, design, new
        {
            schemaVersion = "2.0",
            kind = "agent",
            nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions = "Help customers.", model = "default", limits = new { maxSteps = 30 } } } },
            edges = Array.Empty<object>(),
        });
        var (published, version) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        published.StatusCode.Should().Be(HttpStatusCode.Created, version.ToString());
        (await builder.SendAsync(HttpMethod.Post, $"{LiveApp.Acme}/apps", new { name = "Desk", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await builder.SendAsync(HttpMethod.Put, $"{LiveApp.Acme}/apps/desk/live", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (narrow, preview) = await rig.SendAsync(HttpMethod.Post, "policy:preview", ServerRig.Admin, new { limitCeiling = new { maxSteps = 10 } });
        narrow.StatusCode.Should().Be(HttpStatusCode.OK, preview.ToString());
        preview.GetProperty("checked").GetInt32().Should().Be(1);
        var affected = preview.GetProperty("affected").EnumerateArray().Should().ContainSingle().Subject;
        (affected.GetProperty("app").GetString(), affected.GetProperty("version").GetInt32(), affected.GetProperty("code").GetString())
            .Should().Be(("desk", 1, "policy.limits.exceed_ceiling"));
        affected.GetProperty("artefact").GetString().Should().Be("support--helper");

        var (_, wide) = await rig.SendAsync(HttpMethod.Post, "policy:preview", ServerRig.Admin, new { limitCeiling = new { maxSteps = 40 } });
        wide.GetProperty("affected").GetArrayLength().Should().Be(0, "the live version's 30 steps are within 40");

        (await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Admin)).Body.GetProperty("version").GetInt32().Should().Be(0, "a preview saves nothing");
        (await rig.SendAsync(HttpMethod.Post, "policy:preview", ServerRig.Builder, new { })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Post, "policy:preview", ServerRig.Admin, new { tools = new { maxRisk = "Wild" } })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
