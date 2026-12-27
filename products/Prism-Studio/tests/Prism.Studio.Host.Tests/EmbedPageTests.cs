using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Credentials;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Host.Tests;

/// <summary>T9.2: the embedded chat's page may be framed by the pages of its embed token's origins and by no other (L10, section 12): its
/// <c>frame-ancestors</c> are the origins of the token in its address, each in its one form, and <c>'none'</c> without a valid token. A stored
/// origin can never carry more than an origin into the policy.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class EmbedPageTests(PostgreSqlFixture postgres) : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("prism-studio-embed-");
    private WebApplication? app;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_page_is_framed_by_its_tokens_origins_only()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using (var sql = new NpgsqlConnection(owner))
        {
            await sql.OpenAsync(Ct);
            await using var workspace = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", sql);
            await workspace.ExecuteNonQueryAsync(Ct);
        }

        await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"), "<!doctype html><title>Prism AI Studio</title>", Ct);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "embed.html"), "<!doctype html><title>Embedded chat</title>", Ct);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        builder.Services.AddSingleton(sp => new StudioDataSource(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IAppStore, PostgreSqlAppStore>();
        builder.Services.AddSingleton<CredentialStore>();
        app = builder.Build();
        app.UsePrismStudioWebClient(root.FullName);
        await app.StartAsync(Ct);
        var client = app.GetTestClient();

        var shop = StudioApp.Create(Guid.CreateVersion7(), new WorkspaceId("acme"), Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, "shop-chat", "Shop",
            AppKind.Chat, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        shop.SetAccess(AppAccess.Link, DateTimeOffset.UtcNow);
        await app.Services.GetRequiredService<IAppStore>().AddAsync(shop, Ct);
        var store = app.Services.GetRequiredService<CredentialStore>();
        var made = (await store.CreateEmbedTokenAsync(new WorkspaceId("acme"), shop.Id, "shop", ["https://shop.example", "https://www.shop.example:8443"], null, "user:ana", Ct))!;

        foreach (var path in new[] { $"/embed.html?token={made.Value}", $"/embed?token={made.Value}" })
        {
            var page = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            page.Headers.GetValues("Content-Security-Policy").Single().Should()
                .Be(StudioWebClient.EmbedPolicy.Replace("frame-ancestors 'none'", "frame-ancestors https://shop.example https://www.shop.example:8443", StringComparison.Ordinal));
        }

        (await client.GetAsync(new Uri("/embed.html?token=pet_aaaaaaaaaaaa_" + new string('b', 43), UriKind.Relative), Ct)).Headers.GetValues("Content-Security-Policy").Single()
            .Should().Be(StudioWebClient.EmbedPolicy, "an unknown token lets no site frame the page");
        await store.RevokeAsync(new WorkspaceId("acme"), made.Credential.Id, embed: true, Ct);
        (await client.GetAsync(new Uri($"/embed.html?token={made.Value}", UriKind.Relative), Ct)).Headers.GetValues("Content-Security-Policy").Single()
            .Should().Be(StudioWebClient.EmbedPolicy, "a revoked token lets no site frame the page");
        (await client.GetAsync(new Uri("/", UriKind.Relative), Ct)).Headers.GetValues("Content-Security-Policy").Single().Should().Be(StudioWebClient.ApplicationPolicy);
    }

    [Fact]
    public void A_stored_origin_reaches_the_policy_as_an_origin_or_not_at_all()
    {
        var policy = StudioWebClient.EmbedPolicyFor(["https://Shop.Example:443/", "https://a.example; script-src *", "javascript:alert(1)", "https://b.example/path",
            "https://user@c.example", "http://localhost:5173", "https://d.example#x"]);

        policy.Should().EndWith("frame-ancestors https://shop.example http://localhost:5173");
        StudioWebClient.EmbedPolicyFor([]).Should().Be(StudioWebClient.EmbedPolicy);
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null)
        {
            await app.DisposeAsync();
        }

        root.Delete(recursive: true);
    }
}
