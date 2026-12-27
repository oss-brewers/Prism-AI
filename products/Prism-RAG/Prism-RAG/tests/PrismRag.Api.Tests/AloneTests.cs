using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Models;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Api.Tests;

[CollectionDefinition(Name)]
public sealed class AloneDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Alone database";
}

/// <summary>
/// Prism-RAG runs alone (RAG-PLT-4; C3.7): with no host interface supplied beyond the model gateway, each has its default
/// (the grants authoriser, the pass-through directory, the caller read from claims, the log as the audit sink, the
/// gateway's resolver), and a tenant makes a dataset and reads it back with a token.
/// </summary>
[Trait("Category", "Component")]
[Collection(AloneDatabaseCollection.Name)]
public sealed class AloneTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task With_no_host_interface_supplied__the_defaults_serve__and_a_tenant_keeps_its_knowledge()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: Cancellation);
        await using var scope = host.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        services.GetRequiredService<IKnowledgeAuthorizer>().GetType().Name.Should().Be("GrantsAuthorizer");
        services.GetRequiredService<IPrincipalDirectory>().GetType().Name.Should().Be("IdentityDirectory");
        services.GetRequiredService<IPrincipalAccessor>().GetType().Name.Should().Be("HttpPrincipalAccessor");
        services.GetRequiredService<IAccessPrincipals>().GetType().Name.Should().Be("HttpPrincipalAccessor");
        services.GetRequiredService<IKnowledgeAuditSink>().GetType().Name.Should().Be("LoggingAuditSink");
        services.GetRequiredService<IModelResolver>().GetType().Name.Should().Contain("Gateway");

        var user = host.Identities.Register("alone@example.com");
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.Identities.Handler(user, host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = user.PersonalTenant;
        using var created = await client.Http.PostAsJsonAsync(new Uri("api/v1/datasets", UriKind.Relative), new { name = "Alone" }, Cancellation);
        using var listed = await client.Http.GetAsync(new Uri("api/v1/datasets", UriKind.Relative), Cancellation);

        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        (await listed.Content.ReadAsStringAsync(Cancellation)).Should().Contain("Alone");
    }
}
