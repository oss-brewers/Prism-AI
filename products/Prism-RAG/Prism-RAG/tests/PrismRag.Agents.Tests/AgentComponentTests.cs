using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>Saving a draft: whole, with its entity tag, and with the checklist in the answer (FR-AGT-004).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class DraftTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_new_agent_is_a_blank_conversational_canvas__and_an_autosave_with_its_tag_answers_a_new_tag()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, created) = await AgentsHost.AgentAsync(owner, "Autosaved");

        var (status, draft, read) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/draft");
        var (saved, savedTag) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: $$"""{"model":"{{AgentsHost.ChatModel}}"}"""));
        var (_, after, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}");

        status.Should().Be(HttpStatusCode.OK);
        read.Should().Be(created);
        draft.GetProperty("canvas").GetProperty("nodes")[0].GetProperty("config").GetProperty("mode").GetString().Should().Be("conversational");
        savedTag.Should().NotBe(read);
        saved.GetProperty("hash").GetString().Should().NotBe(draft.GetProperty("hash").GetString());
        saved.GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeFalse(saved.ToString());
        after.GetProperty("draftHash").GetString().Should().Be(saved.GetProperty("hash").GetString());
    }

    [Fact]
    public async Task A_save_with_a_stale_tag_answers_412__and_one_without_a_tag_428()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, created) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"prompt":"first"}"""));

        var (stale, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/draft", $$"""{"canvas":{{Canvases.Agent()}}}""", created);
        var (untagged, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/draft", $$"""{"canvas":{{Canvases.Agent()}}}""");

        stale.Should().Be(HttpStatusCode.PreconditionFailed, body.ToString());
        untagged.Should().Be(HttpStatusCode.PreconditionRequired);
    }

    [Theory]
    [InlineData("""{"schemaVersion":"1.0","kind":"pipeline","nodes":[]}""")]
    [InlineData("""{"schemaVersion":"9.0","kind":"agent","nodes":[]}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent","nodes":"none"}""")]
    public async Task A_canvas_the_platform_cannot_read_is_refused(string canvas)
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, etag) = await AgentsHost.AgentAsync(owner);

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/draft", $$"""{"canvas":{{canvas}}}""", etag);

        status.Should().Be(HttpStatusCode.BadRequest, body.ToString());
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.DraftInvalid);
    }

    [Fact]
    public async Task A_draft_with_warnings__or_with_errors__is_saved__and_the_checklist_says_which()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);

        var (warned, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(mode: "task", variables: """{"conversation":[{"key":"topic"}]}"""));
        var (failed, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"model":"missing@main@scripted","tools":["no.such.tool"]}"""));
        var (_, validated, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:validate");
        var (_, read, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}");

        warned.GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeFalse(warned.ToString());
        warned.GetProperty("checklist").GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("severity").GetString() == "warning" && item.GetProperty("code").GetString() == CanvasIssueCodes.BeginMode);
        failed.GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeTrue();
        Codes(validated).Should().Contain([CanvasIssueCodes.ModelMissing, CanvasIssueCodes.ToolMissing]);
        read.GetProperty("draftHash").GetString().Should().Be(failed.GetProperty("hash").GetString());
    }

    [Fact]
    public async Task A_dataset_the_caller_cannot_read_is_an_error_of_the_checklist()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var (hidden, _) = await AgentsHost.DatasetAsync(owner, sharing: "private");
        var (shared, _) = await AgentsHost.DatasetAsync(owner);
        var (agent, _) = await AgentsHost.AgentAsync(editor);

        var (draft, _) = await AgentsHost.SaveDraftAsync(editor, agent, Canvases.Agent(config: $$"""{"datasets":["{{hidden}}","{{shared}}"]}"""));

        var missing = draft.GetProperty("checklist").GetProperty("items").EnumerateArray().Where(item => item.GetProperty("code").GetString() == CanvasIssueCodes.DatasetMissing).ToList();
        missing.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain(hidden);
    }

    internal static IEnumerable<string?> Codes(JsonElement checklist) => checklist.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("code").GetString());
}

/// <summary>Publishing, and the versions it makes (FR-AGT-004).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class PublishTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task Publish_creates_the_next_version_with_its_notes__and_the_agent_points_at_it()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        var (draft, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: $$"""{"model":"{{AgentsHost.ChatModel}}"}"""));

        var (status, first, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { notes = "First release" });
        var (_, second, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        var (_, read, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}");
        var (_, versions, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/versions");
        var (_, one, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/versions/1");

        status.Should().Be(HttpStatusCode.Created, first.ToString());
        first.GetProperty("number").GetInt32().Should().Be(1);
        first.GetProperty("notes").GetString().Should().Be("First release");
        first.GetProperty("definitionHash").GetString().Should().Be(draft.GetProperty("hash").GetString());
        second.GetProperty("number").GetInt32().Should().Be(2);
        read.GetProperty("publishedVersion").GetInt32().Should().Be(2);
        versions.EnumerateArray().Select(version => (version.GetProperty("number").GetInt32(), version.GetProperty("isPublished").GetBoolean())).Should().Equal((2, true), (1, false));
        one.GetProperty("canvas").GetProperty("nodes").GetArrayLength().Should().Be(2);
        one.GetProperty("notes").GetString().Should().Be("First release");
    }

    [Fact]
    public async Task A_draft_whose_checklist_has_errors_is_not_published()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"model":"missing@main@scripted"}"""));

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        var (_, versions, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/versions");

        status.Should().Be(HttpStatusCode.UnprocessableEntity, body.ToString());
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.ChecklistErrors);
        versions.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_run_of_the_published_version_reads_that_version_while_the_draft_changes__and_a_test_run_the_draft()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"prompt":"published"}"""));
        var (_, version, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        var (draft, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"prompt":"being edited"}"""));
        var source = fixture.Host.App.Services.GetServices<IRunDefinitionSource>().Single(candidate => candidate.Kind == RunKind.Agent);
        var workspace = WorkspaceId.Parse(fixture.Team);

        var published = await source.FindAsync(new WorkflowRef(agent, version.GetProperty("definitionHash").GetString()!, RunKind.Agent), workspace, TestContext.Current.CancellationToken);
        var tested = await source.FindAsync(new WorkflowRef(agent, draft.GetProperty("hash").GetString()!, RunKind.Agent), workspace, TestContext.Current.CancellationToken);
        var unknown = await source.FindAsync(new WorkflowRef(agent, new string('0', 64), RunKind.Agent), workspace, TestContext.Current.CancellationToken);

        Prompt(published).Should().Be("published");
        Prompt(tested).Should().Be("being edited");
        unknown.Should().BeNull();
    }

    [Fact]
    public async Task Versions_are_renamed__restored_into_the_draft__and_deleted__but_not_the_published_one()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"prompt":"one"}"""));
        var (_, first, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"prompt":"two"}"""));
        await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });

        var (renamed, named, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}/versions/1", new { name = "Launch" });
        var (restored, draft, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/versions/1:restore");
        var (published, refusal, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/versions/2");
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/versions/1");
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/versions/1");

        renamed.Should().Be(HttpStatusCode.OK);
        named.GetProperty("name").GetString().Should().Be("Launch");
        restored.Should().Be(HttpStatusCode.OK, draft.ToString());
        draft.GetProperty("hash").GetString().Should().Be(first.GetProperty("definitionHash").GetString());
        published.Should().Be(HttpStatusCode.Conflict);
        refusal.GetProperty("code").GetString().Should().Be(AgentsErrors.VersionPublished);
        deleted.Should().Be(HttpStatusCode.NoContent);
        missing.Should().Be(HttpStatusCode.NotFound);
    }

    private static string? Prompt(CanvasDocument? document) =>
        document?.Nodes.Single(node => node.Type == StubAgentNodeFactory.TypeId).Config.GetProperty("prompt").GetString();
}

/// <summary>Creating, listing, tagging and deleting agents, from blank or from a template (FR-AGT-002, 006).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class AgentCommandsTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task An_agent_created_from_a_template_takes_its_canvas__and_an_unknown_template_answers_404()
    {
        using var owner = await fixture.OwnerAsync();

        var (_, templates, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/agents/templates");
        var (status, created, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "From a template", template = "knowledge-qa" });
        var (_, draft, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{created.GetProperty("id").GetString()}/draft");
        var (unknown, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "Nothing", template = "no-such-template" });

        templates.EnumerateArray().Select(template => template.GetProperty("slug").GetString()).Should().Contain("knowledge-qa");
        status.Should().Be(HttpStatusCode.Created, created.ToString());
        draft.GetProperty("canvas").GetProperty("nodes").EnumerateArray().Select(node => node.GetProperty("id").GetString()).Should().Contain("retrieval");
        unknown.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.TemplateNotFound);
    }

    [Fact]
    public async Task The_list_is_filtered_by_tag_and_by_name__and_a_deleted_agent_is_gone()
    {
        using var owner = await fixture.OwnerAsync();
        var marker = IdFactory.System.NewGuid().ToString("N")[^8..];
        var (support, _) = await AgentsHost.AgentAsync(owner, $"Support {marker}", tags: [$"support-{marker}", "faq"]);
        var (sales, _) = await AgentsHost.AgentAsync(owner, $"Sales {marker}", tags: [$"sales-{marker}"]);
        var (gone, _) = await AgentsHost.AgentAsync(owner, $"Gone {marker}", tags: [$"support-{marker}"]);
        (await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{gone}")).Status.Should().Be(HttpStatusCode.NoContent);
        var (tagged, retagged, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{sales}/tags", new { tags = new[] { $"sales-{marker}", "faq" } });

        var (_, byTag, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents?tag=support-{marker}");
        var (_, byTags, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents?tag=faq&search={marker}");
        var (_, byName, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents?search=sales%20{marker}");
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{gone}");

        tagged.Should().Be(HttpStatusCode.OK);
        retagged.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).Should().Equal($"sales-{marker}", "faq");
        Ids(byTag).Should().Equal(support);
        Ids(byTags).Should().BeEquivalentTo([support, sales]);
        Ids(byName).Should().Equal(sales);
        deleted.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_change_with_a_stale_tag_answers_412()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, etag) = await AgentsHost.AgentAsync(owner);

        var (status, renamed, newTag) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}", new { name = "Renamed", description = "Helps" }, etag);
        var (stale, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/agents/{agent}", new { name = "Again" }, etag);

        status.Should().Be(HttpStatusCode.OK, renamed.ToString());
        renamed.GetProperty("name").GetString().Should().Be("Renamed");
        newTag.Should().NotBe(etag);
        stale.Should().Be(HttpStatusCode.PreconditionFailed);
    }

    private static IEnumerable<string?> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString());
}

/// <summary>Who may see, change, share and delete an agent (FR-AGT-007, FR-ID-020).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class SharingTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_workspace_agent_is_read_by_a_viewer__who_cannot_change_it()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var (shared, etag) = await AgentsHost.AgentAsync(owner, sharing: "workspace");
        var (hidden, _) = await AgentsHost.AgentAsync(owner);

        var (read, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{shared}");
        var (draft, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{shared}/draft");
        var (_, list, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/agents?limit=200");
        var (change, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Patch, $"api/v1/agents/{shared}", new { name = "Mine now" }, etag);
        var (secret, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{hidden}");

        read.Should().Be(HttpStatusCode.OK);
        draft.Should().Be(HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(shared).And.NotContain(hidden);
        change.Should().Be(HttpStatusCode.Forbidden);
        secret.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_editor_edits_a_shared_agent__but_neither_deletes_it_nor_changes_its_scope()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var (shared, etag) = await AgentsHost.AgentAsync(owner, sharing: "workspace");

        var (edited, body, newTag) = await AgentsHost.SendAsync(editor, HttpMethod.Patch, $"api/v1/agents/{shared}", new { description = "Edited by an editor" }, etag);
        var (rescoped, _, _) = await AgentsHost.SendAsync(editor, HttpMethod.Patch, $"api/v1/agents/{shared}", new { sharingScope = "private" }, newTag);
        var (deleted, _, _) = await AgentsHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/agents/{shared}");
        var (_, read, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{shared}");

        edited.Should().Be(HttpStatusCode.OK, body.ToString());
        rescoped.Should().Be(HttpStatusCode.Forbidden);
        deleted.Should().Be(HttpStatusCode.Forbidden);
        read.GetProperty("sharingScope").GetString().Should().Be("workspace");
        read.GetProperty("description").GetString().Should().Be("Edited by an editor");
    }

    [Fact]
    public async Task A_viewer_cannot_create_an_agent()
    {
        using var viewer = await fixture.MemberAsync("viewer");

        var (status, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Post, "api/v1/agents", new { name = "Not allowed" });

        status.Should().Be(HttpStatusCode.Forbidden);
    }
}

/// <summary>Export and import as versioned JSON (FR-AGT-005).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class ImportExportTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task An_export_names_its_datasets__and_its_import_has_the_same_definition_hash()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, name) = await AgentsHost.DatasetAsync(owner);
        var (agent, _) = await AgentsHost.AgentAsync(owner, "Exported", tags: ["support"]);
        var (draft, _) = await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: $$"""{"model":"{{AgentsHost.ChatModel}}","datasets":["{{dataset}}"],"tools":["{{StubToolProvider.ToolName}}"]}"""));

        var (status, export, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}:export");
        var (imported, response, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents:import", export.GetRawText());
        var importedId = response.GetProperty("agent").GetProperty("id").GetString();
        var (_, importedDraft, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{importedId}/draft");

        status.Should().Be(HttpStatusCode.OK, export.ToString());
        export.GetProperty("format").GetString().Should().Be(AgentExport.CurrentFormat);
        export.GetProperty("resources").GetProperty("datasets").EnumerateArray().Select(item => item.GetString()).Should().Equal(name);
        export.GetProperty("resources").GetProperty("models").EnumerateArray().Select(item => item.GetString()).Should().Equal(AgentsHost.ChatModel);
        export.GetProperty("resources").GetProperty("tools").EnumerateArray().Select(item => item.GetString()).Should().Equal(StubToolProvider.ToolName);
        export.GetProperty("canvas").GetRawText().Should().Contain(name).And.NotContain(dataset);
        imported.Should().Be(HttpStatusCode.Created, response.ToString());
        response.GetProperty("missing").GetArrayLength().Should().Be(0);
        response.GetProperty("agent").GetProperty("sharingScope").GetString().Should().Be("private");
        response.GetProperty("agent").GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).Should().Equal("support");
        importedDraft.GetProperty("hash").GetString().Should().Be(draft.GetProperty("hash").GetString());
    }

    [Fact]
    public async Task What_the_workspace_lacks_is_reported__not_refused__and_the_checklist_names_it()
    {
        using var owner = await fixture.OwnerAsync();
        var export = $$"""
            {"format":"{{AgentExport.CurrentFormat}}","name":"From elsewhere","tags":[],
             "canvas":{{Canvases.Agent(config: """{"model":"elsewhere@main@scripted","datasets":["A dataset of theirs"],"tools":["their.tool"]}""")}},
             "resources":{"models":[],"datasets":[],"tools":[],"credentials":[]} }
            """;

        var (status, response, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents:import", export);
        var (_, checklist, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{response.GetProperty("agent").GetProperty("id").GetString()}:validate");

        status.Should().Be(HttpStatusCode.Created, response.ToString());
        response.GetProperty("missing").EnumerateArray().Select(item => $"{item.GetProperty("kind").GetString()}:{item.GetProperty("name").GetString()}")
            .Should().BeEquivalentTo("model:elsewhere@main@scripted", "dataset:A dataset of theirs", "tool:their.tool");
        DraftTests.Codes(checklist).Should().Contain([CanvasIssueCodes.ModelMissing, CanvasIssueCodes.DatasetMissing, CanvasIssueCodes.ToolMissing]);
    }

    [Fact]
    public async Task An_export_names_the_credentials_it_needs_and_holds_no_secret_value()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        await AgentsHost.SaveDraftAsync(owner, agent, Canvases.Agent(config: """{"credential":"search-key"}""", variables: """{"environment":[{"key":"API_KEY","secret":true},{"key":"REGION"}]}"""));

        var (_, export, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}:export");

        export.GetProperty("resources").GetProperty("credentials").EnumerateArray().Select(item => item.GetString()).Should().Equal("API_KEY", "search-key");
        export.GetProperty("canvas").GetProperty("variables").GetProperty("environment").EnumerateArray()
            .Should().AllSatisfy(variable => variable.EnumerateObject().Select(property => property.Name).Should().BeSubsetOf(["key", "secret"]));
    }

    [Theory]
    [InlineData("prismrag.agent/0", "1.0")]
    [InlineData(AgentExport.CurrentFormat, "9.9")]
    public async Task An_export_of_another_format_or_a_canvas_version_this_release_cannot_upgrade_is_refused(string format, string schemaVersion)
    {
        using var owner = await fixture.OwnerAsync();
        var export = $$"""{"format":"{{format}}","name":"Old","tags":[],"canvas":{"schemaVersion":"{{schemaVersion}}","kind":"agent","nodes":[]},"resources":{"models":[],"datasets":[],"tools":[],"credentials":[]} }""";

        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/agents:import", export);

        status.Should().Be(HttpStatusCode.BadRequest, body.ToString());
        body.GetProperty("code").GetString().Should().Be(AgentsErrors.ImportInvalid);
    }
}

/// <summary>The catalogues the canvas draws from (FR-AGT-002, FR-TOOL-001).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class CatalogTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task The_node_catalogue_lists_the_installed_node_types_with_their_schemas__by_kind()
    {
        using var viewer = await fixture.MemberAsync("viewer");

        var (status, all, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/catalog/nodes");
        var (_, agent, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/catalog/nodes?kind=agent");
        var (wrong, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/catalog/nodes?kind=other");

        status.Should().Be(HttpStatusCode.OK);
        var stub = all.EnumerateArray().Single(item => item.GetProperty("typeId").GetString() == StubAgentNodeFactory.TypeId);
        stub.GetProperty("category").GetString().Should().Be("agent");
        stub.GetProperty("configSchema").GetProperty("properties").GetProperty("model").GetProperty("x-prismrag-resource").GetString().Should().Be("model");
        stub.GetProperty("outputValues")[0].GetProperty("name").GetString().Should().Be("content");
        stub.GetProperty("inputs")[0].GetProperty("name").GetString().Should().Be("in");
        stub.GetProperty("inputs")[0].GetProperty("allowsMultiple").GetBoolean().Should().BeTrue("the canvas checks a second edge into an input against it");
        stub.GetProperty("configuredOutputs").GetString().Should().Be("routes");
        stub.GetProperty("configuredValues").GetString().Should().Be("extras");
        all.EnumerateArray().Select(item => item.GetProperty("typeId").GetString()).Should().Contain(["begin", "parser"]);
        agent.EnumerateArray().Select(item => item.GetProperty("typeId").GetString()).Should().Contain(["begin", StubAgentNodeFactory.TypeId]).And.NotContain("parser");
        wrong.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_tool_catalogue_lists_the_tools_of_the_enabled_plugins_with_their_schemas()
    {
        using var viewer = await fixture.MemberAsync("viewer");

        var (status, tools, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/catalog/tools");

        status.Should().Be(HttpStatusCode.OK);
        var stub = tools.EnumerateArray().Single(item => item.GetProperty("name").GetString() == StubToolProvider.ToolName);
        stub.GetProperty("parameterSchema").GetProperty("properties").GetProperty("query").GetProperty("type").GetString().Should().Be("string");
        stub.GetProperty("credentialKinds").EnumerateArray().Select(kind => kind.GetString()).Should().Equal("api-key");
    }
}
