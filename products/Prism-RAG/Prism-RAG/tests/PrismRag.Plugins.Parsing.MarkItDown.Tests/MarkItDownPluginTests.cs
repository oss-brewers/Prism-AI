using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Parsing.MarkItDown.Tests;

[Trait("Category", "Unit")]
public sealed class MarkItDownPluginTests
{
    private static ServiceProvider Provider(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Prism:Rag:Plugins:Load:Enabled:0"] = MarkItDownPlugin.PluginId };
        foreach (var (key, value) in settings)
        {
            values[$"Prism:Rag:Plugins:Catalogue:{MarkItDownPlugin.PluginId}:{key}"] = value;
        }

        var services = new ServiceCollection();
        services.AddPrismRagPlugins(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new Environment(), PluginCatalog.FromAssemblies(typeof(MarkItDownPlugin).Assembly));

        // After the host, whose blob store is the one its settings select.
        services.AddSingleton<IBlobStore>(new InMemoryBlobStore());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Without_a_program_or_a_server__the_parser_is_listed_as_unavailable_and_reads_nothing()
    {
        using var provider = Provider();

        var parser = provider.GetServices<IDocumentParser>().Should().ContainSingle().Which.Should().BeOfType<MarkItDownParser>().Which;
        var read = () => parser.ParseAsync(null!, new Progress<StageProgress>(), TestContext.Current.CancellationToken);

        parser.Availability.IsAvailable.Should().BeFalse();
        parser.Availability.Reason.Should().Contain("ExecutablePath");
        parser.CanParse(new SourceFileInfo("handbook.docx", "docx", 10), new ParserOptions()).Should().BeFalse();
        await read.Should().ThrowAsync<PermanentPortException>();
        new MarkItDownPlugin().Manifest.Implements.Should().Equal(PortId.DocumentParser);
    }

    [Fact]
    public void With_the_program__the_parser_reads_the_formats_configured()
    {
        using var provider = Provider(("ExecutablePath", Path.Combine(AppContext.BaseDirectory, "markitdown")), ("ExtractImages", "true"));

        var parser = provider.GetServices<IDocumentParser>().Should().ContainSingle().Which.Should().BeOfType<MarkItDownParser>().Which;

        parser.Availability.IsAvailable.Should().BeTrue();
        parser.Descriptor.Formats.Should().Contain("docx");
        parser.CanParse(new SourceFileInfo("handbook.docx", "docx", 10), new ParserOptions()).Should().BeTrue();
    }

    [Fact]
    public void With_a_server__the_parser_reads_through_it()
    {
        using var provider = Provider(("McpEndpoint", "http://localhost:3001/mcp"));

        provider.GetServices<IDocumentParser>().Should().ContainSingle().Which.Should().BeOfType<MarkItDownParser>().Which.Availability.IsAvailable.Should().BeTrue();
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Parsing.MarkItDown.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
