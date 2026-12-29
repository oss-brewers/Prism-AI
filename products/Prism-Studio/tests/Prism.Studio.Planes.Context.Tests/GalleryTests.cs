using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Prism.Studio.E2E.Tests;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T12.2, the end-to-end tier of design 09, section 5.1 (STU-SOL-2; the release criterion of the requirements, section 12, item 2): each
/// of the six templates of the gallery is created in an empty workspace with a model connection, and Prism-RAG's own host for the four that need a
/// context layer; it publishes without a finding and runs to an answer with a scripted model. The first two run with the context plane off. An
/// assistant's knowledge runs from T10.5 (<see cref="GalleryConditions.AgentKnowledgeRuns"/>); until then its chat is skipped after its publication.
/// The four context cases are skipped when Prism-RAG's images are not on this machine.</summary>
[Collection(PrismRagHostCollection.Name)]
[Trait("Category", "E2E")]
public sealed class GalleryTests(PrismRagHost rag, PostgreSqlFixture postgres)
{
    private const string Main = "main";

    private Task<GalleryHost> ContextHostAsync()
    {
        if (rag.Unavailable is { } why)
        {
            Assert.Skip(why);
        }

        return GalleryHost.StartAsync(postgres, new Dictionary<string, PrismRagHost> { [Main] = rag });
    }

    [Fact]
    public async Task An_agent_with_tools_and_no_knowledge_is_created_published_and_answers_without_prism_rag()
    {
        await using var host = await GalleryHost.StartAsync(postgres);
        (await host.SendAsync(HttpMethod.Get, "catalog/capabilities", null, HttpStatusCode.OK)).GetProperty("context").GetBoolean().Should().BeFalse();

        await host.CreateAndPublishAsync("agent-with-tools", "concierge");
        host.Model.Then(new ScriptedModelServer.Turn("The library opens at nine."), new ScriptedModelServer.Turn("Opening hours"));
        var run = await host.AskAsync("concierge/assistant", "When does the library open?");

        run.GetProperty("status").GetString().Should().Be("completed", run.ToString());
        host.Model.Requests.Should().NotBeEmpty();
        host.Model.Requests.First().ToJsonString().Should().Contain("http_fetch", "the agent is given its tool");
    }

    [Fact]
    public async Task A_team_under_a_supervisor_is_created_published_and_answers_without_prism_rag()
    {
        await using var host = await GalleryHost.StartAsync(postgres);

        var designs = await host.CreateAndPublishAsync("supervised-team", "helpdesk");
        designs.Select(d => d.Slug).Should().Contain(["supervisor", "researcher", "writer", "team"]);
        host.Model.Then(new ScriptedModelServer.Turn("Here is the answer the team put together."), new ScriptedModelServer.Turn("Team answer"));
        var run = await host.AskAsync("helpdesk/team", "Write a short note on our refund policy.");

        run.GetProperty("status").GetString().Should().Be("completed", run.ToString());
    }

    [Fact]
    public async Task A_question_answering_assistant_over_documents_is_created_published_and_answers()
    {
        await using var host = await ContextHostAsync();

        var designs = await host.CreateAndPublishAsync("document-qa", "answers");
        designs.Should().Contain(("documents", "context")).And.Contain(("assistant", "agent"));

        await AskAssistantAsync(host, "answers/assistant");
    }

    [Fact]
    public async Task A_graphrag_research_assistant_is_created_published_and_answers()
    {
        await using var host = await ContextHostAsync();

        var designs = await host.CreateAndPublishAsync("graphrag-research", "research");
        designs.Should().Contain(("research-graph", "context")).And.Contain(("researcher", "agent"));

        await AskAssistantAsync(host, "research/researcher");
    }

    [Fact]
    public async Task A_corrective_rag_assistant_is_created_published_and_answers()
    {
        await using var host = await ContextHostAsync();

        var designs = await host.CreateAndPublishAsync("corrective-rag", "checked");
        designs.Should().Contain(("checked-documents", "context")).And.Contain(("assistant", "agent"));

        await AskAssistantAsync(host, "checked/assistant");
    }

    [Fact]
    public async Task A_document_extraction_context_layer_is_created_published_and_runs_a_document_through_its_stages()
    {
        await using var host = await ContextHostAsync();

        await host.CreateAndPublishAsync("document-extraction", "extracted");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("Contract between Acme Ltd and Globex plc, signed on 3 March 2026. Acme supplies widgets to Globex for two years."));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", "contract.txt");
        var sample = await host.SendAsync(HttpMethod.Post, "solutions/extracted/designs/extraction/draft:sample", form, HttpStatusCode.OK);

        sample.ToString().Should().Contain("fields", "the extraction stage ran on the sample");
    }

    private static async Task AskAssistantAsync(GalleryHost host, string design)
    {
        if (!GalleryConditions.AgentKnowledgeRuns)
        {
            Assert.Skip(GalleryConditions.AgentKnowledgeWaits);
        }

        host.Model.Then(new ScriptedModelServer.Turn("The documents say refunds take five days [1]."), new ScriptedModelServer.Turn("Refunds"));
        var run = await host.AskAsync(design, "How long does a refund take?");
        run.GetProperty("status").GetString().Should().Be("completed", run.ToString());
    }
}
