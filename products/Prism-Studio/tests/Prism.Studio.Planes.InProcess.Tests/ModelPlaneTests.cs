using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Prism.Gateway;
using Prism.Gateway.Configuration;
using Prism.Gateway.Management;
using Prism.Gateway.Storage;
using Prism.Gateway.Usage;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;
using GatewayUsageFilter = Prism.Gateway.Usage.UsageFilter;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>The model plane over substituted gateway services: each call is the workspace's, with its caller, and each answer is mapped.</summary>
public sealed class ModelPlaneTests
{
    private readonly IGatewayAdministration _administration = Substitute.For<IGatewayAdministration>();
    private readonly IModelCatalogue _catalogue = Substitute.For<IModelCatalogue>();
    private readonly IUsageReader _usage = Substitute.For<IUsageReader>();
    private readonly IModelGateway _gateway = Substitute.For<IModelGateway>();
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User).WithPermissions(GatewayPermissions.All);
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly ModelDescriptor Gpt = new(new ModelRef("openai", "gpt"), ModelKind.Chat, ModelCapabilities.Tools | ModelCapabilities.Streaming, 128_000, 4_096);

    private InProcessModelPlane Plane => new(_administration, _catalogue, _usage, _gateway);

    private static bool IsAna(ClaimsPrincipal caller) => caller.FindFirst("tenant_id")?.Value == "acme" && caller.FindFirst("sub")?.Value == "user:ana";

    [Fact]
    public async Task The_plane_says_what_it_is()
    {
        Plane.Component.Should().Be(ComponentPermissions.Gateway);
        Plane.IsAvailable.Should().BeTrue();
        var health = await Plane.CheckAsync(Ct);
        health.Reachable.Should().BeTrue();
        health.Version.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Settings_are_read_as_the_workspace_and_absent_settings_are_null()
    {
        (await Plane.GetSettingsAsync(Ana, Ct)).Should().BeNull();
        _administration.GetSettingsAsync(Arg.Is<ClaimsPrincipal>(c => IsAna(c)), "acme", Ct)
            .Returns(new TenantSettingsVersion("acme", 3, TenantModelSettings.Empty with { RetentionDays = 9 }, "x", DateTimeOffset.UnixEpoch));
        var read = await Plane.GetSettingsAsync(Ana, Ct);
        read!.Version.Should().Be(3);
        read.Value.RetentionDays.Should().Be(9);
    }

    [Fact]
    public async Task An_update_writes_the_workspace_cap_with_the_document()
    {
        _administration.GetSettingsAsync(Arg.Any<ClaimsPrincipal>(), "acme", Ct)
            .Returns(new TenantSettingsVersion("acme", 1, TenantModelSettings.Empty with { Quotas = new TenantQuotas { TokensPerDay = 100 } }, "x", DateTimeOffset.UnixEpoch));
        _administration.UpdateSettingsAsync(Arg.Any<ClaimsPrincipal>(), "acme", Arg.Any<TenantModelSettings>(), 1, Ct)
            .Returns(c => new TenantSettingsVersion("acme", 2, c.ArgAt<TenantModelSettings>(2), "ana", DateTimeOffset.UnixEpoch));
        var written = await Plane.UpdateSettingsAsync(Ana, new ModelSettings { CaptureContent = true, Quotas = new ModelQuotaLimits { TokensPerDay = 50 } }, 1, Ct);
        written.Version.Should().Be(2);
        written.Value.Quotas!.TokensPerDay.Should().Be(50);
        await _administration.Received().UpdateSettingsAsync(Arg.Any<ClaimsPrincipal>(), "acme",
            Arg.Is<TenantModelSettings>(s => s.Quotas!.TokensPerDay == 50 && s.CaptureContent), 1, Ct);
    }

    [Fact]
    public async Task A_model_carries_its_price_and_whether_the_deployment_corrects_it()
    {
        var options = new PrismGatewayOptions { Currency = "EUR" };
        options.Prices["openai/gpt"] = new ModelPriceOptions { InputPerMillion = 3m, OutputPerMillion = 15m };
        options.Catalogue["openai/gpt"] = new CatalogueEntryOptions { ContextWindow = 200_000 };
        var monitor = Substitute.For<IOptionsMonitor<PrismGatewayOptions>>();
        monitor.CurrentValue.Returns(options);
        using var prices = new PriceTable(monitor, Substitute.For<Prism.Gateway.Hosting.IGatewayAuditSink>(), TimeProvider.System, NullLogger<PriceTable>.Instance);
        var other = Gpt with { Reference = new ModelRef("openai", "mini") };
        _catalogue.ListModelsAsync("acme", "openai", Ct).Returns([Gpt, other]);

        var models = await new InProcessModelPlane(_administration, _catalogue, _usage, _gateway, prices: prices, options: monitor).ListModelsAsync(Ana, "openai", Ct);
        models[0].Price.Should().Be(new Planes.ModelPrice(3m, 15m, "EUR"));
        models[0].Corrected.Should().BeTrue();
        models[1].Price.Should().BeNull("a model without a price has none, never a price of zero");
        models[1].Corrected.Should().BeFalse();
        _administration.GetQuotasAsync(Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new QuotaSnapshot(TenantQuotas.None, [], DateTimeOffset.UnixEpoch));
        (await new InProcessModelPlane(_administration, _catalogue, _usage, _gateway, prices: prices, options: monitor).GetQuotasAsync(Ana, Ct)).Currency.Should().Be("EUR");
    }

    [Fact]
    public async Task A_connection_check_and_the_quotas_are_mapped()
    {
        _administration.CheckConnectionAsync(Arg.Any<ClaimsPrincipal>(), "acme", "openai", Ct).Returns(new ConnectionCheck
        {
            Connection = "openai",
            Reachable = true,
            Authenticated = false,
            ErrorCode = "model.authentication",
            ModelsFound = 0,
            Duration = TimeSpan.FromSeconds(1),
        });
        var check = await Plane.CheckConnectionAsync(Ana, "openai", Ct);
        check.Should().BeEquivalentTo(new ConnectionCheckResult("openai", true, false) { ErrorCode = "model.authentication", ModelsFound = 0, Duration = TimeSpan.FromSeconds(1) });

        _administration.GetQuotasAsync(Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new QuotaSnapshot(
            new TenantQuotas { TokensPerDay = 10, CostPerMonth = 5m }, [new QuotaCounter(QuotaKind.TokensPerDay, new DateOnly(2026, 12, 25), 4, null)], DateTimeOffset.UnixEpoch));
        var quotas = await Plane.GetQuotasAsync(Ana, Ct);
        quotas.TokensPerDay.Should().Be(10);
        quotas.CostPerMonth.Should().Be(5m);
        quotas.Used.Should().Equal(new QuotaUsage("TokensPerDay", new DateOnly(2026, 12, 25), 4));

        await Plane.UpdateQuotasAsync(Ana, new ModelQuotas { TokensPerMonth = 7 }, Ct);
        await _administration.Received().UpdateQuotasAsync(Arg.Any<ClaimsPrincipal>(), "acme", Arg.Is<TenantQuotas>(q => q.TokensPerMonth == 7 && q.TokensPerDay == null), Ct);
    }

    [Fact]
    public async Task The_catalogue_is_read_for_the_workspace_and_what_it_does_not_know_is_null()
    {
        _catalogue.ListModelsAsync("acme", "openai", Ct).Returns([Gpt]);
        var models = await Plane.ListModelsAsync(Ana, "openai", Ct);
        models.Should().ContainSingle().Which.Should().BeEquivalentTo(new ModelInfo("openai/gpt", "Chat")
        {
            Capabilities = ["Streaming", "Tools"],
            ContextWindow = 128_000,
            MaxOutputTokens = 4_096,
        });

        _catalogue.DescribeAsync("acme", new ModelRef("openai", "gpt"), Ct).Returns(Gpt);
        _catalogue.DescribeAsync("acme", new ModelRef("openai", "gone"), Ct).Returns<ModelDescriptor>(_ => throw new ModelUnknownException("model.unknown", "gone"));
        (await Plane.DescribeAsync(Ana, "openai/gpt", Ct))!.Reference.Should().Be("openai/gpt");
        (await Plane.DescribeAsync(Ana, "openai/gone", Ct)).Should().BeNull();
        (await Plane.DescribeAsync(Ana, "not a reference", Ct)).Should().BeNull();

        _catalogue.EstimateCost(Gpt, 100, 50).Returns(0.25m);
        (await Plane.EstimateCostAsync(Ana, "openai/gpt", 100, 50, Ct)).Should().Be(0.25m);
        (await Plane.EstimateCostAsync(Ana, "openai/gone", 1, 1, Ct)).Should().BeNull();
        (await Plane.EstimateCostAsync(Ana, "nothing", 1, 1, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_target_resolves_to_its_route_or_to_nothing()
    {
        _catalogue.ResolveAsync("acme", new ModelTarget.Route("fast"), Arg.Any<IReadOnlyList<ModelRef>>(), Ct).Returns(new ResolvedRoute([Gpt]));
        _catalogue.ResolveAsync("acme", new ModelTarget.Route("none"), Arg.Any<IReadOnlyList<ModelRef>>(), Ct)
            .Returns<ResolvedRoute>(_ => throw new ModelUnknownException("route.unknown", "none"));
        (await Plane.ResolveAsync(Ana, "route:fast", Ct))!.Models.Select(m => m.Reference).Should().Equal("openai/gpt");
        (await Plane.ResolveAsync(Ana, "route:none", Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Usage_is_summed_for_the_workspace_or_every_workspace_and_an_unpriced_cost_is_null()
    {
        var sums = new[]
        {
            new UsageSum { Group = new Dictionary<UsageDimension, string> { [UsageDimension.Model] = "gpt" }, Calls = 2, InputTokens = 10, OutputTokens = 5, Cost = 1m, Currency = "USD" },
            new UsageSum { Group = new Dictionary<UsageDimension, string> { [UsageDimension.Model] = "local" }, Calls = 1, Cost = 0m, UnpricedCalls = 1 },
            new UsageSum { Group = new Dictionary<UsageDimension, string> { [UsageDimension.Model] = "mixed" }, Calls = 3, Cost = 0.5m, UnpricedCalls = 1, Currency = "USD" },
        };
        _usage.SumAsync(Arg.Any<ClaimsPrincipal>(), "acme", Arg.Any<UsageSumQuery>(), Ct).Returns(sums);
        _usage.SumAllTenantsAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<UsageSumQuery>(), Ct).Returns(sums[..1]);
        var request = new UsageSumRequest { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch.AddDays(1), GroupBy = ["model"], RunId = "run_1" };

        var rows = await Plane.SumUsageAsync(Ana, request, Ct);
        rows.Should().HaveCount(3);
        rows[0].Group.Should().Contain("Model", "gpt");
        rows[0].Cost.Should().Be(1m);
        rows[0].PricedCost.Should().Be(1m);
        rows[1].Cost.Should().BeNull();

        // T11.3: the gateway's known part of a group with unpriced calls is kept apart, and the cost stays unknown.
        (rows[2].Cost, rows[2].PricedCost, rows[2].UnpricedCalls).Should().Be((null, 0.5m, 1L));
        await _usage.Received().SumAsync(Arg.Any<ClaimsPrincipal>(), "acme",
            Arg.Is<UsageSumQuery>(q => q.GroupBy.SequenceEqual(new[] { UsageDimension.Model }) && q.Filter.Tags.RunId == "run_1"), Ct);

        (await Plane.SumUsageAsync(Ana, request with { AllWorkspaces = true }, Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task Usage_records_are_read_a_page_at_a_time()
    {
        _usage.QueryAsync(Arg.Any<ClaimsPrincipal>(), "acme", Arg.Any<UsageQuery>(), Ct).Returns(new UsagePage([
            new UsageRecord
            {
                Id = "u1", Tenant = "acme", Kind = ModelKind.Chat, Connection = "openai", Provider = "openai", Model = "gpt", Outcome = UsageOutcome.Succeeded,
                Attempts = 1, Duration = TimeSpan.FromSeconds(2), OccurredAt = DateTimeOffset.UnixEpoch, Feature = "studio.playground", Lane = ModelLane.Interactive,
                InputTokens = 3, OutputTokens = 4, Tags = new ModelCallTags { RunId = "run_1" },
            },
        ], "next"));
        var page = await Plane.QueryUsageAsync(Ana, new UsageQueryRequest { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch, PageSize = 10, Cursor = "c" }, Ct);
        page.NextCursor.Should().Be("next");
        page.Records.Should().ContainSingle().Which.Should().BeEquivalentTo(new UsageRecordView("u1", "Chat", "openai", "gpt")
        {
            InputTokens = 3,
            OutputTokens = 4,
            Outcome = "Succeeded",
            Feature = "studio.playground",
            OccurredAt = DateTimeOffset.UnixEpoch,
            Duration = TimeSpan.FromSeconds(2),
            RunId = "run_1",
        });
        await _usage.Received().QueryAsync(Arg.Any<ClaimsPrincipal>(), "acme", Arg.Is<UsageQuery>(q => q.PageSize == 10 && q.Cursor == "c" && q.Filter.Tags == ModelCallTags.None), Ct);
    }

    [Fact]
    public async Task A_chat_client_is_asked_for_with_the_workspace_the_target_and_the_tags()
    {
        var client = Substitute.For<IChatClient>();
        _gateway.GetChatClientAsync(Arg.Any<ModelRequest>(), Ct).Returns(client);
        var tags = new ModelTags { RunId = "run_1", Agent = "helper", Background = true, Extra = new Dictionary<string, string> { ["node"] = "n1" } };
        (await Plane.GetChatClientAsync(Ana, "default:chat", "studio.run", tags, Ct)).Should().BeSameAs(client);
        await _gateway.Received().GetChatClientAsync(Arg.Is<ModelRequest>(r =>
            r.Tenant == "acme" && r.Target == new ModelTarget.Default(ModelKind.Chat) && r.Use.Feature == "studio.run" && r.Use.Lane == ModelLane.Background
            && r.Use.Tags.RunId == "run_1" && r.Use.Tags.Agent == "helper" && r.Use.Tags.Extra["node"] == "n1"), Ct);
    }

    [Fact]
    public async Task A_tenant_is_deleted_with_a_report_and_exported_to_the_stream()
    {
        _administration.DeleteTenantAsync(Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new TenantDeletion(2, new UsageRemoval(10, 3, 1)));
        var report = await Plane.DeleteTenantAsync(Ana, Ct);
        report.Component.Should().Be(ComponentPermissions.Gateway);
        report.Removed.Should().Contain("settingsVersions", 2).And.Contain("usageRecords", 10).And.Contain("usageDailyRows", 3).And.Contain("quotaCounters", 1);

        using var stream = new MemoryStream();
        await Plane.ExportTenantAsync(Ana, stream, Ct);
        await _administration.Received().ExportTenantAsync(Arg.Any<ClaimsPrincipal>(), "acme", stream, Ct);
    }

    [Fact]
    public async Task A_refusal_of_the_gateway_is_translated()
    {
        _administration.GetQuotasAsync(Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns<QuotaSnapshot>(_ => throw new GatewayForbiddenException(GatewayPermissions.SettingsRead));
        await FluentActions.Awaiting(async () => await Plane.GetQuotasAsync(Ana, Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        _ = new GatewayUsageFilter { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch };
    }
}
