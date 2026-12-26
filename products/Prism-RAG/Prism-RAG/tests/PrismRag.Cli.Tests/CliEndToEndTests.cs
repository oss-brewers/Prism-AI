using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Cli.Tests;

[CollectionDefinition(Name)]
public sealed class CliDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "CLI database";
}

/// <summary>
/// The CLI against the API host on a test server, from a deployment's first administrator to its API keys. It runs in
/// process with PostgreSQL in a container, which is the component tier here; end-to-end tests start the application model.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class CliEndToEndTests(PostgresFixture server)
{
    private const string Email = "operator@example.com";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Bootstrap_then_login_then_create_and_list_keys()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');

        var bootstrap = await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Operator --password-stdin", ApiTestHost.Password);
        bootstrap.ExitCode.Should().Be(0, bootstrap.Error);
        bootstrap.Output.Should().Contain("prism-rag auth login --email operator@example.com");

        // The bootstrap left the server in the profile, so login needs only the address and the password.
        var login = await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password);
        login.ExitCode.Should().Be(0, login.Error);
        login.Output.Should().Contain("with a session");

        var status = Json(await cli.RunAsync("auth status -o json"));
        status.GetProperty("email").GetString().Should().Be(Email);
        status.GetProperty("platformAdministrator").GetBoolean().Should().BeTrue();
        status.GetProperty("credential").GetString().Should().Be("session");

        var created = Json(await cli.RunAsync("key create --name ci-pipeline --scope datasets:read --scope chat:use -o json"));
        var secret = created.GetProperty("secret").GetString();
        secret.Should().StartWith("prismrag_");

        var keys = Json(await cli.RunAsync("key list -o json"));
        var listed = keys.EnumerateArray().Should().ContainSingle().Which;
        listed.GetProperty("name").GetString().Should().Be("ci-pipeline");
        listed.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetString()).Should().Equal("datasets:read", "chat:use");
        (await cli.RunAsync("key list")).Output.Should().Contain("ci-pipeline").And.Contain("active").And.NotContain(secret!, "the secret is shown once only");

        // The key signs a second profile in, and acts as the same user.
        var keyed = await cli.RunAsync($"auth login --profile robot --server {address} --api-key-stdin", secret);
        keyed.ExitCode.Should().Be(0, keyed.Error);
        Json(await cli.RunAsync("auth status -o json")).GetProperty("credential").GetString().Should().Be("api key", "the profile signed in last is the current one");

        // Revoking a key needs the session, so the first profile is named.
        var revoked = await cli.RunAsync($"key revoke {created.GetProperty("id").GetString()} --yes --profile default");
        revoked.ExitCode.Should().Be(0, revoked.Error);
        Json(await cli.RunAsync("key list -o json --profile default")).EnumerateArray().Single().GetProperty("revokedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await cli.RunAsync("auth status --profile robot")).ExitCode.Should().Be(3, "a revoked key no longer signs in");
    }

    [Fact]
    public async Task Workspaces_status_and_logout()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Operator --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);

        var workspaces = Json(await cli.RunAsync("workspace list -o json")).EnumerateArray().ToList();
        var personal = workspaces.Should().ContainSingle().Which;
        personal.GetProperty("personal").GetBoolean().Should().BeTrue();
        personal.GetProperty("current").GetBoolean().Should().BeTrue();

        var use = await cli.RunAsync("workspace use personal");
        use.ExitCode.Should().Be(0, use.Error);

        // A team, made through the .NET client, chosen by its name and then by its id.
        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler() }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
            await session.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = "Research" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        (await cli.RunAsync("workspace use research")).Output.Should().Contain("Commands now act in Research.");
        var team = Json(await cli.RunAsync("workspace list -o json")).EnumerateArray().Single(workspace => workspace.GetProperty("name").GetString() == "Research");
        team.GetProperty("current").GetBoolean().Should().BeTrue();
        (await cli.RunAsync($"workspace use {team.GetProperty("id").GetString()} -o json")).ExitCode.Should().Be(0);
        var listed = await cli.RunAsync("workspace list");
        listed.Output.Should().Contain("Research").And.Contain("owner").And.Contain("*");
        var status = await cli.RunAsync("auth status");
        status.Output.Should().Contain("Operator <operator@example.com> (platform administrator)").And.Contain(team.GetProperty("id").GetString()!).And.Contain("session");
        var unknown = await cli.RunAsync("workspace use Elsewhere");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("You are not a member of a workspace 'Elsewhere'");

        var system = Json(await cli.RunAsync("admin status -o json"));
        system.GetProperty("product").GetString().Should().NotBeNullOrEmpty();
        (await cli.RunAsync("admin status")).Output.Should().Contain("host roles");

        var logout = await cli.RunAsync("auth logout");
        logout.ExitCode.Should().Be(0, logout.Error);
        var afterwards = await cli.RunAsync("key list");
        afterwards.ExitCode.Should().Be(3);
        afterwards.Error.Should().Contain("is not signed in");

        var wrongPassword = await cli.RunAsync($"auth login --email {Email} --password-stdin", "not the password");
        wrongPassword.ExitCode.Should().Be(3);
        wrongPassword.Error.Should().Contain("auth.invalid_credentials");
    }
}
