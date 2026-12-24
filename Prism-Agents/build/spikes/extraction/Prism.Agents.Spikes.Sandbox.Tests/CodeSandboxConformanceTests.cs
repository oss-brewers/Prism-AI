using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Prism.Agents.Spikes.Sandbox;

// Lifted from Prism-RAG tests/PrismRag.Conformance/CodeSandboxConformanceTests.cs (TCK-SANDBOX, 12 cases). Only the namespaces changed, but for
// the lines marked "Spike:".
namespace Prism.Agents.Spikes.Sandbox.Tests;

/// <summary>
/// The programs the kit runs, written in one language the sandbox runs. Each does one thing the kit checks; how a program
/// finds its input files and where it leaves its output files is the sandbox's own convention.
/// </summary>
/// <param name="Language">The language.</param>
public sealed record SandboxPrograms(string Language)
{
    /// <summary>Prints <c>hello sandbox</c> to standard output.</summary>
    public required string Print { get; init; }

    /// <summary>Returns <c>{"sum": a + b}</c> from its number inputs <c>a</c> and <c>b</c>.</summary>
    public required string Sum { get; init; }

    /// <summary>Writes <c>boom</c> to standard error and exits with 3.</summary>
    public required string Fail { get; init; }

    /// <summary>Never ends.</summary>
    public required string Forever { get; init; }

    /// <summary>Writes about 10 MB to standard output.</summary>
    public required string Flood { get; init; }

    /// <summary>Reads its input file <c>data.txt</c> and leaves <c>copy.txt</c> with the text in capitals.</summary>
    public required string Copy { get; init; }

    /// <summary>Leaves a file in its temporary directory and next to its code.</summary>
    public required string WriteMarker { get; init; }

    /// <summary>Prints <c>present</c> when either file <see cref="WriteMarker"/> leaves is there, <c>absent</c> otherwise.</summary>
    public required string ReadMarker { get; init; }

    /// <summary>Tries a TCP connection to its inputs <c>host</c> and <c>port</c>; prints <c>connected</c> when it is made.</summary>
    public required string Connect { get; init; }

    /// <summary>Allocates about 1 GB and holds it.</summary>
    public required string Allocate { get; init; }
}

/// <summary>What a sandbox is tested with.</summary>
public abstract class CodeSandboxFixture : ConformanceFixture
{
    /// <summary>The sandbox under test.</summary>
    public abstract ICodeSandbox Sandbox { get; }

    /// <summary>The programs, in a language it runs.</summary>
    public abstract SandboxPrograms Programs { get; }

    /// <summary>The most bytes of standard output the sandbox keeps.</summary>
    public abstract int MaxOutputBytes { get; }

    /// <summary>An address the code must not reach without leave: <c>host</c> and <c>port</c>.</summary>
    public virtual (string Host, int Port) NetworkTarget => ("1.1.1.1", 443);
}

/// <summary>
/// <c>TCK-SANDBOX</c> (design document 03, section 12): what every code sandbox must do. Output, the returned value and
/// the exit status are captured; code that fails is a result, never an exception; the time, memory and output limits
/// hold; files go in and come out; one run cannot see another's files; the network is closed unless the request is let
/// out; cancellation stops the code.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the sandbox.</typeparam>
public abstract class CodeSandboxConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : CodeSandboxFixture
{
    private SandboxPrograms Programs => Fixture.Programs;

    [Fact]
    public async Task Descriptor_and_health__name_the_language_and_say_it_can_run()
    {
        var descriptor = Fixture.Sandbox.Descriptor;
        var health = await Fixture.Sandbox.CheckHealthAsync(Cancellation);

        descriptor.Id.Should().NotBeNullOrWhiteSpace();
        descriptor.Languages.Should().Contain(Programs.Language);
        descriptor.MaximumTimeout.Should().BePositive();
        // Spike: the settings schema is left behind (Prism-RAG's admin console), so its assertion is removed; HealthReport became SandboxHealth.
        health.Healthy.Should().BeTrue(health.Description);
    }

    [Fact]
    public async Task Output__standard_output_is_captured_with_a_zero_exit()
    {
        var result = await RunAsync(Programs.Print);

        result.Succeeded.Should().BeTrue(result.StandardError);
        result.ExitCode.Should().Be(0);
        result.StandardOutput.Should().Contain("hello sandbox");
        result.Duration.Should().BePositive();
    }

    [Fact]
    public async Task Result__the_value_returned_from_the_inputs_comes_back_as_JSON()
    {
        var result = await RunAsync(Programs.Sum, inputs: new Dictionary<string, string> { ["a"] = "2", ["b"] = "3" });

        result.Succeeded.Should().BeTrue(result.StandardError);
        using var value = JsonDocument.Parse(result.Result ?? "null");
        value.RootElement.GetProperty("sum").GetDouble().Should().Be(5);
    }

    [Fact]
    public async Task Failure__is_a_result_with_its_exit_status_and_error_output()
    {
        var result = await RunAsync(Programs.Fail);

        result.Succeeded.Should().BeFalse();
        result.ExitCode.Should().NotBe(0);
        result.TimedOut.Should().BeFalse();
        result.StandardError.Should().Contain("boom");
    }

    [Fact]
    public async Task Time_limit__code_that_runs_on_is_stopped_and_marked()
    {
        var clock = Stopwatch.StartNew();

        var result = await RunAsync(Programs.Forever, timeout: TimeSpan.FromSeconds(2));

        result.TimedOut.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(60), "the code is stopped at its limit, not left to run");
    }

    [Fact]
    public async Task Output_limit__a_flood_is_cut()
    {
        var result = await RunAsync(Programs.Flood, timeout: TimeSpan.FromSeconds(30));

        Encoding.UTF8.GetByteCount(result.StandardOutput).Should().BeLessThanOrEqualTo(Fixture.MaxOutputBytes + 1024);
    }

    [Fact]
    public async Task Memory_limit__code_that_takes_too_much_is_stopped()
    {
        var result = await RunAsync(Programs.Allocate, memory: 64L * 1024 * 1024, timeout: TimeSpan.FromSeconds(30));

        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task Files__go_in_and_come_out()
    {
        Requires(Fixture.Sandbox.Descriptor.Capabilities, SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput);

        var result = await RunAsync(Programs.Copy, files: [new SandboxFile("data.txt", Encoding.UTF8.GetBytes("hello file"))]);

        result.Succeeded.Should().BeTrue(result.StandardError);
        var copy = result.Files.Should().ContainSingle(file => file.Name == "copy.txt").Which;
        Encoding.UTF8.GetString(copy.Content.Span).Should().Be("HELLO FILE");
    }

    [Fact]
    public async Task Isolation__a_run_cannot_see_what_another_left()
    {
        var written = await RunAsync(Programs.WriteMarker);
        var read = await RunAsync(Programs.ReadMarker);

        written.Succeeded.Should().BeTrue(written.StandardError);
        read.Succeeded.Should().BeTrue(read.StandardError);
        read.StandardOutput.Should().Contain("absent");
    }

    [Fact]
    public async Task Network__is_closed_unless_the_request_is_let_out()
    {
        var (host, port) = Fixture.NetworkTarget;

        var result = await RunAsync(Programs.Connect, inputs: new Dictionary<string, string> { ["host"] = JsonSerializer.Serialize(host), ["port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        result.StandardOutput.Should().NotContain("connected");
    }

    [Fact]
    public async Task Cancellation__stops_the_code()
    {
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        cancelled.CancelAfter(TimeSpan.FromSeconds(2));
        var clock = Stopwatch.StartNew();

        await FluentActions.Awaiting(() => Fixture.Sandbox.ExecuteAsync(new SandboxRequest(Programs.Language, Programs.Forever) { Timeout = TimeSpan.FromMinutes(1) }, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task A_language_it_does_not_run__is_refused()
    {
        await FluentActions.Awaiting(() => Fixture.Sandbox.ExecuteAsync(new SandboxRequest("cobol-74", "DISPLAY 'X'."), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
    }

    private Task<SandboxResult> RunAsync(string code, IReadOnlyDictionary<string, string>? inputs = null, IReadOnlyList<SandboxFile>? files = null, TimeSpan? timeout = null, long? memory = null) =>
        Fixture.Sandbox.ExecuteAsync(
            new SandboxRequest(Programs.Language, code)
            {
                Inputs = inputs ?? new Dictionary<string, string>(),
                Files = files ?? [],
                Timeout = timeout ?? TimeSpan.FromSeconds(30),
                MemoryLimitBytes = memory,
            },
            Cancellation);
}
