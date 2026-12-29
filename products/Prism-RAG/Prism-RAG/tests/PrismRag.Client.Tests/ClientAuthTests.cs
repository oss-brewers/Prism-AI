using System.Net;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Client.Tests;

[CollectionDefinition(Name)]
public sealed class ClientDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Client database";
}

/// <summary>The client against the API host on a test server: one host and one administrator for the class.</summary>
public sealed class ClientHostFixture(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "administrator@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public PrismRagClient Connect(string? apiKey = null, string? workspace = null, bool asAdministrator = false) => PrismRagClient.Create(new PrismRagClientOptions
    {
        BaseAddress = Host.Address,
        ApiKey = apiKey,
        Workspace = workspace,
        Transport = asAdministrator ? Host.Identities.Handler(Host.Identities[Email], Host.CreateHandler()) : Host.CreateHandler(),
    });

    /// <summary>The administrator, with a token for each request.</summary>
    public Task<PrismRagClient> SignedInAsync(string? workspace = null) => Task.FromResult(Connect(workspace: workspace, asAdministrator: true));

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        _host.Identities.Register(Email, platformAdmin: true);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}

[Trait("Category", "Component")]
[Collection(ClientDatabaseCollection.Name)]
public sealed class ClientAuthTests(ClientHostFixture fixture) : IClassFixture<ClientHostFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_access_token__is_sent_as_a_bearer_token()
    {
        using var client = fixture.Connect(apiKey: fixture.Host.Identities.Token(fixture.Host.Identities[ClientHostFixture.Email]));

        var datasets = await client.Http.GetAsync(new Uri("rag/v1/datasets", UriKind.Relative), Cancellation);

        datasets.StatusCode.Should().Be(HttpStatusCode.OK, await datasets.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task An_api_key__is_sent_as_a_bearer_token()
    {
        using var session = await fixture.SignedInAsync();
        var created = await session.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "client-tests", Scopes = ["datasets:read"] }, cancellationToken: Cancellation);

        using var keyed = fixture.Connect(apiKey: created!.Secret);
        var datasets = await keyed.Http.GetAsync(new Uri("rag/v1/datasets", UriKind.Relative), Cancellation);

        datasets.StatusCode.Should().Be(HttpStatusCode.OK, await datasets.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task The_workspace__is_sent_with_every_request()
    {
        var team = fixture.Host.Identities.CreateTenant(fixture.Host.Identities[ClientHostFixture.Email]);
        using var session = await fixture.SignedInAsync();
        using var inTeam = await fixture.SignedInAsync(workspace: team);
        await inTeam.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "team-key", Scopes = ["datasets:read"] }, cancellationToken: Cancellation).Described();

        var teamKeys = await inTeam.V1.ApiKeys.GetAsync(cancellationToken: Cancellation);
        var personalKeys = await session.V1.ApiKeys.GetAsync(cancellationToken: Cancellation);

        teamKeys!.Select(key => key.Name).Should().Contain("team-key");
        personalKeys!.Select(key => key.Name).Should().NotContain("team-key", "without the header the request acts in the tenant of the token");
    }

    [Fact]
    public async Task A_401__surfaces_as_a_problem_with_its_code_and_trace()
    {
        using var anonymous = fixture.Connect();

        var call = async () => await anonymous.V1.ApiKeys.GetAsync(cancellationToken: Cancellation);

        var problem = (await call.Should().ThrowAsync<Problem>()).Which;
        problem.ResponseStatusCode.Should().Be(401);
        problem.Code.Should().Be("access.credential_required");
        problem.TraceId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_validation_failure__carries_the_messages_by_field()
    {
        using var session = await fixture.SignedInAsync();

        var call = async () => await session.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = string.Empty, Scopes = [] }, cancellationToken: Cancellation);

        var problem = (await call.Should().ThrowAsync<Problem>()).Which;
        problem.ResponseStatusCode.Should().Be(400, problem.Describe());
        problem.FieldErrors().Should().ContainKey("name");
        problem.FieldErrors()["name"].Should().NotBeEmpty();
        problem.Describe().Should().Contain("(validation.failed)").And.Contain("name: ").And.Contain("[trace ");
    }
}

internal static class ProblemAssertions
{
    /// <summary>Awaits a call, and fails with the problem's description, not the exception's bare type, when it fails.</summary>
    public static async Task<T> Described<T>(this Task<T> call)
    {
        try
        {
            return await call;
        }
        catch (Problem problem)
        {
            throw new InvalidOperationException(problem.Describe(), problem);
        }
    }
}
