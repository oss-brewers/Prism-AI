using System.Text.Json;
using Microsoft.Extensions.AI;
using Npgsql;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Catalogue.Guardrails;
using Prism.Studio.Catalogue.Prompts;
using Prism.Studio.Catalogue.Sandboxes;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>The catalogue's services on a migrated database, as a member of acme with a role.</summary>
internal sealed class CatalogueRig : IAsyncDisposable
{
    public static readonly WorkspaceId Acme = new("acme");

    private CatalogueRig(string owner, NpgsqlDataSource data)
    {
        Owner = owner;
        Data = data;
        Source = new StudioDataSource(data);
        Policies = new PostgreSqlPolicyStore(Source, new DeploymentPolicy(), []);
        Sandboxes = new SandboxProfileService(Source, Policies, Context, Notifier, [Agents], Audit, TimeProvider.System);
        Guardrails = new GuardrailChoiceService(Source, [new Factory("pii.mask", ["input", "output"]), new Factory("topic.block", ["input"])], Context, Audit, TimeProvider.System);
        Prompts = new PromptService(Source, Context, [Models], TimeProvider.System);
    }

    public string Owner { get; }

    public NpgsqlDataSource Data { get; }

    public StudioDataSource Source { get; }

    public IWorkspaceContext Context { get; } = new WorkspaceContext();

    public FakeAgentPlane Agents { get; } = new();

    public FakeModelPlane Models { get; } = new();

    public Recorder Audit { get; } = new();

    public NotifierStub Notifier { get; } = new();

    public PostgreSqlPolicyStore Policies { get; }

    public SandboxProfileService Sandboxes { get; }

    public GuardrailChoiceService Guardrails { get; }

    public PromptService Prompts { get; }

    public static async Task<CatalogueRig> CreateAsync(PostgreSqlFixture postgres)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
            await insert.ExecuteNonQueryAsync();
        }

        return new CatalogueRig(owner, NpgsqlDataSource.Create(app));
    }

    public static IDisposable As(WorkspaceRole role) => WorkspaceContext.Begin(new Principal(Acme, $"user:{role.ToWireName()}", PrincipalKind.User), role);

    public async ValueTask DisposeAsync() => await Data.DisposeAsync();

    internal sealed class Factory(string id, string[] stages) : IGuardrailFactory
    {
        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyList<string> Stages => stages;

        public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object","properties":{"entities":{"type":"array","items":{"type":"string"}}},"additionalProperties":false}""");

        public object Create(JsonElement settings, GuardrailActivation activation) => throw new NotSupportedException();
    }

    internal sealed class Recorder : IStudioAuditor
    {
        public List<AuditEntry> Entries { get; } = [];

        public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class NotifierStub : IProjectionNotifier
    {
        public List<(WorkspaceId Workspace, IReadOnlyList<string> Targets)> Changes { get; } = [];

        public Task ChangedAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct)
        {
            Changes.Add((workspace, targets));
            return Task.CompletedTask;
        }
    }
}

/// <summary>T8.5: guardrail choices: the registry's types, settings outside the schema refused, a required choice only by an administrator.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class GuardrailChoiceTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_choice_is_a_guardrail_of_the_registry_with_settings_its_schema_accepts()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Builder);

        rig.Guardrails.Types().Select(t => t.Id).Should().Equal("pii.mask", "topic.block");
        var saved = await rig.Guardrails.PutAsync("mask-pii", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "output", Settings = JsonElement.Parse("""{"entities":["email"]}""") }, Ct);

        saved.IsSuccess.Should().BeTrue();
        saved.Value.RegistrationHash.Should().NotBeNullOrEmpty();
        (await rig.Guardrails.PutAsync("x", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "output", Settings = JsonElement.Parse("""{"entities":"email"}""") }, Ct))
            .Error!.Fields.Should().ContainSingle(f => f.Code == "schema");
        (await rig.Guardrails.PutAsync("x", new GuardrailChoiceBody { Guardrail = "topic.block", Stage = "output" }, Ct)).Error!.Fields.Single().Field.Should().Be("stage");
        (await rig.Guardrails.PutAsync("x", new GuardrailChoiceBody { Guardrail = "nothing", Stage = "input" }, Ct)).Error!.Fields.Single().Field.Should().Be("guardrail");
        (await rig.Guardrails.PutAsync("y", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "input", Required = true }, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        rig.Audit.Entries.Should().ContainSingle(e => e.Action == "studio.catalogue.changed" && e.TargetKind == "guardrail");
    }

    [Fact]
    public async Task The_hash_changes_with_what_decides_the_behaviour_and_the_required_choices_are_listed_for_the_compiler()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);

        var first = (await rig.Guardrails.PutAsync("mask", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "output", Required = true }, Ct)).Value;
        var same = (await rig.Guardrails.PutAsync("mask", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "output", Required = true }, Ct)).Value;
        var changed = (await rig.Guardrails.PutAsync("mask", new GuardrailChoiceBody { Guardrail = "pii.mask", Stage = "output", OnFinding = "change", Required = true }, Ct)).Value;

        same.RegistrationHash.Should().Be(first.RegistrationHash);
        changed.RegistrationHash.Should().NotBe(first.RegistrationHash);
        (await rig.Guardrails.RequiredAsync(CatalogueRig.Acme, Ct)).Should().ContainSingle(c => c.Slug == "mask");
    }
}

/// <summary>T8.5: sandbox profiles: a profile above the ceiling is refused; lowering the ceiling flags the profiles now outside it; a save is
/// projected; the profiles together are the ceiling.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SandboxProfileTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_profile_above_the_ceiling_is_refused_and_a_lowered_ceiling_flags_one_already_saved()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        await rig.Policies.SaveAsync(CatalogueRig.Acme, new WorkspacePolicy { Sandbox = new SandboxPolicyRules { WidestLimits = new SandboxLimitSettings { MemoryBytes = 1024 } } },
            null, "user:ada", DateTimeOffset.UtcNow, Ct);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);

        var above = await rig.Sandboxes.PutAsync("big", new SandboxProfileBody { Isolation = "UserSpaceKernel", Limits = new SandboxLimits { MemoryBytes = 4096 } }, Ct);
        var within = await rig.Sandboxes.PutAsync("small", new SandboxProfileBody { Isolation = "UserSpaceKernel", Limits = new SandboxLimits { MemoryBytes = 512 }, AllowedDestinations = ["api.example.com:443"] }, Ct);

        above.Error!.Code.Should().Be(StudioErrors.CatalogueOutsidePolicy);
        above.Error.Fields.Single().Field.Should().Be("sandbox.widestLimits.memoryBytes");
        within.IsSuccess.Should().BeTrue();
        rig.Notifier.Changes.Should().ContainSingle().Which.Targets.Should().Equal("agents");

        await rig.Policies.SaveAsync(CatalogueRig.Acme, new WorkspacePolicy { Sandbox = new SandboxPolicyRules { MinimumIsolation = "VirtualMachine" } }, null, "user:ada", DateTimeOffset.UtcNow, Ct);
        var listed = (await rig.Sandboxes.ListAsync(Ct)).Value.Single();
        listed.WithinPolicy.Should().BeFalse();
        listed.OutsideRules.Should().ContainSingle(r => r.StartsWith("sandbox.minimumIsolation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_profiles_together_are_the_ceiling()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        (await rig.Sandboxes.ReadAsync(CatalogueRig.Acme, Ct)).Should().BeNull();

        await rig.Sandboxes.PutAsync("strict", new SandboxProfileBody { Isolation = "VirtualMachine", Limits = new SandboxLimits { MemoryBytes = 512, Processors = 1 } }, Ct);
        await rig.Sandboxes.PutAsync("loose", new SandboxProfileBody { Isolation = "UserSpaceKernel", Limits = new SandboxLimits { MemoryBytes = 2048 }, AllowedDestinations = ["api.example.com:443"] }, Ct);

        var ceiling = (await rig.Sandboxes.ReadAsync(CatalogueRig.Acme, Ct))!;
        ceiling.MinimumIsolation.Should().Be("UserSpaceKernel");
        ceiling.MemoryBytes.Should().Be(2048);
        ceiling.Processors.Should().BeNull("one profile leaves processors unlimited");
        ceiling.Destinations.Should().Equal("api.example.com:443");
    }

    [Fact]
    public async Task Only_an_administrator_manages_profiles_and_bad_values_are_refused_field_by_field()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using (CatalogueRig.As(WorkspaceRole.Builder))
        {
            (await rig.Sandboxes.PutAsync("p", new SandboxProfileBody { Isolation = "VirtualMachine" }, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
            (await rig.Sandboxes.DeleteAsync("p", Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "the route answers this refusal, not 'no such profile'");
        }

        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        (await rig.Sandboxes.PutAsync("p", new SandboxProfileBody { Isolation = "Paper" }, Ct)).Error!.Fields.Single().Field.Should().Be("isolation");
        (await rig.Sandboxes.PutAsync("p", new SandboxProfileBody { Isolation = "VirtualMachine", AllowedDestinations = ["no-port"] }, Ct)).Error!.Fields.Single().Field.Should().Be("allowedDestinations");
        (await rig.Sandboxes.PutAsync("p", new SandboxProfileBody { Isolation = "VirtualMachine", Limits = new SandboxLimits { MemoryBytes = 0 } }, Ct)).Error!.Fields.Single().Field.Should().Be("limits");
        (await rig.Sandboxes.DeleteAsync("p", Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task A_profile_names_the_live_versions_that_pin_it_and_is_not_deleted_while_one_does()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var saved = (await rig.Sandboxes.PutAsync("py", new SandboxProfileBody { Isolation = "UserSpaceKernel" }, Ct)).Value;
        saved.UsedBy.Should().BeEmpty("nothing pins a new profile");
        await rig.Sandboxes.PutAsync("spare", new SandboxProfileBody { Isolation = "VirtualMachine" }, Ct);
        var solution = Guid.CreateVersion7();
        var design = Guid.CreateVersion7();
        var person = Guid.CreateVersion7();
        await ExecuteAsync(rig, $$$"""
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES ('{{{solution}}}', 'acme', 'support', 'Support', '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, latest_version, live_version, owner_user_id, created_at, updated_at, updated_by)
                VALUES ('{{{design}}}', 'acme', '{{{solution}}}', 'agent', 'analyst', 'Analyst', 2, 1, '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                VALUES (gen_random_uuid(), 'acme', '{{{design}}}', 1, '{}', 'h1', '{"sandboxes":{"py":"{{{saved.RegistrationHash}}}"}}', '[]', 0, 'test', '{{{person}}}', now()),
                       (gen_random_uuid(), 'acme', '{{{design}}}', 2, '{}', 'h2', '{"sandboxes":{}}', '[]', 0, 'test', '{{{person}}}', now());
            """);

        var listed = (await rig.Sandboxes.ListAsync(Ct)).Value;
        listed.Single(p => p.Slug == "py").UsedBy.Should().Equal("support/analyst@1");
        listed.Single(p => p.Slug == "spare").UsedBy.Should().BeEmpty();
        var refused = await rig.Sandboxes.DeleteAsync("py", Ct);
        refused.Error!.Code.Should().Be(StudioErrors.CatalogueInUse);
        refused.Error.Details!["sandbox"].Should().Be("py");
        refused.Error.Details!["versions"].Should().Be("support/analyst@1");
        refused.Error.Message.Should().Contain("support/analyst@1");
        (await rig.Sandboxes.ListAsync(Ct)).Value.Should().Contain(p => p.Slug == "py", "a refused deletion deletes nothing");
        (await rig.Sandboxes.DeleteAsync("spare", Ct)).IsSuccess.Should().BeTrue("a profile nothing pins is deleted");

        await ExecuteAsync(rig, $"UPDATE prism_studio.designs SET live_version = 2 WHERE id = '{design}'");
        (await rig.Sandboxes.ListAsync(Ct)).Value.Single().UsedBy.Should().BeEmpty("only an older version pins it now");
        (await rig.Sandboxes.DeleteAsync("py", Ct)).IsSuccess.Should().BeTrue();
        (await rig.Sandboxes.ListAsync(Ct)).Value.Should().BeEmpty();
    }

    private static async Task ExecuteAsync(CatalogueRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}

/// <summary>T8.5: trying a profile: code runs in the fake provider with the profile's plan; a deployment without a sandbox says so.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SandboxTryTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Code_runs_in_a_sandbox_of_the_profile_and_a_deployment_without_one_says_so()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        await rig.Sandboxes.PutAsync("py", new SandboxProfileBody { Isolation = "UserSpaceKernel", Limits = new SandboxLimits { MemoryBytes = 256 } }, Ct);

        rig.Agents.SandboxIsolation = null;
        await FluentActions.Awaiting(() => rig.Sandboxes.RunAsync("py", new SandboxRunBody { Language = "python", Code = "print(1)" }, Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);

        rig.Agents.SandboxIsolation = "UserSpaceKernel";
        var ran = await rig.Sandboxes.RunAsync("py", new SandboxRunBody { Language = "python", Code = "print(1)" }, Ct);
        ran.Value.StandardOutput.Should().Be("print(1)");
        var probe = await rig.Sandboxes.ProbeAsync("py", Ct);
        probe.Value.Healthy.Should().BeTrue();
        rig.Agents.SandboxIsolation = "SharedKernel";
        (await rig.Sandboxes.ProbeAsync("py", Ct)).Value.Healthy.Should().BeFalse("the provider gives less isolation than the profile needs");
        (await rig.Sandboxes.RunAsync("nothing", new SandboxRunBody { Language = "python", Code = "x" }, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }
}

/// <summary>T8.5: prompts: versions; a variable used and not declared is a finding; a difference; the model's help saves nothing.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PromptTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Versions_are_numbered_and_a_variable_used_and_not_declared_is_refused()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Builder);

        var one = await rig.Prompts.AddVersionAsync("triage", new PromptVersionBody { Name = "Triage", Text = "Help {{customer}}.\nBe brief.", Variables = ["customer"] }, Ct);
        var two = await rig.Prompts.AddVersionAsync("triage", new PromptVersionBody { Text = "Help {{customer}}.\nBe kind.", Variables = ["customer", "tone"] }, Ct);
        var bad = await rig.Prompts.AddVersionAsync("triage", new PromptVersionBody { Text = "Help {{who}}." }, Ct);

        one.Value.Number.Should().Be(1);
        two.Value.Number.Should().Be(2);
        two.Value.Findings.Should().ContainSingle(f => f.Code == "prompt.variable_unused" && f.Severity == FindingSeverity.Warning);
        bad.Error!.Fields.Single().Code.Should().Be("prompt.variable_undeclared");
        (await rig.Prompts.ListAsync(Ct)).Value.Single().Should().Match<PromptView>(p => p.LatestVersion == 2 && p.Name == "Triage" && p.Latest!.Text.Contains("kind"));
        (await rig.Prompts.DiffAsync("triage", 1, 2, Ct)).Value.Should().Equal(
            new PromptDiffLine("same", "Help {{customer}}."), new PromptDiffLine("removed", "Be brief."), new PromptDiffLine("added", "Be kind."));
        (await rig.Prompts.GetVersionAsync("triage", 9, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task The_models_suggestion_is_returned_under_its_feature_and_nothing_is_saved()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Builder);
        rig.Models.ChatClients = _ => new Reply("You help {{customer}} track an order.");

        var draft = await rig.Prompts.AssistAsync(new PromptAssistBody { Goal = "Track orders" }, improve: false, Ct);

        draft.Value.Text.Should().Be("You help {{customer}} track an order.");
        rig.Models.ChatRequests.Should().ContainSingle(c => c.Feature == PromptService.AssistFeature && c.Target == "default:chat");
        (await rig.Prompts.ListAsync(Ct)).Value.Should().BeEmpty();
        (await rig.Prompts.AssistAsync(new PromptAssistBody(), improve: true, Ct)).Error!.Fields.Single().Field.Should().Be("text");
    }

    private sealed class Reply(string text) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
