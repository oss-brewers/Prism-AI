using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Runtime;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>Agents with knowledge and memory, as published artefacts, and the runtime pack with the context nodes around Prism-Agents' test host.</summary>
internal static class KnowledgeRig
{
    public static readonly WorkspaceId Acme = new("acme");

    /// <summary>A retrieval template's pinned reference, as a context layer's publication gives it.</summary>
    public static readonly string Pinned = "kb-search@sha256:" + new string('b', 64);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An agent plan whose model is the scripted one, with the context entries given.</summary>
    public static PublishedArtefact Agent(string name, params JsonObject[] context)
    {
        var plan = new JsonObject
        {
            ["plan"] = AgentPlan.Schema,
            ["name"] = name,
            ["instructions"] = "Answer from the documents, citing them.",
            ["model"] = new JsonObject { ["target"] = "scripted/chat" },
        };
        if (context.Length > 0)
        {
            plan["context"] = new JsonArray([.. context]);
        }

        var read = AgentPlanReader.Read(Encoding.UTF8.GetBytes(plan.ToJsonString()));
        var bytes = AgentPlanWriter.Write(read);
        return new PublishedArtefact(Acme, new ArtefactRef(ArtefactKind.Agent, read.Name, AgentPlanVersion.Of(Acme, read)))
        {
            Schema = AgentPlan.Schema,
            Content = bytes,
            ContentHash = Canvas.Canonical.Hash(JsonNode.Parse(bytes)),
        };
    }

    /// <summary>A knowledge entry of a plan.</summary>
    public static JsonObject Knowledge(string binding = "main", string mode = "provider", string onFailure = "continue", string? retrieval = null, params string[] datasets) => new()
    {
        ["kind"] = "knowledge",
        ["binding"] = binding,
        ["retrieval"] = retrieval ?? Pinned,
        ["datasets"] = new JsonArray([.. (datasets.Length == 0 ? ["ds_handbook"] : datasets).Select(d => (JsonNode)d)]),
        ["mode"] = mode,
        ["onFailure"] = onFailure,
    };

    /// <summary>A memory entry of a plan.</summary>
    public static JsonObject Memory(string access, string memory = "mem_notes", string binding = "main") => new()
    {
        ["kind"] = "memory",
        ["binding"] = binding,
        ["memory"] = memory,
        ["access"] = access,
    };

    /// <summary>Prism-Agents' test host with the runtime pack, the context nodes and the plane given, over artefacts in memory.</summary>
    public static Task<AgentTestHost> HostAsync(IContextPlane plane, IEnumerable<PublishedArtefact> artefacts, ScriptedResponse[] script, IRunIdentities? identities = null,
        IRunPassages? passages = null, Action<IServiceCollection>? services = null)
    {
        var all = artefacts.ToArray();
        return AgentTestHost.Create()
            .WithTenant(Acme.Value)
            .WithModel("chat", script)
            .WithServices(s =>
            {
                s.AddSingleton(plane);
                s.AddSingleton(passages ?? new InMemoryRunPassages());
                if (identities is not null)
                {
                    s.AddSingleton(identities);
                }

                services?.Invoke(s);
                s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(all)).AddContextNodes());
            })
            .BuildAsync(Ct);
    }

    /// <summary>Runs an agent for a user's question.</summary>
    public static Task<AgentTestRun> AskAsync(AgentTestHost host, PublishedArtefact agent, string question, string? user = "user:ana") =>
        host.RunAsync(new RunRequest
        {
            Agent = agent.Ref.Name,
            AgentVersion = agent.Ref.Version,
            Input = [new ChatMessage(ChatRole.User, question)],
            User = user is null ? null : new RunPrincipal(UserId.Parse(user)),
        }, Ct);

    /// <summary>The texts the scripted model was given, over all its calls.</summary>
    public static IReadOnlyList<string> Seen(AgentTestHost host) =>
        [.. host.Model("chat").Requests.SelectMany(r => r.Messages)
            .Select(m => string.Join("\n", [m.Text ?? string.Empty, .. m.Contents.OfType<FunctionResultContent>().Select(r => r.Result?.ToString() ?? string.Empty)]))];

    /// <summary>A passage of the handbook.</summary>
    public static ContextPassage Passage(string chunk, string text, string dataset = "ds_handbook", string document = "doc_handbook", int page = 3) =>
        new(chunk, text, dataset, document) { DocumentName = "Handbook.pdf", Pages = [page], Score = 0.9, Ref = "ref-" + chunk };

    /// <summary>A fake plane bound to <c>main</c> in acme with the handbook's passages.</summary>
    public static Testing.FakeContextPlane Plane()
    {
        var plane = new Testing.FakeContextPlane { EnforcePermissions = false }.Bind(Acme, "main");
        plane.Passages["ds_handbook"] =
        [
            Passage("c1", "Annual leave is twenty-five days a year, booked through the portal."),
            Passage("c2", "Parental leave is paid for twenty-six weeks.", page: 7),
        ];
        plane.Passages["ds_finance"] = [Passage("c9", "Annual budgets are approved in March by the finance board.", "ds_finance", "doc_budget", 2)];
        return plane;
    }
}

/// <summary>Who each run acts for, as a test sets it.</summary>
internal sealed class FixedIdentities(RunIdentity? identity) : IRunIdentities
{
    public List<RunId> Asked { get; } = [];

    public ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        lock (Asked)
        {
            Asked.Add(run);
        }

        return ValueTask.FromResult(identity);
    }
}

/// <summary>A reader over artefacts held in memory.</summary>
internal sealed class MemoryReader(params PublishedArtefact[] artefacts) : IPublishedArtifactReader
{
    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct) =>
        ValueTask.FromResult(artefacts.FirstOrDefault(a => a.Workspace == workspace && a.Ref == reference));

    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct) =>
        ValueTask.FromResult(artefacts.SingleOrDefault(a => a.Workspace == workspace && a.Ref.Name == pinnedName));

    public ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct) => ValueTask.FromResult<Stream?>(null);
}
