using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The erasure of a tenant (L09, section 9; NFR-PRIV-003; C6.5) through the whole API host and its ingestion workers: a
/// tenant with data in every module the API reaches (a dataset with an indexed document, a memory with a message, a
/// saved query, a skill, a webhook with its secret, an API key, its own limits) is erased by an operator as an operation;
/// afterwards a scan of every table with a tenant, the secret store's table, the search store's collections (the
/// PostgreSQL provider's tables) and the blob prefix finds nothing of it, while another tenant keeps its own. An erasure
/// interrupted before each of its steps resumes at that step on its next attempt and completes.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class ErasureTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly ScriptedCompletions _script = new();
    private readonly InterruptingObserver _observer = new();
    private DataLifecycleApi _api = null!;
    private ApiUser _administrator = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _api = await DataLifecycleApi.StartAsync(
            server,
            workers: true,
            new Dictionary<string, string?>
            {
                [$"Prism:Rag:Jobs:Retry:JobTypes:{TenantErasure.EraseJobType}:BaseDelay"] = "00:00:00.200",
                [$"Prism:Rag:Jobs:Retry:JobTypes:{TenantErasure.EraseJobType}:MaximumDelay"] = "00:00:00.500",
            },
            _script,
            services => services.AddSingleton<ITenantErasureObserver>(_observer));
        _administrator = await _api.AdministratorAsync();
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task After_an_erasure__no_table_collection_secret_or_blob_holds_anything_of_the_tenant__and_another_tenant_keeps_its_own()
    {
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Doomed tenant");
        await SeedAsync(owner, team, "copper");
        await SeedAsync(owner, owner.Personal, "garden");
        var before = await RowsAsync(team);
        var otherBefore = await RowsAsync(owner.Personal);

        var held = _observer.Hold(team);
        var started = await _administrator.Browser.PostAsync($"/api/v1/admin/tenants/{team}:erase", null);
        owner.Browser.Workspace = team;
        var refused = await DataLifecycleApi.ProblemAsync(await owner.Browser.GetAsync("/api/v1/datasets"));
        var erasing = await DataLifecycleApi.ReadAsync<TenantResponse>(await _administrator.Browser.GetAsync($"/api/v1/admin/tenants/{team}"));
        held.SetResult();
        var operation = await CompletedAsync(started);
        var after = await RowsAsync(team);
        var otherAfter = await RowsAsync(owner.Personal);
        var report = await DataLifecycleApi.ReadAsync<DeletionReportResponse>(await _administrator.Browser.GetAsync($"/api/v1/admin/deletion-check?kind=tenant&id={team}&tenant={team}"));
        var result = JsonSerializer.Deserialize<TenantErasureResult>(operation.Result!, JsonSerializerOptions.Web)!;
        var tenantRow = await DataLifecycleApi.ReadAsync<TenantResponse>(await _administrator.Browser.GetAsync($"/api/v1/admin/tenants/{team}"));

        before.Where(entry => entry.Value > 0).Select(entry => entry.Key).Should().Contain(
            ["datasets", "documents", "blobs", "ingestion_runs", "memories", "memory_messages", "saved_queries", "skills", "skill_versions", "webhook_subscriptions", "api_keys", "quotas", "secrets", "blob store"],
            "the tenant had data in every module the API reaches");
        (refused.Status, refused.Code).Should().Be((HttpStatusCode.Gone, "access.tenant_erasing"), "an erasing tenant's requests are refused while its erasure runs");
        erasing.State.Should().Be(TenantStates.Erasing);
        operation.Status.Should().Be("succeeded", operation.ErrorMessage);
        after.Where(entry => entry.Value > 0).Should().BeEmpty("nothing of the erased tenant remains in any table, the secret store or the blob prefix");
        report.Complete.Should().BeTrue(string.Join("; ", report.Remnants.Select(remnant => $"{remnant.Store} {remnant.Location}: {remnant.Count}")));
        report.Checked.Should().Contain(["database", "blobs", "knowledge", "memory"]);
        otherAfter.Should().BeEquivalentTo(otherBefore, "another tenant's data is untouched");
        result.Remnants.Should().BeEmpty();
        result.Steps.Should().Equal(Steps());
        result.Stores.Should().ContainKeys("index", "secrets", "blobs", "database");
        result.Stores["database"].Should().BeGreaterThan(0);
        result.Stores["blobs"].Should().BeGreaterThan(0);
        result.Stores["secrets"].Should().BeGreaterThanOrEqualTo(1, "the webhook's secret is deleted from the store before its row");
        result.Modules.Should().ContainKeys("knowledge.index", "memory.index", "knowledge.rows", "memory.rows", "templates.rows", "retrieval.rows", "access.rows", "platform.rows", "platform.secrets", "connectors.secrets");
        tenantRow.State.Should().Be(TenantStates.Active, "the erased tenant's own row goes last, so a credential that names it later starts afresh");
        await _api.Audit.WaitForAsync(record => record.Action == "tenant.erased" && record.TargetId == team.ToString(), cancellationToken: Cancellation);
    }

    [Fact]
    public async Task An_erasure_interrupted_before_each_step__resumes_at_that_step__and_completes()
    {
        var steps = Steps();
        var owner = await _api.SignUpAsync("Owner");
        steps.Should().StartWith([TenantErasureJobHandler.IndexStep, TenantErasureJobHandler.SecretsStep, TenantErasureJobHandler.BlobsStep])
            .And.EndWith([TenantErasureJobHandler.VerifyStep, TenantErasureJobHandler.TenantStep]);
        steps.Where(step => step.StartsWith(TenantErasureJobHandler.RowsStep, StringComparison.Ordinal)).Select(step => step[TenantErasureJobHandler.RowsStep.Length..])
            .Should().Equal(TenantErasure.ModuleOrder.Where(module => steps.Contains(TenantErasureJobHandler.RowsStep + module)), "the modules' rows go in the dependency order");

        foreach (var (step, position) in steps.Select((step, position) => (step, position)))
        {
            var tenant = await DataLifecycleApi.TeamAsync(owner, $"Interrupted at {step}");
            await SeedAsync(owner, tenant, "harbour");
            _observer.InterruptAt(tenant, step);

            var operation = await CompletedAsync(await _administrator.Browser.PostAsync($"/api/v1/admin/tenants/{tenant}:erase", null));
            var after = await RowsAsync(tenant);
            var seen = _observer.Seen(tenant);

            operation.Status.Should().Be("succeeded", $"the erasure interrupted before {step} completes on its next attempt: {operation.ErrorMessage}");
            after.Where(entry => entry.Value > 0).Should().BeEmpty($"the erasure interrupted before {step} leaves nothing");
            seen.Should().Equal([.. steps.Take(position + 1), .. steps.Skip(position)], $"the attempt after the interruption before {step} starts at that step and repeats none before it");
        }
    }

    [Fact]
    public async Task Records_of_a_dataset_whose_rows_are_gone__are_found_by_the_check__and_removed_by_the_erasure()
    {
        // C7.2: the search store is asked for the tenant's records by dataset, so a record of a dataset no row names any more
        // is found by the completeness check and removed by the erasure on every provider, not only by a scan of the tables.
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Orphaned records");
        await SeedAsync(owner, team, "amber");
        var search = _api.Services.GetRequiredService<ISearchIndexProvider>();
        var collection = (await search.ListCollectionsAsync(Cancellation)).First(name => name.Value.StartsWith("chunks_d", StringComparison.Ordinal));
        var width = int.Parse(collection.Value["chunks_d".Length..], System.Globalization.CultureInfo.InvariantCulture);
        var gone = DatasetId.New();
        await search.GetIndex(collection).UpsertAsync(
            [
                new IndexRecord
                {
                    Id = "orphan",
                    Workspace = team,
                    Dataset = gone,
                    Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "text", [IndexFields.Text] = "left behind", [IndexFields.Available] = true },
                    Vector = new float[width],
                },
            ],
            Cancellation);

        var checkedBefore = await DataLifecycleApi.ReadAsync<DeletionReportResponse>(await _administrator.Browser.GetAsync($"/api/v1/admin/deletion-check?kind=tenant&id={team}&tenant={team}"));
        var operation = await CompletedAsync(await _administrator.Browser.PostAsync($"/api/v1/admin/tenants/{team}:erase", null));
        var checkedAfter = await DataLifecycleApi.ReadAsync<DeletionReportResponse>(await _administrator.Browser.GetAsync($"/api/v1/admin/deletion-check?kind=tenant&id={team}&tenant={team}"));

        checkedBefore.Remnants.Should().Contain(remnant => remnant.Store == "index" && remnant.Location == collection.Value, "the knowledge probe counts the tenant's records in the store itself");
        operation.Status.Should().Be("succeeded", operation.ErrorMessage);
        checkedAfter.Complete.Should().BeTrue(string.Join("; ", checkedAfter.Remnants.Select(remnant => $"{remnant.Store} {remnant.Location}: {remnant.Count}")));
        (await search.GetIndex(collection).CountScopesAsync(team, Cancellation)).Should().BeEmpty("the erasure removed the record of the dataset whose rows were gone");
    }

    private IReadOnlyList<string> Steps()
    {
        using var scope = _api.Services.CreateScope();
        return ActivatorUtilities.CreateInstance<TenantErasureJobHandler>(scope.ServiceProvider).Steps;
    }

    // A tenant with data in every module the API reaches.
    private async Task SeedAsync(ApiUser owner, TenantId tenant, string word)
    {
        await DataLifecycleApi.ModelsAsync(owner, tenant);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, tenant, $"Notes on {word}");
        var document = await DataLifecycleApi.DocumentAsync(owner, tenant, dataset, $"{word}.txt", $"The notes speak of the {word} and of the tunnels beneath it.", parse: true);
        await DataLifecycleApi.IndexedAsync(owner, tenant, dataset, document);
        owner.Browser.Workspace = tenant;
        var memory = await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/memories", new { name = $"Memory of {word}", embeddingModel = DataLifecycleApi.EmbeddingModel, sharingScope = "workspace" }));
        (await owner.Browser.PostAsync($"/api/v1/memories/{memory.GetProperty("id").GetString()}/messages", new { messages = new[] { new { role = "user", content = $"I prefer the {word} walk." } } }))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync($"/api/v1/datasets/{dataset}/saved-queries", new { name = "Tunnels", question = "What lies beneath?" }));
        await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/webhook-subscriptions", new { name = "Ops", address = "https://hooks.example.com/prism", events = new[] { WebhookEventTypes.DocumentIngested } }));
        (await owner.Browser.PostAsync("/api/v1/api-keys", new { name = "doomed", scopes = new[] { "datasets:read" } })).IsSuccessStatusCode.Should().BeTrue();
        await PutSkillAsync(owner, $"notes-{word}");
        await DataLifecycleApi.ReadAsync<TenantQuotasResponse>(await _administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/tenants/{tenant}/limits", new { documents = 1000, datasets = 50 }));
    }

    private static async Task PutSkillAsync(ApiUser owner, string name)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: Reads the notes of the tenant.\n---\nRead the notes first.\n"));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        form.Add(content, "files", "SKILL.md");
        await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.SendContentAsync(HttpMethod.Put, $"/api/v1/skills/{name}/versions", form));
    }

    private async Task<OperationResponse> CompletedAsync(HttpResponseMessage started)
    {
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(Cancellation));
        var operation = await DataLifecycleApi.ReadAsync<OperationResponse>(started);
        operation.Kind.Should().Be(TenantErasure.EraseOperationKind);
        await Eventually.BecomesTrueAsync(
            async () => (operation = await DataLifecycleApi.ReadAsync<OperationResponse>(await _administrator.Browser.GetAsync($"/api/v1/operations/{operation.Id}"))).Status != "running",
            "the erasure job ends its operation",
            TimeSpan.FromMinutes(2),
            Cancellation);
        return operation;
    }

    // What the database, the secret store and the blob store keep of a tenant, past every layer: the rows of every table
    // with a tenant (the search store's tables among them), the secrets, and the blobs under its prefix.
    private async Task<IReadOnlyDictionary<string, long>> RowsAsync(TenantId tenant)
    {
        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        await using (var connection = new NpgsqlConnection(_api.Database))
        {
            await connection.OpenAsync(Cancellation);
            await using (var scope = new NpgsqlCommand(PostgresDialect.Instance.SessionScope(null, "tenant", "scope"), connection))
            {
                scope.Parameters.AddWithValue("tenant", tenant.Value);
                scope.Parameters.AddWithValue("scope", string.Empty);
                await scope.ExecuteNonQueryAsync(Cancellation);
            }

            foreach (var table in await TenantTables.ListAsync(connection, Cancellation))
            {
                rows[table] = await CountAsync(connection, $"SELECT count(*) FROM \"{table}\" WHERE tenant_id = @tenant", tenant);
            }

            // The secret store of the test host keeps its secrets in process, by tenant (InMemoryPlugin).
            var secrets = _api.Services.GetRequiredService<PortResolver<ISecretStore>>().Resolve();
            rows["secrets"] = secrets is InMemorySecretStore memory ? memory.CountFor(tenant.Value) : throw new InvalidOperationException($"The test host's secret store is {secrets.GetType().Name}, which this test cannot count.");
        }

        long blobs = 0;
        using (WorkspaceScope.Begin(tenant))
        {
            await foreach (var _ in _api.Services.GetRequiredService<IBlobStore>().ListAsync(BlobPrefix.ForWorkspace(tenant), Cancellation))
            {
                blobs++;
            }
        }

        rows["blob store"] = blobs;
        return rows;
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, TenantId tenant)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Cancellation), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Holds a tenant's erasure before its first step until told to go on, interrupts it once before the step it is told,
    /// and records the steps it saw begin.
    /// </summary>
    private sealed class InterruptingObserver : ITenantErasureObserver
    {
        private readonly ConcurrentDictionary<TenantId, string> _interrupts = new();
        private readonly ConcurrentDictionary<TenantId, TaskCompletionSource> _holds = new();
        private readonly ConcurrentDictionary<TenantId, ConcurrentQueue<string>> _seen = new();

        public void InterruptAt(TenantId tenant, string step) => _interrupts[tenant] = step;

        public TaskCompletionSource Hold(TenantId tenant) => _holds[tenant] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Seen(TenantId tenant) => _seen.TryGetValue(tenant, out var seen) ? [.. seen] : [];

        public async Task BeforeStepAsync(TenantId tenant, string step, CancellationToken cancellationToken)
        {
            if (_holds.TryRemove(tenant, out var hold))
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            _seen.GetOrAdd(tenant, _ => new ConcurrentQueue<string>()).Enqueue(step);
            if (_interrupts.TryGetValue(tenant, out var interrupt) && interrupt == step && _interrupts.TryRemove(new KeyValuePair<TenantId, string>(tenant, step)))
            {
                throw new InvalidOperationException($"The erasure is interrupted before {step}.");
            }
        }
    }
}
