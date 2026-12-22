namespace PrismRag.Deployment.Tests;

/// <summary>
/// The options catalogue is built from the hosts' code and holds the keys a deployment sets; <c>./build.ps1 deploy-assets</c>
/// asks for it to be written for operators (<c>PRISMRAG_OPTIONS_CATALOGUE</c>, a file to write).
/// </summary>
public sealed class OptionsCatalogueTests
{
    [Theory]
    [InlineData("PrismRag__Host__Roles", "PrismRag:Host:Roles")]
    [InlineData("PrismRag__Jobs__Queues__ingestion__Concurrency", "PrismRag:Jobs:Queues:*:Concurrency")]
    [InlineData("PrismRag__ParserHost__PoolSize", "PrismRag:ParserHost:PoolSize")]
    [InlineData("PrismRag__Plugins__Load__Enabled__12", "PrismRag:Plugins:Load:Enabled:*")]
    [InlineData("PrismRag__Plugins__BlobStore__Provider", "PrismRag:Plugins:BlobStore:Provider")]
    [InlineData("PrismRag__Plugins__Catalogue__storage.s3__SecretAccessKeyFile", "PrismRag:Plugins:Catalogue:storage.s3:SecretAccessKeyFile")]
    [InlineData("PrismRag__Plugins__SearchIndex__Options__Endpoint", "PrismRag:Plugins:SearchIndex:Options:Endpoint")]
    [InlineData("PrismRag__Database__PasswordFile", "PrismRag:Database:PasswordFile")]
    [InlineData("PrismRag__Security__KeyEncryptionKeyFile", "PrismRag:Security:KeyEncryptionKeyFile")]
    [InlineData("PrismRag__Identity__Registration", "PrismRag:Identity:Registration")]
    [InlineData("PrismRag__ForwardedHeaders__KnownNetworks__0", "PrismRag:ForwardedHeaders:KnownNetworks:*")]
    [InlineData("Sandbox__MaxConcurrent", "Sandbox:MaxConcurrent")]
    public void A_key_the_hosts_read__is_in_the_catalogue(string variable, string key)
    {
        var entry = OptionsCatalogue.Current.Find(variable);

        entry.Should().NotBeNull($"{variable} is read by a host");
        entry!.Key.Should().Be(key);
    }

    [Theory]
    [InlineData("PrismRag__Host__Rolez")]
    [InlineData("PrismRag__Plugins__Catalogue__storage.s3__SecretKeyFile")]
    [InlineData("PrismRag__Plugins__DocumentParser__Options__Root")]
    [InlineData("PrismRag__Jobs__Queues__Concurrency")]
    public void A_key_no_host_reads__is_not(string variable)
    {
        OptionsCatalogue.Current.Find(variable).Should().BeNull();
    }

    [Fact]
    public void Every_plugin_with_settings__and_every_infrastructure_port__has_its_keys()
    {
        var keys = OptionsCatalogue.Current.Entries.Select(entry => entry.Key).ToArray();

        keys.Should().Contain(["PrismRag:Plugins:Cache:Provider", "PrismRag:Plugins:WorkflowHost:Provider", "PrismRag:Plugins:Catalogue:queue.nats:Url", "PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory"]);
        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_catalogue__is_written_where_the_build_asks()
    {
        var json = OptionsCatalogue.Current.ToJson();
        if (Environment.GetEnvironmentVariable("PRISMRAG_OPTIONS_CATALOGUE") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, json);
        }

        json.Should().Contain("\"PrismRag:Host:Roles\"");
    }
}
