using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Gateway.Stores.PostgreSql;
using PrismRag.Infrastructure.Models;

namespace PrismRag.Infrastructure.Tests.Models;

/// <summary>The gateway's PostgreSQL stores as the model path registers them (C2.3, C7.4): transport and role.</summary>
[Trait("Category", "Unit")]
public sealed class ModelPathRegistrationTests
{
    private const string Platform = "Host=postgres;Database=prismrag;Username=prism_rag_owner";

    [Fact]
    public void On_Prism_RAGs_own_connection__the_gateway_takes_Prism_RAGs_transport_policy__and_does_not_refuse_it()
    {
        var options = StoreOptions(new() { ["ConnectionStrings:prismrag"] = Platform });

        options.AllowInsecureTransport.Should().BeTrue();
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(options.ConnectionString);
        connection.Host.Should().Be("postgres");
        connection.Options.Should().Be("-c role=prism_gateway_app", "the gateway's sessions start in its application role, which cannot bypass row-level security");
    }

    [Fact]
    public void The_gateways_role__joins_options_the_connection_already_has()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(ModelPathRegistration.InGatewayRole(Platform + ";Options=-c statement_timeout=5000"));

        connection.Options.Should().Be("-c statement_timeout=5000 -c role=prism_gateway_app");
    }

    [Fact]
    public void A_database_given_to_the_gateway_alone__keeps_its_check_of_TLS()
    {
        var options = StoreOptions(new()
        {
            ["ConnectionStrings:prismrag"] = Platform,
            ["Prism:Gateway:Stores:PostgreSql:ConnectionString"] = "Host=gateway-db;Database=gateway;Username=gateway",
        });

        options.AllowInsecureTransport.Should().BeFalse();
        options.ConnectionString.Should().Be("Host=gateway-db;Database=gateway;Username=gateway", "a database given to the gateway is taken as given");
    }

    [Fact]
    public void An_operator_who_sets_the_check__is_heard__on_Prism_RAGs_connection_too()
    {
        var options = StoreOptions(new()
        {
            ["ConnectionStrings:prismrag"] = Platform,
            ["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "false",
        });

        options.AllowInsecureTransport.Should().BeFalse();
    }

    // The options as the registered configuration gives them, before the gateway's validation, which would refuse a
    // connection string without TLS where the check is kept.
    private static PostgreSqlStoreOptions StoreOptions(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration);
        services.AddPrismRagModelPath(configuration);
        using var provider = services.BuildServiceProvider();
        var options = new PostgreSqlStoreOptions();
        foreach (var configure in provider.GetServices<IConfigureOptions<PostgreSqlStoreOptions>>())
        {
            configure.Configure(options);
        }

        return options;
    }
}
