using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using Prism.Agents.Tools.Results;
using SecretValue = Prism.Gateway.Hosting.SecretValue;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3 and WP-2.4 on their own: the result policy when the file store fails, the binary forms, a mask that breaks the JSON, and an
/// attempt that is cancelled at its limit before it starts.</summary>
[Trait("Category", "Unit")]
public sealed class ToolResultPolicyTests
{
    private static readonly ResultOwner Owner = new(new TenantId("acme"), RunId.New(TimeProvider.System), SessionId.New(TimeProvider.System), "find_order", "c1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_result_that_cannot_be_stored_is_truncated_instead()
    {
        var files = Substitute.For<IFileStore>();
        files.WriteAsync(default, default!, default!, default).ReturnsForAnyArgs<FileRecord>(_ => throw new InvalidOperationException("the disk is full"));

        var shaped = await Policy(files).ApplyAsync(Owner, Descriptor(200, ResultOverflow.Store), new string('x', 1000), Ct);

        (shaped.Truncated, shaped.File).Should().Be((true, null));
        shaped.Content.GetString().Should().Contain("bytes of the result were left out");
    }

    [Fact]
    public async Task A_binary_result_that_cannot_be_stored_is_still_not_inlined()
    {
        var files = Substitute.For<IFileStore>();
        files.WriteAsync(default, default!, default!, default).ReturnsForAnyArgs<FileRecord>(_ => throw new InvalidOperationException("the disk is full"));

        var shaped = await Policy(files).ApplyAsync(Owner, null, new byte[] { 1, 2, 3, 4 }, Ct);

        shaped.File.Should().BeNull();
        shaped.Content.GetString().Should().Be("[The tool returned binary content of 4 bytes (application/octet-stream), which could not be stored; it is not shown here.]");
    }

    [Fact]
    public async Task Every_form_of_bytes_is_binary()
    {
        var policy = Policy(null);
        byte[] bytes = [9, 8, 7];

        (await policy.ApplyAsync(Owner, null, new ReadOnlyMemory<byte>(bytes), Ct)).Content.GetString().Should().Contain("binary content of 3 bytes");
        (await policy.ApplyAsync(Owner, null, new Memory<byte>(bytes), Ct)).Content.GetString().Should().Contain("binary content of 3 bytes");
    }

    [Fact]
    public async Task A_mask_that_breaks_the_json_leaves_the_masked_text()
    {
        var secret = "zq" + Guid.NewGuid().ToString("N")[..6] + "\"}";
        new SecretValue(secret).Reveal();
        var value = JsonElement.Parse($$"""{"a":"pre-{{secret[..^2]}}"}""");

        var shaped = await Policy(null).ApplyAsync(Owner, null, value, Ct);

        shaped.Content.ValueKind.Should().Be(JsonValueKind.String);
        shaped.Content.GetString().Should().Be("{\"a\":\"pre-***");
    }

    [Fact]
    public async Task A_null_result_is_json_null_and_an_indented_result_is_written_compact()
    {
        var policy = Policy(null);

        (await policy.ApplyAsync(Owner, null, null, Ct)).Content.ValueKind.Should().Be(JsonValueKind.Null);
        (await policy.ApplyAsync(Owner, null, JsonElement.Parse("{\n  \"a\": 1\n}"), Ct)).Content.GetRawText().Should().Be("""{"a":1}""");
    }

    [Fact]
    public async Task An_attempt_cancelled_at_its_limit_before_it_starts_has_timed_out()
    {
        var time = new FakeTimeProvider();

        var run = () => ToolTimeout.RunAsync(token =>
        {
            time.Advance(TimeSpan.FromSeconds(2));
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult<object?>("never");
        }, TimeSpan.FromSeconds(1), time, Ct).AsTask();

        (await run.Should().ThrowAsync<ToolTimedOutException>()).Which.Limit.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_callers_cancellation_is_not_a_timeout()
    {
        var time = new FakeTimeProvider();
        using var caller = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = ToolTimeout.RunAsync(async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return null;
        }, TimeSpan.FromSeconds(1), time, caller.Token).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await caller.CancelAsync();

        await run.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>("the caller does not wait for a tool that ignores it");
    }

    private static ToolResultPolicy Policy(IFileStore? files) => new(files, new ResultMasker(null, false), TimeProvider.System, NullLogger.Instance);

    private static ToolDescriptor Descriptor(int limit, ResultOverflow overflow) => new()
    {
        Name = "find_order",
        Description = "Finds an order.",
        ParameterSchema = JsonElement.Parse("""{"type":"object"}"""),
        Risk = ToolRisk.ReadOnly,
        MaxResultBytes = limit,
        OnOverflow = overflow,
    };
}
