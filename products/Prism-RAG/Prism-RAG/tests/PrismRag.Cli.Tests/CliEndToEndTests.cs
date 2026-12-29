using System.Text.Json;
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
    public async Task Login_with_a_token__then_create_and_list_keys__and_sign_a_second_profile_in_with_one()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        var user = host.Identities.Register(Email, platformAdmin: true);

        var login = await cli.RunAsync($"auth login --server {address} --token-stdin", host.Identities.Token(user));
        login.ExitCode.Should().Be(0, login.Error);
        login.Output.Should().Contain("with an access token");
        Json(await cli.RunAsync("auth status -o json")).GetProperty("credential").GetString().Should().Be("access token");

        var created = Json(await cli.RunAsync("key create --name ci-pipeline --scope datasets:read -o json"));
        var secret = created.GetProperty("secret").GetString();
        secret.Should().StartWith("prk_", "a key has the form of L09 (C6.2)");

        var keys = Json(await cli.RunAsync("key list -o json"));
        var listed = keys.EnumerateArray().Should().ContainSingle().Which;
        listed.GetProperty("name").GetString().Should().Be("ci-pipeline");
        listed.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetString()).Should().Equal("datasets:read");
        (await cli.RunAsync("key list")).Output.Should().Contain("ci-pipeline").And.Contain("active").And.NotContain(secret!, "the secret is shown once only");

        // The key signs a second profile in, and acts as the same user.
        var keyed = await cli.RunAsync($"auth login --profile robot --server {address} --api-key-stdin", secret);
        keyed.ExitCode.Should().Be(0, keyed.Error);
        Json(await cli.RunAsync("auth status -o json")).GetProperty("credential").GetString().Should().Be("api key", "the profile signed in last is the current one");

        // Revoking a key needs a token, so the first profile is named.
        var revoked = await cli.RunAsync($"key revoke {created.GetProperty("id").GetString()} --yes --profile default");
        revoked.ExitCode.Should().Be(0, revoked.Error);
        Json(await cli.RunAsync("key list -o json --profile default")).EnumerateArray().Single().GetProperty("revokedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await cli.RunAsync("dataset list --profile robot")).ExitCode.Should().Be(3, "a revoked key no longer signs in");
    }

    [Fact]
    public async Task Status_admin_status_logout__and_a_refused_credential()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        var user = host.Identities.Register(Email, platformAdmin: true);
        (await cli.RunAsync($"auth login --server {address} --token-stdin", host.Identities.Token(user))).ExitCode.Should().Be(0);

        var status = await cli.RunAsync("auth status");
        status.Output.Should().Contain(address).And.Contain("access token");
        var system = Json(await cli.RunAsync("admin status -o json"));
        system.GetProperty("product").GetString().Should().NotBeNullOrEmpty();
        (await cli.RunAsync("admin status")).Output.Should().Contain("host roles");

        var logout = await cli.RunAsync("auth logout");
        logout.ExitCode.Should().Be(0, logout.Error);
        var afterwards = await cli.RunAsync("key list");
        afterwards.ExitCode.Should().Be(3);
        afterwards.Error.Should().Contain("is not signed in");

        var expired = await cli.RunAsync($"auth login --server {address} --token-stdin", host.Identities.Token(user, lifetime: TimeSpan.FromMinutes(-10)));
        expired.ExitCode.Should().Be(3);
        expired.Error.Should().Contain("did not accept the access token");
    }
}
