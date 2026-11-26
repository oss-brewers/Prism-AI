using System.Net;
using PrismRag.Client.Generated.Models;
using PrismRag.SharedKernel.Ids;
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

    public PrismRagClient Connect(string? apiKey = null, string? workspace = null, CookieContainer? cookies = null) => PrismRagClient.Create(new PrismRagClientOptions
    {
        BaseAddress = Host.Address,
        ApiKey = apiKey,
        Cookies = cookies,
        Workspace = workspace,
        Transport = Host.CreateHandler(),
    });

    /// <summary>A session of the administrator, signed in.</summary>
    public async Task<PrismRagClient> SignedInAsync(string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var client = Connect();
        await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: TestContext.Current.CancellationToken);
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
    public async Task A_session__signs_in_with_the_anti_forgery_token_and_keeps_its_cookie()
    {
        var cookies = new CookieContainer();
        using (var client = fixture.Connect(cookies: cookies))
        {
            await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = ClientHostFixture.Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        }

        // A new client with the same cookies is the same session, as the CLI resumes it from a profile.
        using var resumed = fixture.Connect(cookies: cookies);
        var me = await resumed.V1.Me.GetAsync(cancellationToken: Cancellation);

        me!.Email.Should().Be(ClientHostFixture.Email);
        me.IsPlatformAdmin.Should().BeTrue();
    }

    [Fact]
    public async Task An_api_key__is_sent_as_a_bearer_token()
    {
        using var session = await fixture.SignedInAsync();
        var created = await session.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "client-tests", Scopes = ["datasets:read"] }, cancellationToken: Cancellation);

        using var keyed = fixture.Connect(apiKey: created!.Secret);
        var me = await keyed.V1.Me.GetAsync(cancellationToken: Cancellation);

        me!.Email.Should().Be(ClientHostFixture.Email);
    }

    [Fact]
    public async Task The_workspace__is_sent_with_every_request()
    {
        using var session = await fixture.SignedInAsync();
        var team = await session.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = $"Team {IdFactory.System.NewGuid():N}" }, cancellationToken: Cancellation).Described();
        using var inTeam = await fixture.SignedInAsync(workspace: team!.Id);
        await inTeam.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "team-key", Scopes = ["datasets:read"] }, cancellationToken: Cancellation).Described();

        var teamKeys = await inTeam.V1.ApiKeys.GetAsync(cancellationToken: Cancellation);
        var personalKeys = await session.V1.ApiKeys.GetAsync(cancellationToken: Cancellation);

        teamKeys!.Select(key => key.Name).Should().Contain("team-key");
        personalKeys!.Select(key => key.Name).Should().NotContain("team-key", "without the header the request acts in the personal workspace");
    }

    [Fact]
    public async Task A_401__surfaces_as_a_problem_with_its_code_and_trace()
    {
        using var anonymous = fixture.Connect();

        var call = async () => await anonymous.V1.Me.GetAsync(cancellationToken: Cancellation);

        var problem = (await call.Should().ThrowAsync<Problem>()).Which;
        problem.ResponseStatusCode.Should().Be(401);
        problem.Code.Should().Be("auth.required");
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
