using Npgsql;
using Prism.Studio.Migrator;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>`migrate --all` brings an empty database to the components' schemas, in order, and a second run applies nothing (T0.4).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class MigratorTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Migrate_all_creates_every_components_schema_and_is_safe_to_run_again()
    {
        var owner = await postgres.CreateDatabaseAsync();
        var migrator = new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = true };
        var first = await migrator.MigrateAllAsync(owner, TestContext.Current.CancellationToken);
        first.Select(r => r.Component).Should().Equal(SuiteMigrator.Order);
        first.Should().OnlyContain(r => r.Applied.Count > 0);

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT nspname FROM pg_namespace WHERE nspname LIKE 'prism_%' ORDER BY nspname", connection);
        var schemas = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                schemas.Add(reader.GetString(0));
            }
        }

        schemas.Should().Contain(["prism_gateway", "prism_workflow", "prism_agents", "prism_studio"]);

        var second = await migrator.MigrateAllAsync(owner, TestContext.Current.CancellationToken);
        second.Should().OnlyContain(r => r.Applied.Count == 0);
    }
}

/// <summary>T3.1: <c>prism-studio dev publish-plan</c> writes a hand-written plan as an artefact and makes it the live entry of an API app.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DevPublishPlanTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_plan_file_becomes_the_live_entry_of_an_api_app_and_a_second_publish_moves_it_on()
    {
        var ct = TestContext.Current.CancellationToken;
        var (owner, _) = await postgres.CreateMigratedDatabaseAsync();
        var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, """{ "plan": "prism.studio/agent/1", "name": "support--triage", "instructions": "Answer.", "model": { "target": "default:chat" } }""", ct);
        try
        {
            var first = await DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, null, TimeProvider.System, ct);
            first.NewApp.Should().BeTrue();
            first.App.Slug.Should().Be("support-triage");
            first.App.Kind.Should().Be(Prism.Studio.Apps.AppKind.Api);
            first.App.Access.Should().Be(Prism.Studio.Apps.AppAccess.Key);
            first.App.Entry().Value.Version.Should().Be(first.Artefact.Version);

            await using var data = NpgsqlDataSource.Create(owner);
            var reader = new Prism.Studio.Stores.PostgreSql.PostgreSqlArtifactReader(new Prism.Studio.Stores.PostgreSql.StudioDataSource(data));
            (await reader.FindAsync(new WorkspaceId("acme"), first.Artefact, ct)).Should().NotBeNull();

            await File.WriteAllTextAsync(file, """{ "plan": "prism.studio/agent/1", "name": "support--triage", "instructions": "Answer kindly.", "model": { "target": "default:chat" } }""", ct);
            var second = await DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, null, TimeProvider.System, ct);
            second.NewApp.Should().BeFalse();
            second.App.LiveVersion.Should().Be(2);
            second.Artefact.Version.Should().NotBe(first.Artefact.Version);

            await File.WriteAllTextAsync(file, """{ "plan": "prism.studio/agent/1", "name": "Bad" }""", ct);
            await FluentActions.Awaiting(() => DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, "x", TimeProvider.System, ct))
                .Should().ThrowAsync<Prism.Studio.Plans.PlanFormatException>();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_plan_that_breaks_the_policy_in_force_is_not_published()
    {
        var ct = TestContext.Current.CancellationToken;
        var (owner, _) = await postgres.CreateMigratedDatabaseAsync();
        var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(file, """
            { "plan": "prism.studio/agent/1", "name": "support--refunds", "instructions": "Refund.", "model": { "target": "local/llama" }, "limits": { "maxSteps": 90 } }
            """, ct);
        try
        {
            var deployment = new Workspaces.Policy.DeploymentPolicy
            {
                Models = new Workspaces.Policy.ModelPolicy { PermittedConnections = ["openai"] },
                LimitCeiling = new Canvas.LimitSettings { MaxSteps = 50 },
            };
            var refused = await FluentActions.Awaiting(() => DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, null, TimeProvider.System, ct, deployment))
                .Should().ThrowAsync<PolicyCheckException>();
            refused.Which.Findings.Select(f => f.Code).Should().BeEquivalentTo(
                Workspaces.Policy.PolicyCheck.ConnectionNotPermitted, Workspaces.Policy.PolicyCheck.LimitExceedsCeiling);
            DevPublisher.Describe(refused.Which.Findings[0]).Should().Contain("models.permittedConnections");

            (await DevPublisher.PublishPlanAsync(owner, new WorkspaceId("acme"), file, null, TimeProvider.System, ct)).NewApp.Should().BeTrue("the default policy narrows nothing");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("support--triage", "support-triage")]
    [InlineData("a--very-long-solution-name--with-a-long-design-name", "a-very-long-solution-name-with-a-long-de")]
    public void An_apps_slug_is_made_from_the_artefact_name(string name, string slug) => DevPublisher.SlugOf(name).Should().Be(slug);
}
