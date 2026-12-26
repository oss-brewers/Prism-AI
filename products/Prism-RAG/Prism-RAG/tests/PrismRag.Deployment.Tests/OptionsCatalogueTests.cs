namespace PrismRag.Deployment.Tests;

/// <summary>
/// The options catalogue is built from the hosts' code and holds the keys a deployment sets; <c>./build.ps1 deploy-assets</c>
/// asks for it to be written for operators (<c>PRISM_RAG_OPTIONS_CATALOGUE</c>, a file to write).
/// </summary>
public sealed class OptionsCatalogueTests
{
    [Theory]
    [InlineData("Prism__Rag__Host__Roles", "Prism:Rag:Host:Roles")]
    [InlineData("Prism__Rag__Jobs__Queues__ingestion__Concurrency", "Prism:Rag:Jobs:Queues:*:Concurrency")]
    [InlineData("Prism__Rag__ParserHost__PoolSize", "Prism:Rag:ParserHost:PoolSize")]
    [InlineData("Prism__Rag__Plugins__Load__Enabled__12", "Prism:Rag:Plugins:Load:Enabled:*")]
    [InlineData("Prism__Rag__Plugins__BlobStore__Provider", "Prism:Rag:Plugins:BlobStore:Provider")]
    [InlineData("Prism__Rag__Plugins__Catalogue__storage.s3__SecretAccessKeyFile", "Prism:Rag:Plugins:Catalogue:storage.s3:SecretAccessKeyFile")]
    [InlineData("Prism__Rag__Plugins__SearchIndex__Options__Endpoint", "Prism:Rag:Plugins:SearchIndex:Options:Endpoint")]
    [InlineData("Prism__Rag__Database__PasswordFile", "Prism:Rag:Database:PasswordFile")]
    [InlineData("Prism__Rag__Security__KeyEncryptionKeyFile", "Prism:Rag:Security:KeyEncryptionKeyFile")]
    [InlineData("Prism__Rag__Identity__Registration", "Prism:Rag:Identity:Registration")]
    [InlineData("Prism__Rag__ForwardedHeaders__KnownNetworks__0", "Prism:Rag:ForwardedHeaders:KnownNetworks:*")]
    [InlineData("Sandbox__MaxConcurrent", "Sandbox:MaxConcurrent")]
    public void A_key_the_hosts_read__is_in_the_catalogue(string variable, string key)
    {
        var entry = OptionsCatalogue.Current.Find(variable);

        entry.Should().NotBeNull($"{variable} is read by a host");
        entry!.Key.Should().Be(key);
    }

    [Theory]
    [InlineData("Prism__Rag__Host__Rolez")]
    [InlineData("Prism__Rag__Plugins__Catalogue__storage.s3__SecretKeyFile")]
    [InlineData("Prism__Rag__Plugins__DocumentParser__Options__Root")]
    [InlineData("Prism__Rag__Jobs__Queues__Concurrency")]
    public void A_key_no_host_reads__is_not(string variable)
    {
        OptionsCatalogue.Current.Find(variable).Should().BeNull();
    }

    [Fact]
    public void Every_plugin_with_settings__and_every_infrastructure_port__has_its_keys()
    {
        var keys = OptionsCatalogue.Current.Entries.Select(entry => entry.Key).ToArray();

        keys.Should().Contain(["Prism:Rag:Plugins:Cache:Provider", "Prism:Rag:Plugins:WorkflowHost:Provider", "Prism:Rag:Plugins:Catalogue:queue.nats:Url", "Prism:Rag:Plugins:Catalogue:layout.onnx:ModelsDirectory"]);
        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_catalogue__is_written_where_the_build_asks()
    {
        var json = OptionsCatalogue.Current.ToJson();
        if (Environment.GetEnvironmentVariable("PRISM_RAG_OPTIONS_CATALOGUE") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, json);
        }

        json.Should().Contain("\"Prism:Rag:Host:Roles\"");
    }
}
