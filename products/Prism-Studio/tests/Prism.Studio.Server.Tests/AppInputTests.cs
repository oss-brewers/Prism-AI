using System.Net;
using System.Text.Json;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.PublishRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>The input an app's live version takes (L09, section 3.5): <c>GET …/apps/{app}</c> describes the form its flow's Start node declares, as the
/// version that is live holds it, so that a client builds the form of <c>POST …/apps/{app}/runs</c>; it is absent while the app is not live and
/// when the design declares no form.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppInputTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static object Flow(params object[] inputs) => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = inputs.Length == 0 ? (object)new { mode = "task" } : new { mode = "task", inputs } },
            new { id = "say", type = "message", config = new { text = "Taken." } },
        },
        edges = new object[] { new { from = "begin", to = "say" } },
    };

    private static bool Has(JsonElement value, string property) => value.TryGetProperty(property, out var found) && found.ValueKind != JsonValueKind.Null;

    private static async Task<int> PublishAsync(Browser by, string design, object document)
    {
        var hash = await SaveAsync(by, design, document);
        var (published, view) = await by.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        return view.GetProperty("version").GetProperty("number").GetInt32();
    }

    [Fact]
    public async Task An_app_describes_the_form_its_live_version_declares_and_not_a_later_version_that_is_not_live()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig, design: "intake", kind: "flow");
        await PublishAsync(ada, design, Flow(
            new { name = "orderId", label = "Order", type = "text", required = true },
            new { name = "tone", type = "dropdown", options = new[] { "warm", "plain" } },
            new { name = "copies", type = "number" }));
        var (made, app) = await ada.SendAsync(HttpMethod.Post, $"{Acme}/apps", new { name = "Intake", kind = "api", design = "intake" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, app.ToString());

        // Not live: nothing takes a run, so nothing is described.
        Has((await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/intake")).Body, "input").Should().BeFalse();

        (await ada.SendAsync(HttpMethod.Put, $"{Acme}/apps/intake/live", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (read, view) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/intake");

        read.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        var input = view.GetProperty("input");
        input.GetProperty("version").GetInt32().Should().Be(1);
        input.GetProperty("mode").GetString().Should().Be("task");
        var fields = input.GetProperty("fields").EnumerateArray().ToList();
        fields.Select(f => f.GetProperty("name").GetString()).Should().Equal("orderId", "tone", "copies");
        (fields[0].GetProperty("type").GetString(), fields[0].GetProperty("required").GetBoolean(), fields[0].GetProperty("label").GetString()).Should().Be(("text", true, "Order"));
        (fields[1].GetProperty("type").GetString(), fields[1].GetProperty("required").GetBoolean()).Should().Be(("dropdown", false));
        fields[1].GetProperty("options").EnumerateArray().Select(o => o.GetString()).Should().Equal("warm", "plain");
        Has(fields[1], "label").Should().BeFalse();
        (fields[2].GetProperty("type").GetString(), fields[2].GetProperty("required").GetBoolean()).Should().Be(("number", false));
        fields[2].GetProperty("options").GetArrayLength().Should().Be(0);

        // A later version changes the form: the app describes the version that is live, until the later one is.
        await PublishAsync(ada, design, Flow(new { name = "reference", type = "number", required = true }));
        (await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/intake")).Body.GetProperty("input").GetProperty("fields")[0].GetProperty("name").GetString().Should().Be("orderId");
        (await ada.SendAsync(HttpMethod.Put, $"{Acme}/apps/intake/live", new { version = 2 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var later = (await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/intake")).Body.GetProperty("input");
        later.GetProperty("version").GetInt32().Should().Be(2);
        later.GetProperty("fields").EnumerateArray().Select(f => (f.GetProperty("name").GetString(), f.GetProperty("type").GetString())).Should().Equal(("reference", "number"));

        // The list of apps does not read each version's document.
        var (_, apps) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps");
        Has(apps.GetProperty("items").EnumerateArray().Single(a => a.GetProperty("slug").GetString() == "intake"), "input").Should().BeFalse();
    }

    [Fact]
    public async Task An_app_whose_design_declares_no_form_describes_no_input()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        // A flow whose Start node has no form, and an agent, which has no Start node.
        var (ada, _, design) = await DesignAsync(rig, design: "intake", kind: "flow");
        await PublishAsync(ada, design, Flow());
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/apps", new { name = "Intake", kind = "api", design = "intake" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Put, $"{Acme}/apps/intake/live", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        await PublishAsync(ada, $"{Acme}/solutions/support/designs/helper", Agent("Help customers."));
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/apps", new { name = "Desk", kind = "api", design = "helper" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Put, $"{Acme}/apps/desk/live", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (flow, intake) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/intake");
        var (agent, desk) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/apps/desk");

        flow.StatusCode.Should().Be(HttpStatusCode.OK, intake.ToString());
        intake.GetProperty("liveVersion").GetInt32().Should().Be(1);
        Has(intake, "input").Should().BeFalse();
        agent.StatusCode.Should().Be(HttpStatusCode.OK, desk.ToString());
        Has(desk, "input").Should().BeFalse();
    }
}
