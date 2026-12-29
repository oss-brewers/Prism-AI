using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Catalogue.Models;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Workspaces;
using static Prism.Studio.Contract.Tests.Contract;

namespace Prism.Studio.Contract.Tests;

/// <summary>T8.1 against the real Prism Gateway in process, with a scripted provider: the model settings are edited in Studio and exist only in the
/// gateway, the gateway itself refuses a workspace's quota above the operator's, and the playground streams through it with its usage and cost.</summary>
[Trait("Category", "Contract")]
public sealed class ModelRoutesContractTests(InProcessBinding binding)
{
    private const string Marker = "sk-contract-t81-marker-0042";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_settings_are_edited_in_studio_and_exist_only_in_the_gateway()
    {
        var (workspace, admin) = await WorkspaceAsync();
        using var scope = WorkspaceContext.Begin(admin, WorkspaceRole.Admin);
        var service = Settings();

        var saved = await service.PutSettingsAsync(new ModelSettingsChange
        {
            Version = 0,
            Connections = [new ModelConnectionChange { Name = "own", Provider = "scripted", Credential = Marker }],
            Defaults = new Dictionary<string, string> { ["chat"] = "scripted/echo" },
            Routes = [new ModelRouteView("assistants", ["scripted/echo", "scripted/unpriced"])],
        }, null, Ct);
        saved.IsSuccess.Should().BeTrue(saved.IsFailure ? saved.Error!.Message : null);
        saved.Value.Version.Should().Be(1);
        JsonSerializer.Serialize(saved.Value).Should().NotContain(Marker);

        var gateway = (await binding.Models.GetSettingsAsync(admin, Ct))!;
        gateway.Version.Should().Be(1);
        gateway.Value.Connections["own"].Secret.Should().Be($"studio/{workspace.Value}/model-own");
        gateway.Value.Routes["assistants"].Should().Equal("scripted/echo", "scripted/unpriced");
        (await binding.Services.GetRequiredService<ProtectedSecretStore>().ReadAsync(workspace, "model-own", Ct)).Should().Be(Marker);

        var stale = await service.PutSettingsAsync(new ModelSettingsChange { Version = 0, Defaults = new Dictionary<string, string>() }, null, Ct);
        stale.Error!.Code.Should().Be(StudioErrors.PlaneVersionConflict);

        var catalogue = await service.ListModelsAsync(null, null, Ct);
        catalogue.Value.Items.Select(m => m.Id).Should().Contain(["scripted/echo", "scripted/unpriced"]);
        var echo = catalogue.Value.Items.First(m => m.Id == "scripted/echo");
        echo.Price.Should().Be(new ModelPrice(1m, 2m, "USD"), "the price comes from the gateway's price table, read only");
        catalogue.Value.Items.First(m => m.Id == "scripted/unpriced").Price.Should().BeNull();
        (await service.ListModelsAsync(null, "scripted", Ct)).Error!.Code.Should().Be(StudioErrors.ModelBadTarget);
    }

    [Fact]
    public async Task The_gateway_refuses_a_workspace_quota_above_the_operators()
    {
        var (_, admin) = await WorkspaceAsync();
        await binding.Models.UpdateQuotasAsync(admin, new ModelQuotas { TokensPerDay = 1_000 }, Ct);

        var direct = async () => await binding.Models.UpdateSettingsAsync(admin, new ModelSettings { Quotas = new ModelQuotaLimits { TokensPerDay = 2_000 } }, 0, Ct);
        (await direct.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);

        using var scope = WorkspaceContext.Begin(admin, WorkspaceRole.Admin);
        (await Settings().PutQuotasAsync(new ModelQuotaLimits { TokensPerDay = 2_000 }, Ct)).Error!.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);
        var set = await Settings().PutQuotasAsync(new ModelQuotaLimits { TokensPerDay = 500 }, Ct);
        set.IsSuccess.Should().BeTrue(set.IsFailure ? set.Error!.Message : null);
        set.Value.Lines.Single(l => l.Name == "TokensPerDay").Limit.Should().Be(500m);
        (await binding.Models.GetSettingsAsync(admin, Ct))!.Value.Quotas!.TokensPerDay.Should().Be(500);
    }

    [Fact]
    public async Task The_playground_streams_through_the_gateway_with_tokens_and_cost()
    {
        var (_, builder) = await WorkspaceAsync(WorkspaceRole.Builder);
        using var scope = WorkspaceContext.Begin(builder, WorkspaceRole.Builder);
        var playground = new PlaygroundService([binding.Models], new WorkspaceContext(), TimeProvider.System);
        var request = await playground.PrepareAsync(new PlaygroundBody { Targets = ["scripted/echo", "scripted/unpriced", "scripted/nothing"], Prompt = "hello there" }, Ct);
        request.IsSuccess.Should().BeTrue(request.IsFailure ? request.Error!.Message : null);

        var http = new DefaultHttpContext();
        using var body = new MemoryStream();
        http.Response.Body = body;
        await playground.StreamAsync(http.Response, request.Value, Ct);
        var events = Encoding.UTF8.GetString(body.ToArray()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(frame =>
        {
            var lines = frame.Split('\n');
            return (Type: lines[0][7..], Data: JsonElement.Parse(lines[1][6..]));
        }).ToList();
        List<(string Type, JsonElement Data)> Of(int channel) => [.. events.Where(e => e.Data.GetProperty("channel").GetInt32() == channel)];

        Of(0).Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().Be("Echo: hello there");
        var priced = Of(0).Single(e => e.Type == "usage").Data;
        priced.GetProperty("model").GetString().Should().Be("scripted/echo");
        priced.GetProperty("cost").GetDecimal().Should().BeGreaterThan(0m, "the gateway priced the call");
        priced.GetProperty("currency").GetString().Should().Be("USD");
        Of(0).Last().Type.Should().Be("run.completed");
        Of(1).Single(e => e.Type == "usage").Data.GetProperty("cost").ValueKind.Should().Be(JsonValueKind.Null, "an unknown price is null, never zero");
        Of(1).Last().Type.Should().Be("run.completed");
        Of(2).Last().Type.Should().Be("run.failed", "a model the gateway does not know fails its channel alone");
    }

    private ModelSettingsService Settings() => new([binding.Models], new WorkspaceContext(), binding.Services.GetRequiredService<StudioDataSource>(),
        binding.Services.GetServices<ISecretWriter>(), new NoAudit(), TimeProvider.System);

    // A workspace of Studio's for the test (the secrets of a workspace are its rows), and its member.
    private async Task<(WorkspaceId Workspace, Principal Member)> WorkspaceAsync(WorkspaceRole role = WorkspaceRole.Admin)
    {
        var workspace = NewWorkspace();
        await using var connection = new NpgsqlConnection(binding.OwnerConnection);
        await connection.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@w, @w, 'active', gen_random_uuid(), now(), now())", connection);
        insert.Parameters.AddWithValue("w", workspace.Value);
        await insert.ExecuteNonQueryAsync(Ct);
        return (workspace, Member(workspace, role));
    }

    private sealed class NoAudit : IStudioAuditor
    {
        public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct) => ValueTask.CompletedTask;
    }
}
