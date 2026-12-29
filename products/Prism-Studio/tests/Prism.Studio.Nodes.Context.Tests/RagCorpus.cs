using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Context;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Nodes.Context.Tests;

[CollectionDefinition(Name)]
public sealed class PrismRagCollection : ICollectionFixture<PrismRagHost>
{
    public const string Name = "prism-rag-runtime";
}

/// <summary>A small corpus in Prism-RAG's own host, made once for the collection by Ana, a builder of acme, through the real context plane: a context
/// layer published with its retrieval template and a dataset shared with the workspace, holding the handbook; and two private datasets, people and
/// money, each with a document, on which Bo and Cy hold a reader's grant each.</summary>
internal sealed class RagCorpus
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static RagCorpus? _made;
    private static PrismRagHost? _for;

    public required PlaneRig Rig { get; init; }

    /// <summary>The layer's retrieval template, as its publication pinned it.</summary>
    public required string Retrieval { get; init; }

    /// <summary>The handbook's dataset, shared with the workspace.</summary>
    public required string Handbook { get; init; }

    /// <summary>The private dataset Bo may read.</summary>
    public required string People { get; init; }

    /// <summary>The private dataset Cy may read.</summary>
    public required string Money { get; init; }

    public static async Task<RagCorpus> ForAsync(PrismRagHost host)
    {
        if (host.Unavailable is { } why)
        {
            Assert.Skip(why);
        }

        await Gate.WaitAsync(KnowledgeRig.Ct);
        try
        {
            if (_made is not null && ReferenceEquals(_for, host))
            {
                return _made;
            }

            _made = await MakeAsync(host);
            _for = host;
            return _made;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<RagCorpus> MakeAsync(PrismRagHost host)
    {
        var rig = PlaneRig.Create(host.Address, host.SharedKey);
        var ana = PlaneRig.Ana;
        var ct = KnowledgeRig.Ct;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var published = await rig.Plane.PublishAsync(ana, "main", new ContextPlan
        {
            Binding = "main",
            Templates =
            [
                new TemplateDocument("retrieval", $"kb{suffix}-s", JsonElement.Parse("""
                    {"template":"prism.rag/1.0","kind":"retrieval","name":"NAME","strategy":"hybrid","settings":{"topN":4,"similarityThreshold":0}}
                    """.Replace("NAME", $"kb{suffix}-s", StringComparison.Ordinal))),
            ],
            Datasets = [new DatasetRequest($"handbook{suffix}")],
        }, ct);
        var handbook = published.Datasets[$"handbook{suffix}"];
        var people = await DatasetAsync(rig, $"people{suffix}", ct);
        var money = await DatasetAsync(rig, $"money{suffix}", ct);
        await UploadAsync(rig, handbook, "Handbook.txt", "Annual leave is twenty-five days a year, booked through the holiday portal. Parental leave is paid for twenty-six weeks.", host, ct);
        await UploadAsync(rig, people, "Reviews.txt", "The quarterly review of every employee takes place in the first week of each quarter.", host, ct);
        await UploadAsync(rig, money, "Expenses.txt", "The expense deadline is the fifth working day of the month after the expense was incurred.", host, ct);
        await GrantAsync(rig, people, "user:bo", ct);
        await GrantAsync(rig, money, "user:cy", ct);
        return new RagCorpus
        {
            Rig = rig,
            Retrieval = published.Templates.Single(t => t.Kind == "retrieval").Reference,
            Handbook = handbook,
            People = people,
            Money = money,
        };
    }

    private static async Task<string> DatasetAsync(PlaneRig rig, string name, CancellationToken ct)
    {
        var made = await SendAsync(rig, HttpMethod.Post, "rag/v1/datasets", new JsonObject { ["name"] = name, ["sharingScope"] = "private" }, ct);
        return made.GetProperty("id").GetString()!;
    }

    private static async Task GrantAsync(PlaneRig rig, string dataset, string subject, CancellationToken ct) =>
        await SendAsync(rig, HttpMethod.Post, $"rag/v1/datasets/{dataset}/grants", new JsonObject { ["principalKind"] = "user", ["principalId"] = subject, ["role"] = "reader" }, ct);

    private static async Task UploadAsync(PlaneRig rig, string dataset, string name, string text, PrismRagHost host, CancellationToken ct)
    {
        var binding = await rig.Transport.ResolveAsync(KnowledgeRig.Acme, "main", ct);
        using var response = await rig.Transport.SendAsync(PlaneRig.Ana, binding, () =>
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            form.Add(file, "files", name);
            return new HttpRequestMessage(HttpMethod.Post, new Uri($"rag/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative)) { Content = form };
        }, ContextCallKind.Write, ct);
        var documents = await ContextTransport.ReadAsync(response, ct);
        var document = documents[0].GetProperty("id").GetString()!;

        // Ingestion is Prism-RAG's own operation: the document is followed until it is indexed.
        for (var attempt = 0; attempt < 240; attempt++)
        {
            var state = await SendAsync(rig, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents/{document}", null, ct);
            switch (state.GetProperty("status").GetString())
            {
                case "succeeded":
                    return;
                case "failed" or "cancelled":
                    throw new InvalidOperationException($"Prism-RAG could not ingest {name}: {state}\n{await host.LogsAsync()}");
            }

            await Task.Delay(500, ct);
        }

        throw new TimeoutException($"Prism-RAG did not ingest {name} in two minutes.\n{await host.LogsAsync()}");
    }

    public static async Task<JsonElement> SendAsync(PlaneRig rig, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var binding = await rig.Transport.ResolveAsync(KnowledgeRig.Acme, "main", ct);
        using var response = await rig.Transport.SendAsync(PlaneRig.Ana, binding, () => new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, method == HttpMethod.Get ? ContextCallKind.Read : ContextCallKind.Write, ct);
        return await ContextTransport.ReadAsync(response, ct);
    }
}
