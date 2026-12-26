using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Parsing;
using PrismRag.Testing.Plugins;

namespace PrismRag.ParserHost.Tests;

[Trait("Category", "Unit")]
public sealed class ParserHostApplicationTests
{
    [Fact]
    public async Task The_program__loads_the_plugins_it_is_told_to__and_serves_until_its_input_ends()
    {
        var toChild = new Pipe();
        var fromChild = new Pipe();

        var run = ParserHostApplication.RunAsync(["--Prism:Rag:Plugins:Load:Enabled:0=parsing.text"], toChild.Reader.AsStream(), fromChild.Writer.AsStream(), TestContext.Current.CancellationToken);
        var ready = ParserHostProtocol.CheckHandshake(await new ParserHostFrameReader(fromChild.Reader.AsStream()).ReadAsync(TestContext.Current.CancellationToken));
        await toChild.Writer.CompleteAsync();

        ready.Parsers.Should().NotBeEmpty();
        (await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Should().Be(ParserHostExitCodes.Stopped);
    }

    [Fact]
    public async Task A_plugin_that_cannot_be_loaded__ends_the_program_with_the_configuration_exit_code()
    {
        var code = await ParserHostApplication.RunAsync(["--Prism:Rag:Plugins:Load:Enabled:0=no.such.plugin"], new MemoryStream(), new MemoryStream(), TestContext.Current.CancellationToken);

        code.Should().Be(ParserHostExitCodes.Configuration);
    }
}

/// <summary>
/// Real parser host processes running the faulty parser fixture, supervised as a worker supervises them (FR-PARSE-040,
/// exit criterion 4 of Phase 5): a crash, a hang and a memory blow-up each cost the process, never the caller.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ParserHostProcessTests : IDisposable
{
    private readonly FaultyParserInstallation _fixture = FaultyParserInstallation.Install();
    private readonly string _temporary = Directory.CreateTempSubdirectory("prismrag-host-").FullName;
    private readonly InMemoryBlobStore _blobs = new();
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly DocumentId _document = DocumentId.New();

    public void Dispose()
    {
        _fixture.Dispose();
        Directory.Delete(_temporary, recursive: true);
    }

    private ParserHostOptions Options(ParserHostOptions? overrides = null) => (overrides ?? new ParserHostOptions()) with
    {
        TemporaryDirectory = _temporary,
        Plugins = [FaultyParserInstallation.PluginId],
        PoolSize = 1,
    };

    private (ParserHostProcessFactory Factory, ParserHostOptions Options) Factory(ParserHostOptions? overrides = null)
    {
        var options = Options(overrides);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(_fixture.Settings()).Build();
        var environment = new TestEnvironment(AppContext.BaseDirectory);
        var factory = new ParserHostProcessFactory(
            () => ParserHostLaunchSettings.Create(options, configuration, environment, null, [], new ParserHostLocation(AppContext.BaseDirectory, Environment.ProcessPath, null)),
            options,
            TimeProvider.System,
            NullLogger<ParserHostProcess>.Instance);
        return (factory, options);
    }

    private (OutOfProcessParser Parser, ParserHostPool Pool) Parser(ParserHostOptions? overrides = null)
    {
        var (factory, options) = Factory(overrides);
        var pool = new ParserHostPool(factory, options, NullLogger<ParserHostPool>.Instance);
        return (new OutOfProcessParser(new StandIn(), pool, _blobs, new PoisonInputTracker(TimeProvider.System, options), options), pool);
    }

    private ParseRequest Request(string behaviour, string text = "The lighthouse keeper writes his log.") => new()
    {
        Workspace = _workspace,
        Document = _document,
        File = new SourceFileInfo($"{behaviour}.fault", "fault", 100),
        Content = new MemoryStream(Encoding.UTF8.GetBytes($"{behaviour}\n{text}")),
    };

    private static async Task<ParserHostFaultException> FaultOfAsync(Func<Task> parse)
    {
        var failure = (await parse.Should().ThrowExactlyAsync<TransientPortException>()).Which;
        return failure.InnerException.Should().BeOfType<ParserHostFaultException>().Subject;
    }

    private void FolderIsEmpty() => Directory.EnumerateFileSystemEntries(_temporary).Should().BeEmpty("every private folder is removed");

    [Fact]
    public async Task A_parse__round_trips_through_the_process__with_its_progress_and_its_image()
    {
        var (parser, pool) = Parser();
        await using var pooled = pool;
        var reports = new List<StageProgress>();

        var parsed = await parser.ParseAsync(Request("ok"), new Recorder(reports), TestContext.Current.CancellationToken);

        parsed.Blocks.OfType<ParagraphBlock>().Single().Text.Should().Be("The lighthouse keeper writes his log.");
        (await _blobs.HeadAsync(parsed.Images.Single().Key, TestContext.Current.CancellationToken))!.Length.Should().Be(7);
        reports.Should().Equal(new StageProgress("parse", 0.5, "halfway"), new StageProgress("parse", 1.0, "done"));
        pool.Health.Running.Should().Be(1);
        FolderIsEmpty();
    }

    [Fact]
    public async Task A_crash__fails_the_parse_as_transient_with_the_diagnostics__and_the_next_parse_gets_a_new_process()
    {
        var (parser, pool) = Parser();
        await using var pooled = pool;
        var reports = new List<StageProgress>();

        var fault = await FaultOfAsync(() => parser.ParseAsync(Request("crash"), new Recorder(reports), TestContext.Current.CancellationToken));
        var next = await parser.ParseAsync(Request("ok"), new Recorder(reports), TestContext.Current.CancellationToken);

        fault.Reason.Should().Be(ParserHostFaultReason.Crashed);
        fault.Message.Should().Contain("exited with code");
        fault.Diagnostics.Should().Contain("fixture: the native library failed at page 3");
        next.Blocks.Should().NotBeEmpty();
        FolderIsEmpty();
    }

    [Fact]
    public async Task The_same_input_crashing_twice__fails_the_parse_as_permanent()
    {
        var (parser, pool) = Parser();
        await using var pooled = pool;
        var reports = new List<StageProgress>();

        await FaultOfAsync(() => parser.ParseAsync(Request("crash"), new Recorder(reports), TestContext.Current.CancellationToken));
        var second = async () => await parser.ParseAsync(Request("crash"), new Recorder(reports), TestContext.Current.CancellationToken);

        await second.Should().ThrowExactlyAsync<PermanentPortException>().WithMessage("*failed on it twice*");
        FolderIsEmpty();
    }

    [Fact]
    public async Task A_hang_beyond_the_time_limit__kills_the_process()
    {
        var (parser, pool) = Parser(new ParserHostOptions { TimeLimit = TimeSpan.FromSeconds(3) });
        await using var pooled = pool;

        var fault = await FaultOfAsync(() => parser.ParseAsync(Request("hang"), new Recorder([]), TestContext.Current.CancellationToken));

        fault.Reason.Should().Be(ParserHostFaultReason.TimeLimit);
        fault.Message.Should().Contain("limit of 3 seconds");
        FolderIsEmpty();
    }

    [Fact]
    public async Task Native_memory_beyond_the_limit__kills_the_process()
    {
        var (parser, pool) = Parser(new ParserHostOptions { MemoryLimitMegabytes = 512 });
        await using var pooled = pool;

        var fault = await FaultOfAsync(() => parser.ParseAsync(Request("allocate"), new Recorder([]), TestContext.Current.CancellationToken));

        fault.Reason.Should().Be(ParserHostFaultReason.MemoryLimit);
        fault.Message.Should().Contain("more than the limit of 512 MiB");
        FolderIsEmpty();
    }

    [Fact]
    public async Task Managed_memory_beyond_the_heap_limit__ends_the_process()
    {
        var (parser, pool) = Parser(new ParserHostOptions { MemoryLimitMegabytes = 512 });
        await using var pooled = pool;

        var fault = await FaultOfAsync(() => parser.ParseAsync(Request("oom"), new Recorder([]), TestContext.Current.CancellationToken));

        fault.Reason.Should().BeOneOf(ParserHostFaultReason.Crashed, ParserHostFaultReason.MemoryLimit);
        FolderIsEmpty();
    }

    [Fact]
    public async Task A_cancelled_parse__stops_in_the_process__which_is_kept()
    {
        // The process is started by a first parse, so the cancellation reaches a parse running in it rather than its start,
        // which on a loaded machine took longer than the three seconds; and the grace in which the process must stop is
        // generous, as the case is that it stops when asked, not how quickly a busy machine lets it.
        var (parser, pool) = Parser(new ParserHostOptions { CancellationGrace = TimeSpan.FromMinutes(1) });
        await using var pooled = pool;
        (await parser.ParseAsync(Request("ok"), new Recorder([]), TestContext.Current.CancellationToken)).Blocks.Should().NotBeEmpty();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var parse = async () => await parser.ParseAsync(Request("wait"), new Recorder([]), cancellation.Token);

        await parse.Should().ThrowAsync<OperationCanceledException>();
        pool.Health.Should().BeEquivalentTo(new { Running = 1, Idle = 1 }, "a process that stopped when asked is used again");
        (await parser.ParseAsync(Request("ok"), new Recorder([]), TestContext.Current.CancellationToken)).Blocks.Should().NotBeEmpty();
        FolderIsEmpty();
    }

    [Fact]
    public async Task A_cancelled_parse_that_does_not_stop__kills_the_process_after_the_grace()
    {
        var (parser, pool) = Parser(new ParserHostOptions { CancellationGrace = TimeSpan.FromSeconds(1) });
        await using var pooled = pool;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var parse = async () => await parser.ParseAsync(Request("hang"), new Recorder([]), cancellation.Token);

        await parse.Should().ThrowAsync<OperationCanceledException>();
        pool.Health.Running.Should().Be(0, "a process that does not stop when asked is not used again");
        FolderIsEmpty();
    }

    [Theory]
    [InlineData("transient", typeof(TransientPortException), "The fixture's service is busy.")]
    [InlineData("permanent", typeof(PermanentPortException), "The fixture cannot read this file.")]
    [InlineData("throw", typeof(PermanentPortException), "The file could not be parsed: The fixture broke.")]
    public async Task A_failure_the_parser_reports__keeps_its_kind__and_the_process(string behaviour, Type expected, string message)
    {
        var (parser, pool) = Parser();
        await using var pooled = pool;

        var parse = async () => await parser.ParseAsync(Request(behaviour), new Recorder([]), TestContext.Current.CancellationToken);

        var failure = (await parse.Should().ThrowAsync<PortException>()).Which;
        failure.Should().BeOfType(expected);
        failure.Message.Should().Be(message);
        pool.Health.Idle.Should().Be(1);
        FolderIsEmpty();
    }

    [Fact]
    public async Task A_process__answers_a_ping__and_refuses_an_analyser_it_does_not_have()
    {
        var (factory, _) = Factory();
        await using var child = (ParserHostProcess)await factory.StartAsync(TestContext.Current.CancellationToken);

        var pong = await child.SendAsync(new PingMessage(), null, TestContext.Current.CancellationToken);
        var refused = await child.SendAsync(new AnalyzePageMessage { AnalyzerId = "layout.none", ImagePath = "page.png", OutputDirectory = _temporary }, null, TestContext.Current.CancellationToken);

        child.Ready!.Parsers.Should().Equal(FaultyParserInstallation.ParserId);
        pong.Should().BeOfType<ResultMessage>();
        refused.Should().BeOfType<ErrorMessage>().Which.Kind.Should().Be(ParserHostErrorKind.Permanent);
        child.RequestsServed.Should().Be(1, "a ping is not an operation");
        child.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task A_program_that_does_not_speak_the_protocol__fails_the_start()
    {
        var factory = new ParserHostProcessFactory(() => new ParserHostLaunch("dotnet", ["--info"], new Dictionary<string, string>()), Options(), TimeProvider.System, NullLogger<ParserHostProcess>.Instance);

        var start = async () => await factory.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<ParserHostFaultException>()).Which.Reason.Should().Be(ParserHostFaultReason.StartFailed);
    }

    private sealed class StandIn : IDocumentParser
    {
        public ParserDescriptor Descriptor { get; } = new() { Id = FaultyParserInstallation.ParserId, DisplayName = "Faulty", Version = "1.0.0", Formats = ["fault"], Isolation = IsolationMode.ParserHost };

        public bool CanParse(SourceFileInfo file, ParserOptions options) => file.Extension == "fault";

        public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Recorder(List<StageProgress> reports) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => reports.Add(value);
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.ParserHost.Tests";

        public string ContentRootPath { get; set; } = root;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
