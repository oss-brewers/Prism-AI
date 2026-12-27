using System.Net;
using System.Text.Json.Nodes;
using PrismRag.Templates.Application;
using PrismRag.Templates.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Templates.Tests;

/// <summary>
/// The built-in templates (L04, section 7; C4.4): the set of identities equals a committed list, so that an accidental
/// change is seen and a deliberate one is a new version number. Set PRISM_RAG_BUILTIN_IDENTITIES_WRITE=1 to rewrite it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class BuiltInIdentityTests
{
    private static string ListPath => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "BuiltInIdentities.txt");

    [Fact]
    public void The_identities_of_the_built_in_templates__equal_the_committed_list()
    {
        var actual = new ResolvedTemplateCache().BuiltIn
            .Select(template => $"{template.Kind.ToWire()} {template.Name}@{template.Version} sha256:{template.Identity}")
            .Order(StringComparer.Ordinal).ToList();
        if (Environment.GetEnvironmentVariable("PRISM_RAG_BUILTIN_IDENTITIES_WRITE") == "1")
        {
            File.WriteAllText(ListPath, "# The built-in templates and their identities (BuiltInIdentityTests). A changed built-in is a new version.\n" + string.Join('\n', actual) + "\n");
        }

        var committed = File.ReadAllLines(ListPath).Where(line => line.Length > 0 && line[0] != '#').ToList();

        actual.Should().Equal(committed);
        actual.Where(line => line.StartsWith("ingestion ", StringComparison.Ordinal)).Should().HaveCount(13);
    }
}

/// <summary>Each built-in ingestion template validates with no finding on a host with the shipped chunkers (C4.4).</summary>
[Trait("Category", "Component")]
public sealed class BuiltInTemplateTests(CatalogueHost fixture) : IClassFixture<CatalogueHost>
{
    [Fact]
    public async Task Each_built_in_ingestion_template__validates_without_a_finding()
    {
        var user = fixture.Host.Identities.Register($"checker-{IdFactory.System.NewGuid():N}@example.com");
        using var client = PrismRag.Client.PrismRagClient.Create(new PrismRag.Client.PrismRagClientOptions { BaseAddress = fixture.Host.Address, Transport = fixture.Host.Identities.Handler(user, fixture.Host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = user.PersonalTenant;

        foreach (var template in new ResolvedTemplateCache().BuiltIn.Where(template => template.Kind == TemplateKind.Ingestion))
        {
            var (_, source) = await Templates.SendAsync(client, HttpMethod.Get, $"api/v1/templates/ingestion/{template.Name}/versions/{template.Version}?form=source");
            var document = (JsonObject)JsonNode.Parse(source.GetProperty("document").GetRawText())!;
            document.Remove("name");

            var (status, report) = await Templates.SendAsync(client, HttpMethod.Post, "api/v1/templates:validate", new { document });

            status.Should().Be(HttpStatusCode.OK, template.Name);
            report.GetProperty("findings").GetArrayLength().Should().Be(0, $"{template.Name}: {report.GetProperty("findings")}");
        }
    }
}
