using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Functions;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Reference data (L06, section 4.4; C4.5, <c>ReferenceDataTests</c>): a table dataset's rows are looked up after the text
/// normal form, and the generation key changes when the dataset's content does.
/// </summary>
[Trait("Category", "Component")]
public sealed class ReferenceDataTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_table_dataset_s_rows__are_looked_up__and_its_generation_key_follows_its_content()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var (created, dataset) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Suppliers", template = "table" });
        created.Should().Be(HttpStatusCode.Created, dataset.ToString());
        var id = dataset.GetProperty("id").GetString()!;
        await host.UploadFilesAsync(owner, [("suppliers.csv", Encoding.UTF8.GetBytes("code,name\nAC-1,Acme Ltd\nNW-2,Northwind\n"))], dataset: id);
        (await host.SettledAsync(owner, dataset: id)).Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");

        string before;
        IReadOnlyList<JsonObject> rows;
        IReadOnlyList<JsonObject> none;
        await using (var scope = host.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(host.Team), host.Host.Identities[IngestionApiHost.Email].Id, WorkspaceRole.Owner))
        {
            var reference = scope.ServiceProvider.GetRequiredService<IReferenceData>();
            rows = await reference.LookupAsync("Suppliers", "name", JsonValue.Create("  Acme   Ltd ")!, 5, Cancellation);
            none = await reference.LookupAsync("Suppliers", "name", JsonValue.Create("Contoso")!, 5, Cancellation);
            before = reference.GenerationKey("Suppliers");
        }

        await host.UploadFilesAsync(owner, [("more.csv", Encoding.UTF8.GetBytes("code,name\nCO-3,Contoso\n"))], dataset: id);
        await host.SettledAsync(owner, dataset: id);
        string after;
        await using (var scope = host.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(host.Team), host.Host.Identities[IngestionApiHost.Email].Id, WorkspaceRole.Owner))
        {
            after = scope.ServiceProvider.GetRequiredService<IReferenceData>().GenerationKey("Suppliers");
        }

        rows.Should().ContainSingle().Which["code"]!.GetValue<string>().Should().Be("AC-1");
        none.Should().BeEmpty();
        after.Should().NotBe(before, "a new document changed the dataset's content");
    }
}
