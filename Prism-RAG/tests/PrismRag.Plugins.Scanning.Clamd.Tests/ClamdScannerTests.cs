using System.Text;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Scanning.Clamd.Tests;

/// <summary>The clamd-protocol scanner (FR-FILE-008, WP-9.10) against the fake daemon of the test kit.</summary>
public sealed class ClamdScannerTests : IAsyncLifetime
{
    private static readonly ScanContext _context = new("report.pdf", "application/pdf", WorkspaceId.FromGuid(IdFactory.System.NewGuid()));

    private FakeScanningDaemon _daemon = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _daemon = new FakeScanningDaemon(maxStreamBytes: 1024 * 1024);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _daemon.DisposeAsync();

    [Fact]
    public async Task Clean_content__is_clean()
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 200_000)));

        var verdict = await Scanner().ScanAsync(content, _context, Cancellation);

        verdict.IsClean.Should().BeTrue();
        verdict.Scanner.Should().Be(ClamdScanner.Name);
        _daemon.Scans.Should().Be(1);
    }

    [Fact]
    public async Task Flagged_content__is_infected__with_the_daemons_name_of_the_threat()
    {
        // The marker straddles two chunks, which the daemon must see joined.
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 65_530) + FakeScanningDaemon.Marker + "tail"));

        var verdict = await Scanner().ScanAsync(content, _context, Cancellation);

        verdict.IsClean.Should().BeFalse();
        verdict.Threat.Should().Be(FakeScanningDaemon.Signature);
        verdict.Scanner.Should().Be(ClamdScanner.Name);
    }

    [Fact]
    public async Task Content_larger_than_the_limit__is_not_scanned__and_fails()
    {
        using var content = new MemoryStream(new byte[300_000]);

        var scanning = () => Scanner(maxStreamBytes: 100_000).ScanAsync(content, _context, Cancellation);

        await scanning.Should().ThrowAsync<ClamdException>().WithMessage("*larger than the 100000 bytes*");
    }

    [Fact]
    public async Task Content_past_the_daemons_own_limit__fails_with_its_error()
    {
        using var content = new MemoryStream(new byte[2 * 1024 * 1024]);

        var scanning = () => Scanner(maxStreamBytes: 10L * 1024 * 1024).ScanAsync(content, _context, Cancellation);

        // The daemon answers with its error and closes; where the connection is reset first, the answer is lost with it.
        (await scanning.Should().ThrowAsync<ClamdException>()).Which.Message.Should().ContainAny("size limit exceeded", "StreamMaxLength");
    }

    [Fact]
    public async Task A_daemon_that_reports_an_error__fails()
    {
        _daemon.Mode = FakeScanningDaemonMode.Failing;
        using var content = new MemoryStream([1, 2, 3]);

        var scanning = () => Scanner().ScanAsync(content, _context, Cancellation);

        await scanning.Should().ThrowAsync<ClamdException>().WithMessage("*reported an error*");
    }

    [Fact]
    public async Task A_daemon_that_does_not_listen__fails_to_connect()
    {
        var port = _daemon.Port;
        await _daemon.DisposeAsync();
        _daemon = new FakeScanningDaemon();
        using var content = new MemoryStream([1, 2, 3]);

        var scanning = () => new ClamdScanner(new ClamdOptions { Host = "127.0.0.1", Port = port, ConnectTimeout = TimeSpan.FromSeconds(2) }).ScanAsync(content, _context, Cancellation);

        await scanning.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task A_daemon_that_hangs__is_given_up_on_when_the_scan_is_cancelled()
    {
        _daemon.Mode = FakeScanningDaemonMode.Silent;
        using var content = new MemoryStream([1, 2, 3]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(500));

        var scanning = () => Scanner().ScanAsync(content, _context, timeout.Token);

        await scanning.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Ping__is_answered_pong() =>
        (await Scanner().PingAsync(Cancellation)).Should().BeTrue();

    [Theory]
    [InlineData("stream: OK", true, null)]
    [InlineData("stream: Win.Test.Sample-1 FOUND", false, "Win.Test.Sample-1")]
    [InlineData("OK", true, null)]
    public void Verdict__reads_the_reply(string reply, bool clean, string? threat)
    {
        var verdict = ClamdScanner.Verdict(reply);

        verdict.IsClean.Should().Be(clean);
        verdict.Threat.Should().Be(threat);
    }

    [Theory]
    [InlineData("INSTREAM size limit exceeded. ERROR")]
    [InlineData("stream: something else")]
    [InlineData(" FOUND")]
    public void Verdict__refuses_a_reply_that_is_an_error_or_not_the_protocols(string reply) =>
        FluentActions.Invoking(() => ClamdScanner.Verdict(reply)).Should().Throw<ClamdException>();

    [Fact]
    public void Plugin__declares_the_content_scanner_port_and_its_options()
    {
        var manifest = new ClamdPlugin().Manifest;

        manifest.Id.Should().Be(ClamdPlugin.PluginId);
        manifest.Implements.Should().Equal(PortId.ContentScanner);
        manifest.OptionsType.Should().Be<ClamdOptions>();
        manifest.License.Should().Be("Apache-2.0");
        manifest.Validate().IsValid.Should().BeTrue();
    }

    private ClamdScanner Scanner(long maxStreamBytes = 25L * 1024 * 1024) =>
        new(new ClamdOptions { Host = "127.0.0.1", Port = _daemon.Port, MaxStreamBytes = maxStreamBytes, ChunkBytes = 64 * 1024 });
}
