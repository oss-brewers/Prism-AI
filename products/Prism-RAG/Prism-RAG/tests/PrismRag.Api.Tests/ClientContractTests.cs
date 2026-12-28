using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Api.Tests.Mcp;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Api.Tests;

/// <summary>
/// The .NET client, generated from the published description, against a host (C6.6): it calls a route of each route
/// group under <c>/rag/v1</c> and reads the answer, or the problem, the host gives. The external retrieval API is not in
/// the description, so the client has no call for it. The TypeScript client's own tests call it through a stub; the
/// Python client is built from the same description by <c>./build.ps1 python-client</c>.
/// </summary>
[Trait("Category", "Component")]
public sealed class ClientContractTests(McpHost host) : IClassFixture<McpHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_client__calls_a_route_of_each_group__and_reads_what_the_host_answers()
    {
        using var client = await host.OwnerAsync(host.First.Workspace);
        var v1 = client.V1;
        var dataset = host.First.Dataset;
        var datasets = new UntypedArray([new UntypedString(dataset)]);
        var calls = new Dictionary<string, Func<Task>>(StringComparer.Ordinal)
        {
            ["Knowledge"] = () => v1.Datasets.GetAsync(cancellationToken: Cancellation),
            ["Ingestion"] = () => v1.IngestionRuns.GetAsync(cancellationToken: Cancellation),
            ["Templates"] = () => v1.Templates.GetAsync(cancellationToken: Cancellation),
            ["Skills"] = () => v1.Skills.GetAsync(cancellationToken: Cancellation),
            ["Catalogue"] = () => v1.Catalog.Strategies.GetAsync(cancellationToken: Cancellation),
            ["Compilation"] = () => v1.CompilationTemplateGroups.GetAsync(cancellationToken: Cancellation),
            ["Graph"] = () => v1.Datasets[dataset].Graph.Communities.GetAsync(cancellationToken: Cancellation),
            ["Retrieval"] = () => v1.Retrieval.PostAsync(new RetrievalRequest { Question = "annual leave", Datasets = datasets }, cancellationToken: Cancellation),
            ["Tools"] = () => v1.Tools.GrepChunks.PostAsync(new GrepToolRequest { Datasets = datasets, Pattern = "leave" }, cancellationToken: Cancellation),
            ["Evaluation"] = () => v1.Datasets[dataset].EvaluationSets.GetAsync(cancellationToken: Cancellation),
            ["Memory"] = () => v1.Memories.GetAsync(cancellationToken: Cancellation),
            ["Sources"] = () => v1.DataSources.GetAsync(cancellationToken: Cancellation),
            ["Access"] = () => v1.ApiKeys.GetAsync(cancellationToken: Cancellation),
            ["Administration"] = () => v1.Admin.Status.GetAsync(cancellationToken: Cancellation),
        };

        var failures = new List<string>();
        foreach (var (group, call) in calls)
        {
            try
            {
                await call();
            }
            catch (ApiException problem) when (problem.ResponseStatusCode is >= 400 and < 500 and not 404)
            {
                // The host served the route and the client read its problem: a precondition of the fixture, not the contract.
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                failures.Add($"{group}: {failure.GetType().Name}: {failure.Message}");
            }
        }

        calls.Keys.Should().HaveCount(Enum.GetValues<PrismRag.Server.PrismRagRouteGroups>().Length - 3, "each group but None, All and External, which the description leaves out, has a call");
        failures.Should().BeEmpty();
    }
}
