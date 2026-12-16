using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PrismRag.Channels.Application;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Testing.ApiHost;

namespace PrismRag.Channels.Tests;

/// <summary>The module's database model against its migrations: every table, column, length and index.</summary>
[Trait("Category", "Unit")]
public sealed class ChannelModelTests
{
    [Fact]
    public async Task The_model__matches_its_last_migration()
    {
        await using var context = ModuleContexts.Channels("Host=localhost;Database=never_opened");

        context.Database.HasPendingModelChanges().Should().BeFalse("a change of the model needs a migration");
    }
}

/// <summary>What the module puts in the host: its routes as the API description has them, the audit of its changes, and its service.</summary>
[Trait("Category", "Component")]
public sealed class ChannelContractTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    [Fact]
    public void The_routes__are_those_of_the_api_description()
    {
        ModuleRoutes.Mapped(host.Host, "Channels").Should().HaveCount(11).And.Equal(ModuleRoutes.Described("Channels"));
    }

    [Fact]
    public void Every_change_of_a_channel__is_audited_under_a_name_of_its_own()
    {
        ModuleRoutes.Audited(host.Host, "Channels").Should().Equal(
            "CreateChannel: channel.create of channel",
            "DeleteChannel: channel.delete of channel",
            "DisableChannel: channel.disable of channel",
            "EnableChannel: channel.enable of channel",
            "UpdateChannel: channel.update of channel");
    }

    [Fact]
    public void The_runtime__is_a_service_of_the_host__with_the_settings_it_was_given()
    {
        var services = host.Host.App.Services;

        services.GetServices<IHostedService>().OfType<ChannelRuntimeService>().Should().ContainSingle();
        services.GetRequiredService<IOptions<ChannelRuntimeOptions>>().Value.Lease.Should().Be(TimeSpan.FromSeconds(47));
    }
}
