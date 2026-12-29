using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Prism.Agents;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Runtime.Secrets;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T4.7: the runtime reads a workspace's secret from Studio's values and everything else from the host's provider; Prism-Agents' content
/// keys are Studio's, one for each workspace; a run's user is a service token of Studio's.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class StudioKeysTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Inner : ISecretProvider
    {
        public List<string> Asked { get; } = [];

        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
        {
            Asked.Add(reference.Name);
            return ValueTask.FromResult(new SecretValue("from-the-operator"));
        }
    }

    private sealed class Tokens : IServiceTokenSource
    {
        public List<(Principal Principal, string Audience)> Minted { get; } = [];

        public ValueTask<string> MintAsync(Principal principal, string audience, CancellationToken ct)
        {
            Minted.Add((principal, audience));
            return ValueTask.FromResult("token");
        }
    }

    [Fact]
    public async Task A_workspace_secret_comes_from_studio_and_everything_else_from_the_hosts_provider()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var values = new ProtectedSecretStore(new StudioDataSource(data), new EphemeralDataProtectionProvider(), TimeProvider.System);
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.secrets (workspace_id, name, created_by, created_at) VALUES ('acme', 'orders-api', 'x', now())", connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await values.WriteAsync(new WorkspaceId("acme"), "orders-api", "from-studio", Ct);
        var inner = new Inner();
        var provider = new StudioSecretProvider(values, inner);

        (await provider.GetAsync(new SecretReference("studio/acme/orders-api"), "acme", Ct)).Reveal().Should().Be("from-studio");
        (await provider.GetAsync(new SecretReference("studio/acme/orders-api"), "globex", Ct)).Reveal().Should().Be("from-the-operator", "a workspace never reads another's");
        (await provider.GetAsync(new SecretReference("studio/acme/unknown"), "acme", Ct)).Reveal().Should().Be("from-the-operator");
        (await provider.GetAsync(new SecretReference("openai-key"), null, Ct)).Reveal().Should().Be("from-the-operator");
        inner.Asked.Should().Equal("studio/acme/orders-api", "studio/acme/unknown", "openai-key");
        await FluentActions.Awaiting(async () => await new StudioSecretProvider(values, null).GetAsync(new SecretReference("openai-key"), null, Ct))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Prism_Agents_content_keys_are_studios_one_for_each_workspace()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var provider = new StudioContentKeyProvider(new ContentKeyStore(new StudioDataSource(data), new EphemeralDataProtectionProvider(), TimeProvider.System));

        var acme = await provider.GetCurrentKeyAsync(new TenantId("acme"), ContentProtector.KeyPurpose, Ct);
        var again = await provider.GetCurrentKeyAsync(new TenantId("acme"), ContentProtector.KeyPurpose, Ct);
        var system = await provider.GetCurrentKeyAsync(TenantId.System, ContentProtector.KeyPurpose, Ct);

        again.Id.Should().Be(acme.Id);
        system.Id.Should().NotBe(acme.Id);
        (await provider.GetKeyAsync(new TenantId("acme"), ContentProtector.KeyPurpose, acme.Id, Ct))!.Id.Should().Be(acme.Id);
        (await provider.GetKeyAsync(new TenantId("globex"), ContentProtector.KeyPurpose, acme.Id, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_runs_user_is_a_service_token_of_studios_for_the_audience()
    {
        var tokens = new Tokens();
        var provider = new StudioUserTokenProvider(tokens);

        (await provider.GetTokenAsync(new TenantId("acme"), new RunPrincipal(UserId.Parse("0195f0a0-0000-7000-8000-0000000000aa")), "prism-rag", Ct)).Should().Be("token");

        var (principal, audience) = tokens.Minted.Single();
        audience.Should().Be("prism-rag");
        principal.Should().Be(new Principal(new WorkspaceId("acme"), "user:0195f0a0-0000-7000-8000-0000000000aa", PrincipalKind.User));
    }
}
