using PrismRag.Abstractions.Operations;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Tests;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Platform.Tests;

// Received from Prism-RAG C3.5 (2026-12-27): taken out of PlatformUnitTests.cs with the trace export.

/// <summary>
/// The checks of a workspace's trace export endpoint and headers (FR-ADM-009) before anything is stored: an absolute
/// HTTPS address without credentials, query or fragment and off the private networks, unless the deployment allows
/// them; at most twenty headers, each a token name the exporter does not set itself, with a value on one line.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TraceExportCheckTests
{
    private static readonly Dictionary<string, string> _noHeaders = [];

    [Theory]
    [InlineData("https://collector.example.test/v1")]
    [InlineData("  https://collector.example.test  ")]
    [InlineData("https://203.0.113.10:4318")]
    public void Check__accepts_a_public_https_address(string endpoint) =>
        TraceExportService.Check(endpoint, _noHeaders, new OutboundHttpOptions()).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("collector.example.test")]
    [InlineData("https://user:pass@collector.example.test")]
    [InlineData("https://collector.example.test/?token=x")]
    [InlineData("https://collector.example.test/#part")]
    [InlineData("http://collector.example.test")]
    [InlineData("ftp://collector.example.test")]
    [InlineData("https://localhost:4318")]
    [InlineData("https://10.1.2.3:4318")]
    public void Check__refuses_an_address_that_is_not_absolute_https_public_and_plain(string? endpoint)
    {
        var refused = TraceExportService.Check(endpoint, _noHeaders, new OutboundHttpOptions());

        refused!.Code.Should().Be(TraceExportErrorCodes.Invalid);
        refused.Errors.Should().ContainSingle().Which.Key.Should().Be("endpoint");
    }

    [Fact]
    public void Check__refuses_an_address_longer_than_the_limit() =>
        TraceExportService.Check("https://collector.example.test/" + new string('a', TraceExportService.MaximumEndpointLength), _noHeaders, new OutboundHttpOptions())!.Errors.Should().ContainSingle();

    [Fact]
    public void Check__lets_a_closed_deployment_reach_http_and_private_addresses__or_one_allowed_host()
    {
        var closed = new OutboundHttpOptions { AllowPrivateNetworks = true };
        var allowed = new OutboundHttpOptions();
        allowed.AllowedHosts.Add("Collector.Internal");

        TraceExportService.Check("http://10.1.2.3:4318", _noHeaders, closed).Should().BeNull();
        TraceExportService.Check("http://collector.internal:4318", _noHeaders, allowed).Should().BeNull();
        TraceExportService.Check("http://other.internal:4318", _noHeaders, allowed).Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bad Name")]
    [InlineData("Host")]
    [InlineData("content-type")]
    public void Check__refuses_a_header_name_that_is_not_a_token_or_is_the_exporter_s_own(string name)
    {
        var refused = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { [name] = "value" }, new OutboundHttpOptions());

        refused!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers");
    }

    [Fact]
    public void Check__refuses_a_header_name_longer_than_a_hundred_characters() =>
        TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { [new string('x', 101)] = "value" }, new OutboundHttpOptions())!.Errors.Should().ContainSingle();

    [Theory]
    [InlineData("")]
    [InlineData("two\r\nlines")]
    [InlineData("nul\0byte")]
    [InlineData(TraceExportHeaders.Mask)]
    public void Check__refuses_a_header_value_that_is_empty_on_two_lines_or_the_mask__naming_the_header_only(string value)
    {
        var refused = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { ["x-api-key"] = value }, new OutboundHttpOptions());

        refused!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers.x-api-key");
    }

    [Fact]
    public void Check__refuses_a_header_value_longer_than_the_limit__and_more_headers_than_allowed()
    {
        var tooLong = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { ["x-long"] = new string('v', TraceExportService.MaximumHeaderLength + 1) }, new OutboundHttpOptions());
        var tooMany = TraceExportService.Check("https://collector.example.test", Enumerable.Range(0, TraceExportHeaders.MaximumCount + 1).ToDictionary(index => $"x-h{index}", _ => "v"), new OutboundHttpOptions());

        tooLong!.Errors.Should().ContainSingle();
        tooMany!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "Endpoint": "" }""")]
    [InlineData("null")]
    public void Parse__a_row_it_cannot_read__is_nothing(string json) =>
        TraceExportService.Parse(json).Should().BeNull();

    [Fact]
    public async Task A_path_naming_another_workspace_than_the_request_s__is_refused_before_anything_is_read()
    {
        var acting = WorkspaceId.New();
        var named = WorkspaceId.New();

        // Nothing but the request's workspace is given: the refusal comes before the database, the secrets or the registry.
        var service = new TraceExportService(null!, null!, new Acting(acting), null!, null!, Microsoft.Extensions.Options.Options.Create(new OutboundHttpOptions()), TimeProvider.System);

        var read = await service.GetAsync(named, TestContext.Current.CancellationToken);
        var set = await service.SetAsync(named, new SetTraceExportRequest("https://collector.example.test", null), TestContext.Current.CancellationToken);
        var deleted = await service.DeleteAsync(named, TestContext.Current.CancellationToken);
        var tested = await service.TestAsync(named, TestContext.Current.CancellationToken);

        new[] { read.Error, set.Error, deleted.Error, tested.Error }.Should().AllSatisfy(error => error.Code.Should().Be(TraceExportErrorCodes.WorkspaceMismatch));
    }

    private sealed class Acting(WorkspaceId workspace) : PrismRag.Abstractions.Access.IWorkspaceContext
    {
        public WorkspaceId? Current => workspace;

        public UserId? User => null;

        public WorkspaceRole? Role => null;

        public bool IsSystem => false;
    }
}
