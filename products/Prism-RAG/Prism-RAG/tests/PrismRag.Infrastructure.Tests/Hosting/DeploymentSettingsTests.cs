using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Npgsql;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;

namespace PrismRag.Infrastructure.Tests.Hosting;

/// <summary>A container's settings, given as parts and files, as the settings the hosts read (implementation document 13, section 6).</summary>
[Trait("Category", "Unit")]
public sealed class DeploymentSettingsTests : IDisposable
{
    private readonly DirectoryInfo _secrets = Directory.CreateTempSubdirectory("prismrag-secrets-");

    public void Dispose() => _secrets.Delete(recursive: true);

    private string Secret(string name, string value)
    {
        var path = Path.Combine(_secrets.FullName, name);
        File.WriteAllText(path, value);
        return path;
    }

    private static IConfigurationRoot Configuration(Dictionary<string, string?> settings) => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    [Fact]
    public void The_database_as_parts__becomes_the_connection_string__with_the_password_from_its_file__and_the_plugins_get_it()
    {
        var derived = DeploymentSettings.Derive(Configuration(new()
        {
            ["Prism:Rag:Database:Host"] = "postgres",
            ["Prism:Rag:Database:Name"] = "prismrag",
            ["Prism:Rag:Database:OwnerUser"] = "prismrag_owner",
            ["Prism:Rag:Database:PasswordFile"] = Secret("postgres_password", "s3cret pass\n"),
            ["Prism:Rag:Plugins:SearchIndex:Options:ConnectionString"] = "Host=search",
        }));

        var connection = new NpgsqlConnectionStringBuilder(derived["ConnectionStrings:prismrag"]);
        connection.Host.Should().Be("postgres");
        connection.Port.Should().Be(5432);
        connection.Database.Should().Be("prismrag");
        connection.Username.Should().Be("prismrag_owner");
        connection.Password.Should().Be("s3cret pass", "the line break an editor adds is not part of the secret");
        connection.GssEncryptionMode.Should().Be(GssEncryptionMode.Disable, "the images have no Kerberos library, and trying it logs an error at every start (D-R1-99)");
        derived["Prism:Rag:Plugins:JobQueue:Options:ConnectionString"].Should().Be(derived["ConnectionStrings:prismrag"]);
        derived["Prism:Rag:Plugins:SecretStore:Options:ConnectionString"].Should().Be(derived["ConnectionStrings:prismrag"]);
        derived.Should().NotContainKey("Prism:Rag:Plugins:SearchIndex:Options:ConnectionString", "a plugin's own database wins");
    }

    [Fact]
    public void A_database_provider_of_mysql__is_refused__since_postgresql_is_the_only_store()
    {
        var derive = () => DeploymentSettings.Derive(Configuration(new()
        {
            ["Prism:Rag:Database:Provider"] = "MySql",
            ["Prism:Rag:Database:Host"] = "mysql",
        }));

        derive.Should().Throw<InvalidOperationException>().WithMessage("*no longer supported*");
    }

    [Fact]
    public void A_connection_string_given_directly__wins__and_the_plugins_keep_their_own_settings()
    {
        var derived = DeploymentSettings.Derive(Configuration(new()
        {
            ["ConnectionStrings:prismrag"] = "Host=given",
            ["Prism:Rag:Database:Host"] = "postgres",
            ["Prism:Rag:Database:Port"] = "6543",
        }));

        derived.Should().BeEmpty();
    }

    [Fact]
    public void The_key_encryption_key__the_bootstrap_token__the_public_URL_and_the_telemetry_endpoint__become_the_settings_that_read_them()
    {
        var derived = DeploymentSettings.Derive(Configuration(new()
        {
            [DeploymentSettings.KeyEncryptionKeyFile] = Secret("key_encryption_key", "a2V5"),
            [DeploymentSettings.BootstrapTokenFile] = Secret("bootstrap_token", "token-1"),
            [DeploymentSettings.PublicUrl] = "https://rag.example.com",
            [DeploymentSettings.OtlpEndpoint] = "http://collector:4317",
        }));

        derived.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:SecretStore:Options:KeyEncryption"] = "Key",
            ["Prism:Rag:Plugins:SecretStore:Options:Key"] = "a2V5",
            ["Prism:Rag:Identity:DataProtection:KeyEncryption"] = "Key",
            ["Prism:Rag:Identity:DataProtection:Key"] = "a2V5",
            ["Prism:Rag:Identity:BootstrapCode"] = "token-1",
            ["Prism:Rag:Identity:PublicBaseUrl"] = "https://rag.example.com",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://collector:4317",
        });
    }

    [Fact]
    public void Settings_given_directly__are_not_replaced()
    {
        var derived = DeploymentSettings.Derive(Configuration(new()
        {
            [DeploymentSettings.KeyEncryptionKeyFile] = Secret("key_encryption_key", "a2V5"),
            ["Prism:Rag:Plugins:SecretStore:Options:Key"] = "Z2l2ZW4=",
            ["Prism:Rag:Identity:DataProtection:Key"] = "Z2l2ZW4=",
            [DeploymentSettings.BootstrapTokenFile] = Secret("bootstrap_token", "token-1"),
            ["Prism:Rag:Identity:BootstrapCode"] = "given",
            [DeploymentSettings.PublicUrl] = "https://rag.example.com",
            ["Prism:Rag:Identity:PublicBaseUrl"] = "https://given.example.com",
            [DeploymentSettings.OtlpEndpoint] = "http://collector:4317",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://given:4317",
        }));

        derived.Should().BeEmpty();
    }

    [Fact]
    public void The_hosts_key_ring__given_a_certificate_of_its_own__is_not_given_the_key_encryption_key()
    {
        var derived = DeploymentSettings.Derive(Configuration(new()
        {
            [DeploymentSettings.KeyEncryptionKeyFile] = Secret("key_encryption_key", "a2V5"),
            ["Prism:Rag:Identity:DataProtection:KeyEncryption"] = "Certificate",
        }));

        derived.Keys.Should().BeEquivalentTo("Prism:Rag:Plugins:SecretStore:Options:KeyEncryption", "Prism:Rag:Plugins:SecretStore:Options:Key");
    }

    [Fact]
    public void A_secret_file_that_is_missing_or_empty__stops_the_host_with_the_setting_named()
    {
        var missing = Configuration(new() { [DeploymentSettings.BootstrapTokenFile] = Path.Combine(_secrets.FullName, "none") });
        var empty = Configuration(new() { [DeploymentSettings.KeyEncryptionKeyFile] = Secret("empty", "  \n") });

        FluentActions.Invoking(() => DeploymentSettings.Derive(missing)).Should().Throw<InvalidOperationException>().WithMessage("*Prism:Rag:Security:BootstrapTokenFile*does not exist*");
        FluentActions.Invoking(() => DeploymentSettings.Derive(empty)).Should().Throw<InvalidOperationException>().WithMessage("*empty*");
    }

    [Fact]
    public void A_host_configuration__takes_the_derived_settings()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { [DeploymentSettings.BootstrapTokenFile] = Secret("bootstrap_token", "token-2") });

        configuration.AddDeploymentSettings();
        var bare = new ConfigurationManager();
        var sources = bare.Sources.Count;
        bare.AddDeploymentSettings().Sources.Should().HaveCount(sources, "nothing is added without deployment settings");

        configuration["Prism:Rag:Identity:BootstrapCode"].Should().Be("token-2");
    }

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "false", false)]
    [InlineData("Production", "true", true)]
    [InlineData("Production", "True", true)]
    public void Plain_HTTP__is_allowed_in_development__or_where_the_deployment_says_so(string environment, string? setting, bool allowed)
    {
        var configuration = Configuration(new() { [RequestProtection.AllowPlainHttpSetting] = setting });
        var host = new HostingEnvironment { EnvironmentName = environment };

        RequestProtection.AllowsPlainHttp(configuration, host).Should().Be(allowed);
    }
}
