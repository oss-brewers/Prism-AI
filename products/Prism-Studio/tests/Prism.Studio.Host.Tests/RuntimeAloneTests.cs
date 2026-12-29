using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Studio.Migrator;
using Prism.Studio.Runtime;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T3.6, in their first form: a host with the role runtime alone resolves a published plan into Prism-Agents' definition, and serves no
/// API of Studio's (design 09, section 5.2).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RuntimeAloneTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_host_with_the_runtime_alone_resolves_the_plan()
    {
        var ct = TestContext.Current.CancellationToken;
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, """{ "plan": "prism.studio/agent/1", "name": "support--triage", "instructions": "Answer.", "model": { "target": "default:chat" } }""", ct);
        DevPublisher.Published published;
        try
        {
            published = await DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, null, TimeProvider.System, ct);
        }
        finally
        {
            File.Delete(file);
        }

        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[32])));
        builder.AddPrismStudioHost();
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(ct);

        var source = host.Services.GetServices<IAgentDefinitionSource>().OfType<StudioAgentSource>().Should().ContainSingle().Subject;
        var definition = await source.FindAsync(published.Artefact.Name, published.Artefact.Version, new TenantId("acme"), ct);
        definition.Should().NotBeNull();
        definition!.Name.Should().Be("support--triage");
        (await source.FindAsync(published.Artefact.Name, published.Artefact.Version, new TenantId("globex"), ct)).Should().BeNull("an artefact is its workspace's");

        host.Services.GetService<Prism.Studio.Apps.Running.IAppRunner>().Should().BeNull("the runtime serves no app");
        (await host.GetTestClient().GetAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await host.StopAsync(ct);
    }

    [Fact]
    public void A_content_key_that_is_not_one_stops_the_host() =>
        FluentActions.Invoking(() => HostCompositionTests.Builder(
                ("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"),
                ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[8]))).AddPrismStudioHost())
            .Should().Throw<StudioConfigurationException>().WithMessage("*Prism:Studio:Runtime:ContentKey*");
}
