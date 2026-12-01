using System.Net;
using System.Text.Json;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>What the routes refuse, and the paths of the lists and catalogues the other tests leave out.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class AgentValidationTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_create_with_an_unknown_scope_or_no_name__an_update_with_either__and_too_many_tags__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, etag) = await AgentsHost.AgentAsync(owner);

        var (badScope, scopeBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "Scoped", sharingScope = "public" });
        var (noName, nameBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = " " });
        var (updateScope, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}", new { sharingScope = "public" }, etag);
        var (updateName, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}", new { name = new string('n', 200) }, etag);
        var (tags, tagsBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/tags", new { tags = Enumerable.Range(0, 21).Select(index => $"t{index}") });

        badScope.Should().Be(HttpStatusCode.BadRequest, scopeBody.ToString());
        noName.Should().Be(HttpStatusCode.BadRequest);
        nameBody.GetProperty("code").GetString().Should().Be(AgentsErrors.AgentInvalid);
        updateScope.Should().Be(HttpStatusCode.BadRequest);
        updateName.Should().Be(HttpStatusCode.BadRequest);
        tags.Should().Be(HttpStatusCode.BadRequest);
        tagsBody.GetProperty("code").GetString().Should().Be(AgentsErrors.AgentInvalid);
    }

    [Fact]
    public async Task The_owner_shares_an_agent__and_a_version_name_too_long_is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent());
        await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        var (_, _, current) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}");

        var (shared, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}", new { sharingScope = "workspace" }, current);
        var (renamed, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/versions/1", new { name = new string('v', 200) });

        shared.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("sharingScope").GetString().Should().Be("workspace");
        renamed.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_list_pages_with_a_cursor_and_counts_when_asked()
    {
        using var owner = await fixture.OwnerAsync();
        var marker = IdFactory.System.NewGuid().ToString("N")[^8..];
        for (var index = 0; index < 3; index++)
        {
            await AgentsHost.AgentAsync(owner, $"Paged {marker} {index}");
        }

        var (_, first, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents?search={marker}&limit=2&includeTotal=true");
        var cursor = first.GetProperty("nextCursor").GetString();
        var (_, second, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents?search={marker}&limit=2&cursor={cursor}");

        first.GetProperty("items").GetArrayLength().Should().Be(2);
        first.GetProperty("total").GetInt64().Should().Be(3);
        cursor.Should().NotBeNullOrEmpty();
        second.GetProperty("items").GetArrayLength().Should().Be(1);
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Templates_are_filtered_by_category__and_another_locale_falls_back_to_english()
    {
        using var owner = await fixture.OwnerAsync();

        var (_, qa, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/agents/templates?category=qa&locale=fr");
        var (_, none, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/agents/templates?category=no-such-category");
        var (_, pipeline, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/catalog/nodes?kind=pipeline");

        qa.EnumerateArray().Select(template => (template.GetProperty("slug").GetString(), template.GetProperty("locale").GetString())).Should().Contain(("knowledge-qa", "en"));
        none.GetArrayLength().Should().Be(0);
        pipeline.EnumerateArray().Select(item => item.GetProperty("typeId").GetString()).Should().Contain("parser").And.NotContain(StubAgentNodeFactory.TypeId);
        var loop = (await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/catalog/nodes")).Body.EnumerateArray().Single(item => item.GetProperty("typeId").GetString() == StubLoopFactory.TypeId);
        loop.GetProperty("bodyScope").GetString().Should().Be("loop");
        loop.GetProperty("bodyValues")[0].GetProperty("name").GetString().Should().Be("index");
    }

    [Fact]
    public async Task A_model_that_is_not_a_reference__is_an_error_of_the_checklist()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);

        var (draft, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"model":"not a reference"}"""));

        var item = draft.GetProperty("checklist").GetProperty("items").EnumerateArray().Single(found => found.GetProperty("code").GetString() == CanvasIssueCodes.ModelMissing);
        item.GetProperty("message").GetString().Should().Contain("model@instance@provider");
        item.GetProperty("nodeId").GetString().Should().Be("answer");
    }

    [Fact]
    public async Task An_export_keeps_a_dataset_named_by_something_other_than_an_id__and_an_import_without_a_name_is_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"datasets":["Named, not an id"]}"""));

        var (_, export, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}:export");
        var unnamed = export.GetRawText().Replace($"\"name\":\"{export.GetProperty("name").GetString()}\"", "\"name\":\"\"", StringComparison.Ordinal);
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents:import", unnamed);

        export.GetProperty("resources").GetProperty("datasets").EnumerateArray().Select(item => item.GetString()).Should().Equal("Named, not an id");
        status.Should().Be(HttpStatusCode.BadRequest, body.ToString());
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.AgentInvalid);
    }
}
