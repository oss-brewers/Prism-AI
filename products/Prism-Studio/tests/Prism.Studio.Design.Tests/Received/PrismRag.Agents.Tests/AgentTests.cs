using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>Canvases the tests build.</summary>
internal static class Canvases
{
    /// <summary>Begin in a mode, then the stub agent node with the configuration given.</summary>
    public static string Agent(string mode = "conversational", string config = "{}", string variables = "{}") => $$"""
        {"schemaVersion":"1.0","kind":"agent","variables":{{variables}},
         "nodes":[{"id":"begin","type":"begin","config":{"mode":"{{mode}}"} },{"id":"answer","type":"{{StubAgentNodeFactory.TypeId}}","config":{{config}} }],
         "edges":[{"from":"begin","to":"answer"}]}
        """;

    public static AgentDraft Draft(string json) => AgentCanvas.Draft(AgentCanvas.Read(json).Value);
}

/// <summary>The agent and its versions (FR-AGT-004, 006), and the helpers that read its canvas.</summary>
[Trait("Category", "Unit")]
public sealed class AgentTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId _owner = UserId.New();

    private static Agent NewAgent(string? canvas = null, IReadOnlyList<string>? tags = null) =>
        Agent.Create(AgentId.New(), WorkspaceId.New(), _owner, "  Support  ", "Answers", SharingScope.Private, tags, Canvases.Draft(canvas ?? Canvases.Agent()), _now).Value;

    [Fact]
    public void A_new_agent__has_its_trimmed_name__no_published_version__and_the_kind_of_its_Begin()
    {
        var agent = NewAgent(Canvases.Agent(mode: "task"));

        agent.Name.Should().Be("Support");
        agent.PublishedVersion.Should().BeNull();
        agent.NextVersion.Should().Be(1);
        agent.Kind.Should().Be(AgentKinds.Task);
        agent.DraftHash.Should().HaveLength(64);
    }

    [Fact]
    public void Publish_is_refused_while_the_checklist_has_errors()
    {
        var agent = NewAgent();

        var published = agent.Publish(IdFactory.System.NewGuid(), checklistHasErrors: true, null, _owner, _now);

        published.IsFailure.Should().BeTrue();
        published.Error.Code.Should().Be(AgentsErrors.ChecklistErrors);
        agent.PublishedVersion.Should().BeNull();
    }

    [Fact]
    public void Version_numbers_increase__and_the_agent_points_at_the_last_one_published()
    {
        var agent = NewAgent();

        var first = agent.Publish(IdFactory.System.NewGuid(), false, "  First  ", _owner, _now).Value;
        agent.SaveDraft(Canvases.Draft(Canvases.Agent(config: """{"prompt":"changed"}""")), _now);
        var second = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;

        first.Number.Should().Be(1);
        first.Notes.Should().Be("First");
        second.Number.Should().Be(2);
        second.DefinitionHash.Should().NotBe(first.DefinitionHash);
        agent.PublishedVersion.Should().Be(2);
        agent.NextVersion.Should().Be(3);
    }

    [Fact]
    public void A_published_version_does_not_change_when_the_draft_does()
    {
        var agent = NewAgent();
        var version = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;
        var definition = version.Definition;

        agent.SaveDraft(Canvases.Draft(Canvases.Agent(config: """{"prompt":"later"}""")), _now);

        version.Definition.Should().Be(definition);
        version.DefinitionHash.Should().NotBe(agent.DraftHash);
    }

    [Fact]
    public void Restore_copies_the_version_into_the_draft()
    {
        var agent = NewAgent();
        var version = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;
        agent.SaveDraft(Canvases.Draft(Canvases.Agent(mode: "webhook")), _now);

        agent.Restore(version, AgentCanvas.Draft(CanvasSerializer.Deserialize(version.Definition)), _now);

        agent.DraftHash.Should().Be(version.DefinitionHash);
        agent.Draft.Should().Be(version.Definition);
        agent.Kind.Should().Be(AgentKinds.Conversational);
    }

    [Fact]
    public void A_version_of_another_agent_cannot_be_restored()
    {
        var version = NewAgent().Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;

        var restore = () => NewAgent().Restore(version, Canvases.Draft(Canvases.Agent()), _now);

        restore.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void The_published_version_cannot_be_deleted__an_earlier_one_can()
    {
        var agent = NewAgent();
        var first = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;
        var second = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;

        agent.CanDelete(second).Error.Code.Should().Be(AgentsErrors.VersionPublished);
        agent.CanDelete(first).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Tags_are_trimmed_and_kept_once__and_too_many_are_refused()
    {
        var agent = NewAgent(tags: [" support ", "Support", "", "faq"]);

        agent.Tags.Should().Equal("support", "faq");
        agent.SetTags([.. Enumerable.Range(0, Agent.MaximumTags + 1).Select(index => $"t{index}")], _now).Error.Code.Should().Be(AgentsErrors.AgentInvalid);
        agent.Tags.Should().Equal("support", "faq");
    }

    [Fact]
    public void A_name_that_is_empty_or_too_long__and_notes_or_a_version_name_too_long__are_refused()
    {
        Agent.Create(AgentId.New(), WorkspaceId.New(), _owner, " ", null, SharingScope.Private, null, Canvases.Draft(Canvases.Agent()), _now).Error.Code.Should().Be(AgentsErrors.AgentInvalid);
        var agent = NewAgent();
        agent.Update(new string('n', Agent.MaximumNameLength + 1), null, null, _now).IsFailure.Should().BeTrue();
        agent.Name.Should().Be("Support");
        agent.Publish(IdFactory.System.NewGuid(), false, new string('n', AgentVersion.MaximumNotesLength + 1), _owner, _now).IsFailure.Should().BeTrue();
        var version = agent.Publish(IdFactory.System.NewGuid(), false, null, _owner, _now).Value;
        version.Rename(new string('n', AgentVersion.MaximumNameLength + 1)).IsFailure.Should().BeTrue();
        version.Rename("  Launch  ").IsSuccess.Should().BeTrue();
        version.Name.Should().Be("Launch");
        version.Rename("").IsSuccess.Should().BeTrue();
        version.Name.Should().BeNull();
    }

    [Fact]
    public void Update_changes_what_is_given__empty_text_removes_the_description__and_delete_is_kept_once()
    {
        var agent = NewAgent();

        agent.Update(null, "", SharingScope.Workspace, _now.AddMinutes(1)).IsSuccess.Should().BeTrue();
        agent.Delete(_now.AddMinutes(2));
        agent.Delete(_now.AddMinutes(3));

        agent.Name.Should().Be("Support");
        agent.Description.Should().BeNull();
        agent.SharingScope.Should().Be(SharingScope.Workspace);
        agent.DeletedAt.Should().Be(_now.AddMinutes(2));
    }

    [Theory]
    [InlineData("""{"schemaVersion":"1.0","kind":"pipeline","nodes":[]}""")]
    [InlineData("""{"kind":"agent","nodes":[]}""")]
    [InlineData("""{"schemaVersion":"1.0","kind":"agent","nodes":[],"unknown":1}""")]
    [InlineData("[]")]
    public void A_canvas_that_is_not_an_agent_canvas_of_a_known_version_is_refused(string json)
    {
        AgentCanvas.Read(json).Error.Code.Should().Be(AgentsErrors.DraftInvalid);
    }

    [Fact]
    public void The_blank_canvas_is_a_conversational_agent()
    {
        AgentCanvas.KindOf(AgentCanvas.Read(AgentCanvas.Blank).Value).Should().Be(AgentKinds.Conversational);
    }

    [Fact]
    public void Every_shipped_template_is_an_agent_canvas__with_a_unique_slug_per_locale()
    {
        var templates = AgentTemplates.Load();

        templates.Should().NotBeEmpty();
        templates.Select(template => (template.Slug, template.Locale)).Should().OnlyHaveUniqueItems();
        templates.Should().AllSatisfy(template =>
        {
            template.Title.Should().NotBeNullOrWhiteSpace();
            template.Category.Should().NotBeNullOrWhiteSpace();
            template.Locale.Should().NotBeNullOrWhiteSpace();
            CanvasSerializer.Deserialize(template.Definition).Kind.Should().Be(CanvasKind.Agent);
        });
    }

    [Fact]
    public void Resources_deep_in_a_schema__in_a_containers_body__and_of_unknown_types__are_found_and_mapped_where_they_are()
    {
        var catalog = new NodeCatalog([new StubBeginFactory(), new StubAgentNodeFactory(), new StubNestedFactory()]);
        var document = AgentCanvas.Read("""
            {"schemaVersion":"1.0","kind":"agent","nodes":[
              {"id":"begin","type":"begin","config":{"mode":"conversational"}},
              {"id":"deep","type":"test.nested","config":{"fallback":{"model":"m@a@p","extra":1},"routes":[{"dataset":"a","label":"a"},{"dataset":5},{"label":"none"}],"anything":{"dataset":"not marked"},"plain":"p","tools":["t",7],"unknown":"u"}},
              {"id":"odd","type":"test.agent","config":{"model":5,"datasets":"a"}},
              {"id":"other","type":"no.such.type","config":{"model":"x@y@z"}},
              {"id":"outer","type":"test.agent","config":{},"body":{"nodes":[{"id":"inner","type":"test.agent","config":{"datasets":["a"]}}],"edges":[]}}
            ],"edges":[]}
            """).Value;

        var found = CanvasResources.Find(document, catalog);
        var mapped = CanvasResources.Map(document, catalog, CanvasResources.Dataset, value => value == "a" ? "A" : null);
        var tools = CanvasResources.Map(document, catalog, CanvasResources.Tool, value => value.ToUpperInvariant());

        found.Select(reference => $"{reference.NodeId}/{reference.Kind}:{reference.Value}").Should().BeEquivalentTo(
            "deep/model:m@a@p", "deep/dataset:a", "deep/tool:t", "odd/dataset:a", "inner/dataset:a");
        CanvasResources.Find(mapped, catalog).Where(reference => reference.Kind == CanvasResources.Dataset).Select(reference => reference.Value).Should().Equal("A", "A", "A");
        CanvasResources.Find(mapped, catalog).Single(reference => reference.Kind == CanvasResources.Model).Value.Should().Be("m@a@p");
        var deep = tools.Nodes.Single(node => node.Id == "deep").Config;
        deep.GetProperty("tools")[0].GetString().Should().Be("T");
        deep.GetProperty("tools")[1].GetInt32().Should().Be(7);
        deep.GetProperty("routes")[1].GetProperty("dataset").GetInt32().Should().Be(5);
        deep.GetProperty("anything").GetProperty("dataset").GetString().Should().Be("not marked");
        tools.Nodes.Single(node => node.Id == "other").Config.GetProperty("model").GetString().Should().Be("x@y@z");
    }

    [Fact]
    public void The_resources_of_a_canvas_are_found_through_the_schemas__and_one_kind_is_mapped()
    {
        var catalog = new NodeCatalog([new StubBeginFactory(), new StubAgentNodeFactory()]);
        var document = AgentCanvas.Read(Canvases.Agent(
            config: """{"model":"m@main@p","datasets":["a","b"],"tools":["t"],"credential":"c","prompt":"not a resource"}""",
            variables: """{"environment":[{"key":"API_KEY","secret":true},{"key":"REGION"}]}""")).Value;

        var found = CanvasResources.Find(document, catalog);
        var mapped = CanvasResources.Find(CanvasResources.Map(document, catalog, CanvasResources.Dataset, value => value == "a" ? "A" : null), catalog);

        found.Select(reference => $"{reference.Kind}:{reference.Value}").Should().BeEquivalentTo("model:m@main@p", "dataset:a", "dataset:b", "tool:t", "credential:c", "credential:API_KEY");
        mapped.Where(reference => reference.Kind == CanvasResources.Dataset).Select(reference => reference.Value).Should().Equal("A", "b");
        mapped.Single(reference => reference.Kind == CanvasResources.Model).Value.Should().Be("m@main@p");
    }
}
