using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Email;
using PrismRag.Plugins.Parsing.Media;
using PrismRag.Plugins.Parsing.Office;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Plugins.Parsing.Web;
using PrismRag.Testing.Plugins;

namespace PrismRag.Parity.Tests.Infrastructure;

/// <summary>
/// The parsers and chunkers of the built-in pipelines, registered by their own plugins in the order the hosts enable them
/// (text, web, office, PDF, email, media, then the chunkers), over an in-memory blob store and a fixed clock. No
/// configuration is given, so every plugin keeps its defaults. A scripted layout analyser stands for the model pack that
/// recognises the text of an image.
/// </summary>
internal sealed class PluginCatalogue : IDisposable
{
    /// <summary>The instant every clock of the suite shows.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _provider;

    public PluginCatalogue()
    {
        var services = new ServiceCollection();
        var clock = new FakeTimeProvider(Now);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IBlobStore>(Blobs = new InMemoryBlobStore(clock));
        services.AddSingleton<ILayoutAnalyzer>(new ScriptedLayoutAnalyzer());
        var builder = new CataloguePluginBuilder(services);
        foreach (IPrismRagPlugin plugin in new IPrismRagPlugin[] { new ParsingTextPlugin(), new ParsingWebPlugin(), new ParsingOfficePlugin(), new ParsingPdfPlugin(), new ParsingEmailPlugin(), new ParsingMediaPlugin(), new ChunkingPlugin() })
        {
            plugin.Register(builder);
        }

        _provider = services.BuildServiceProvider();
    }

    /// <summary>Where the parsers store the images they find.</summary>
    public InMemoryBlobStore Blobs { get; }

    /// <summary>The parsers, in the order they were registered.</summary>
    public IReadOnlyList<IDocumentParser> Parsers => [.. _provider.GetServices<IDocumentParser>()];

    /// <summary>The chunkers.</summary>
    public IReadOnlyList<IChunker> Chunkers => [.. _provider.GetServices<IChunker>()];

    public void Dispose() => _provider.Dispose();

    /// <summary>What a plugin registers through, for the catalogue ports alone; an infrastructure port is not wanted here.</summary>
    private sealed class CataloguePluginBuilder(IServiceCollection services) : IPluginBuilder
    {
        public IServiceCollection Services { get; } = services;

        public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

        public IHostEnvironment Environment { get; } = new TestEnvironment();

        public IPluginBuilder AddSearchIndexProvider<T>(string key)
            where T : class, ISearchIndexProvider => throw Unwanted();

        public IPluginBuilder AddBlobStore<T>(string key)
            where T : class, IBlobStore => throw Unwanted();

        public IPluginBuilder AddJobQueue<T>(string key)
            where T : class, IJobQueue => throw Unwanted();

        public IPluginBuilder AddEventBus<T>(string key)
            where T : class, IEventBus => throw Unwanted();

        public IPluginBuilder AddLeaseProvider<T>(string key)
            where T : class, ILeaseProvider => throw Unwanted();

        public IPluginBuilder AddSecretStore<T>(string key)
            where T : class, ISecretStore => throw Unwanted();

        public IPluginBuilder AddCodeSandbox<T>(string key)
            where T : class, ICodeSandbox => throw Unwanted();

        public IPluginBuilder AddUsageSink<T>(string key)
            where T : class, IUsageSink => throw Unwanted();

        public IPluginBuilder AddProvider<TPort, TImplementation>(PortId port, string key)
            where TPort : class
            where TImplementation : class, TPort => throw Unwanted();

        public IPluginBuilder AddModelProvider<T>()
            where T : class, IModelProviderPlugin => Add<IModelProviderPlugin, T>();

        public IPluginBuilder AddDocumentParser<T>()
            where T : class, IDocumentParser => Add<IDocumentParser, T>();

        public IPluginBuilder AddLayoutAnalyzer<T>()
            where T : class, ILayoutAnalyzer => Add<ILayoutAnalyzer, T>();

        public IPluginBuilder AddChunker<T>()
            where T : class, IChunker => Add<IChunker, T>();

        public IPluginBuilder AddEnricher<T>()
            where T : class, IChunkEnricher => Add<IChunkEnricher, T>();

        public IPluginBuilder AddKnowledgeCompiler<T>()
            where T : class, IKnowledgeCompiler => Add<IKnowledgeCompiler, T>();

        public IPluginBuilder AddConnector<T>()
            where T : class, IDataSourceConnector => Add<IDataSourceConnector, T>();

        public IPluginBuilder AddChannel<T>()
            where T : class, IChatChannel => Add<IChatChannel, T>();

        public IPluginBuilder AddWebSearch<T>()
            where T : class, IWebSearchProvider => Add<IWebSearchProvider, T>();

        public IPluginBuilder AddTextAnalyzer<T>()
            where T : class, ITextAnalyzer => Add<ITextAnalyzer, T>();

        public IPluginBuilder AddRetrievalStep<T>()
            where T : class, IRetrievalStep => Add<IRetrievalStep, T>();

        public IPluginBuilder AddFusionStrategy<T>()
            where T : class, IFusionStrategy => Add<IFusionStrategy, T>();

        public IPluginBuilder AddHealthCheck<T>(string name)
            where T : class, IHealthCheck => this;

        private static NotSupportedException Unwanted() => new("The parity catalogue holds catalogue ports only.");

        // As the platform's builder adds a catalogue implementation: one of many, once.
        private CataloguePluginBuilder Add<TPort, TImplementation>()
            where TPort : class
            where TImplementation : class, TPort
        {
            Services.TryAddEnumerable(ServiceDescriptor.Singleton<TPort, TImplementation>());
            return this;
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;

        public string ApplicationName { get; set; } = "PrismRag.Parity.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>A layout analyser that reads a fixed line of text on every image, for the Picture pipeline without a model pack.</summary>
internal sealed class ScriptedLayoutAnalyzer : ILayoutAnalyzer
{
    /// <summary>The text it reads.</summary>
    public const string Text = "SHELF B4 - Kelsall Water Filter cartridges - reorder at 10";

    public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "parity.scripted-layout", DisplayName = "Scripted layout analyser" };

    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken) =>
        Task.FromResult(new PageLayout(page.PageIndex, [new LayoutRegion(LayoutRegionKind.Text, new BoundingBox(0, 0, page.Width, page.Height), 1) { ReadingOrder = 0, Text = Text }]));
}

/// <summary>
/// The models a parser may call, scripted: speech is transcribed as the fixed segments given, one call after another, and
/// a vision model is not available.
/// </summary>
internal sealed class ScriptedParserModels(params TranscriptSegment[] segments) : IParserModels
{
    public Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken cancellationToken) =>
        Task.FromResult<ISpeechToText>(new ScriptedSpeech(segments));

    public Task<IChatClient> GetVisionChatClientAsync(string? model, CancellationToken cancellationToken) =>
        throw new Abstractions.Errors.PermanentPortException("The parity suite has no vision model.");

    private sealed class ScriptedSpeech(IReadOnlyList<TranscriptSegment> segments) : ISpeechToText
    {
        public Task<Transcript> TranscribeAsync(Stream audio, PrismRag.Abstractions.Models.TranscriptionOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Transcript(string.Join(' ', segments.Select(segment => segment.Text)), "en", segments.Count > 0 ? segments[^1].End : TimeSpan.Zero, segments));
    }
}
