using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5: knowledge answers as its user may read. Against the plane's fake: two users with different grants get different passages from the
/// same agent; an app's principal, for an embedded visitor or a key, reads only the datasets of its scope, as the run's identity says.</summary>
[Trait("Category", "Runtime")]
public sealed class KnowledgeIdentityTests
{
    [Fact]
    public async Task Two_users_with_different_grants_get_different_passages_from_the_same_agent()
    {
        var plane = KnowledgeRig.Plane();
        plane.Grants["user:bo"] = ["ds_handbook"];
        plane.Grants["user:cy"] = ["ds_finance"];
        var agent = KnowledgeRig.Agent("hr--shared", KnowledgeRig.Knowledge(datasets: ["ds_handbook", "ds_finance"]));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("One."), ScriptedResponse.WithText("Two.")]);

        var bo = await KnowledgeRig.AskAsync(host, agent, "When are annual budgets and annual leave decided?", "user:bo");
        var cy = await KnowledgeRig.AskAsync(host, agent, "When are annual budgets and annual leave decided?", "user:cy");

        bo.Result.Sources.Select(s => s.Dataset).Should().OnlyContain(d => d == "ds_handbook").And.NotBeEmpty();
        cy.Result.Sources.Select(s => s.Dataset).Should().Equal("ds_finance");
        plane.Retrievals.Select(r => r.By.Subject).Should().Equal("user:bo", "user:cy");
    }

    [Fact]
    public async Task An_embedded_visitor_reads_only_the_apps_scope()
    {
        var plane = KnowledgeRig.Plane();
        var app = new Principal(KnowledgeRig.Acme, "app:" + Guid.NewGuid(), PrincipalKind.App).WithPermissions(PermissionMap.ForApp(PermissionMap.Rag));
        var identities = new FixedIdentities(new RunIdentity(app) { Datasets = ["ds_finance"] });
        var agent = KnowledgeRig.Agent("hr--embedded", KnowledgeRig.Knowledge(datasets: ["ds_handbook", "ds_finance"]));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("March.")], identities);

        var run = await KnowledgeRig.AskAsync(host, agent, "When are annual budgets approved, and how much annual leave is there?", user: null);

        run.Status.Should().Be(RunStatus.Completed);
        var (by, request) = plane.Retrievals.Should().ContainSingle().Subject;
        by.Should().Be(app);
        request.Datasets.Should().Equal("ds_finance");
        run.Result.Sources.Select(s => s.Chunk).Should().Equal("c9");
        identities.Asked.Should().ContainSingle().Which.Value.Should().Be(run.Result.Run.Value);
    }

    [Fact]
    public async Task An_app_whose_scope_holds_none_of_the_layers_datasets_retrieves_nothing()
    {
        var plane = KnowledgeRig.Plane();
        var app = new Principal(KnowledgeRig.Acme, "app:" + Guid.NewGuid(), PrincipalKind.App);
        var agent = KnowledgeRig.Agent("hr--outside", KnowledgeRig.Knowledge());
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("I do not know.")], new FixedIdentities(new RunIdentity(app) { Datasets = [] }));

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?", user: null);

        run.Status.Should().Be(RunStatus.Completed);
        plane.Retrievals.Should().BeEmpty();
    }
}

/// <summary>T10.5, against Prism-RAG's own host in containers: two people of acme, readers, each with a grant on a different private dataset of a
/// layer, ask the same agent the same question and are given passages of their own dataset only.</summary>
[Collection(PrismRagCollection.Name)]
[Trait("Category", "Runtime")]
public sealed class KnowledgeIdentityHostTests(PrismRagHost host)
{
    [Fact]
    public async Task Two_users_with_different_grants_get_different_passages_from_prism_rag()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var agent = KnowledgeRig.Agent("hr--granted", KnowledgeRig.Knowledge(retrieval: corpus.Retrieval, datasets: [corpus.People, corpus.Money]));
        await using var agents = await KnowledgeRig.HostAsync(corpus.Rig.Plane, [agent], [ScriptedResponse.WithText("One."), ScriptedResponse.WithText("Two.")]);

        var bo = await KnowledgeRig.AskAsync(agents, agent, "When is the quarterly review and the expense deadline?", "user:bo");
        var cy = await KnowledgeRig.AskAsync(agents, agent, "When is the quarterly review and the expense deadline?", "user:cy");

        bo.Status.Should().Be(RunStatus.Completed);
        bo.Result.Sources.Should().NotBeEmpty(await host.LogsAsync()).And.OnlyContain(s => s.Dataset == corpus.People);
        cy.Result.Sources.Should().NotBeEmpty().And.OnlyContain(s => s.Dataset == corpus.Money);
    }
}
