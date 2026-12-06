using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using PrismRag.Plugins.Sandbox.Remote;

namespace PrismRag.SandboxExecutor.Tests;

/// <summary>The executor in the test process, with its work folder in a temporary folder and this machine's interpreters.</summary>
public sealed class ExecutorFactory : WebApplicationFactory<Program>
{
    public const string Token = "executor-" + "test-only";

    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("prismrag-executor-");

    /// <summary>The folder the runs' folders are made in.</summary>
    public string WorkRoot => _work.FullName;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Sandbox:WorkRoot", _work.FullName);
        builder.UseSetting("Sandbox:Token", Token);
        builder.UseSetting("Sandbox:MaxOutputBytes", "4096");
        builder.UseSetting("Sandbox:MaxConcurrent", "2");
        builder.UseSetting("Sandbox:Python", OperatingSystem.IsWindows() ? "python" : "python3");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _work.Exists)
        {
            _work.Delete(recursive: true);
        }
    }
}

[Trait("Category", "Component")]
public sealed class ExecutorTests(ExecutorFactory factory) : IClassFixture<ExecutorFactory>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_Python_program__prints__returns_its_main_value__and_leaves_no_folder_behind()
    {
        var answer = await RunAsync("python", "print('hello sandbox')\ndef main(a, b):\n    return {'sum': a + b}", new Dictionary<string, JsonNode?> { ["a"] = 2, ["b"] = 3 });

        answer.ExitCode.Should().Be(0, answer.Stderr);
        answer.Stdout.Should().Contain("hello sandbox");
        answer.Result!["sum"]!.GetValue<int>().Should().Be(5);
        answer.TimedOut.Should().BeFalse();
        answer.DurationMs.Should().BePositive();
        Directory.EnumerateFileSystemEntries(factory.WorkRoot).Should().BeEmpty("each run's folder is removed when it ends");
    }

    [Fact]
    public async Task A_JavaScript_program__returns_its_main_value()
    {
        var answer = await RunAsync("javascript", "function main(inputs) { console.log('js'); return { twice: inputs.n * 2 }; }", new Dictionary<string, JsonNode?> { ["n"] = 21 });

        answer.ExitCode.Should().Be(0, answer.Stderr);
        answer.Stdout.Should().Contain("js");
        answer.Result!["twice"]!.GetValue<int>().Should().Be(42);
    }

    [Fact]
    public async Task A_failing_program__answers_its_exit_status_and_error_output()
    {
        var answer = await RunAsync("python", "import sys\nsys.stderr.write('boom\\n')\nsys.exit(3)");
        var raised = await RunAsync("python", "raise ValueError('bad input')");

        answer.ExitCode.Should().Be(3);
        answer.Stderr.Should().Contain("boom");
        raised.ExitCode.Should().Be(1);
        raised.Stderr.Should().Contain("ValueError");
    }

    [Fact]
    public async Task A_program_that_runs_on__is_stopped_at_its_time_and_marked()
    {
        var answer = await RunAsync("python", "while True:\n    pass", timeoutMs: 1500);

        answer.TimedOut.Should().BeTrue();
        answer.Stderr.Should().Contain("[stopped after 1.5 s]");
    }

    [Fact]
    public async Task A_flood__is_cut_at_the_output_limit()
    {
        var answer = await RunAsync("python", "import sys\nsys.stdout.write('x' * 100000)");

        answer.Stdout.Should().EndWith("[output truncated]");
        answer.Stdout!.Length.Should().BeLessThan(4096 + 64);
    }

    [Fact]
    public async Task Files__go_in_under_in__and_what_the_program_leaves_comes_back()
    {
        var answer = await RunAsync(
            "python",
            "text = open('../in/data.txt').read()\nopen('copy.txt', 'w').write(text.upper())",
            files: [new RemoteSandboxFile("data.txt", Convert.ToBase64String("quiet"u8.ToArray()))]);

        answer.ExitCode.Should().Be(0, answer.Stderr);
        var copy = answer.Files!.Should().ContainSingle().Subject;
        copy.Name.Should().Be("copy.txt");
        Encoding.UTF8.GetString(Convert.FromBase64String(copy.Content)).Should().Be("QUIET");
    }

    [Fact]
    public async Task A_run__has_a_temporary_folder_of_its_own__and_sees_none_of_the_executors_settings()
    {
        await RunAsync("python", "import os, tempfile\nopen(os.path.join(tempfile.gettempdir(), 'marker'), 'w').write('1')");
        var later = await RunAsync("python", "import os, tempfile\nprint('present' if os.path.exists(os.path.join(tempfile.gettempdir(), 'marker')) else 'absent')\nprint(sorted(k for k in os.environ if k.upper().startswith(('SANDBOX', 'ASPNETCORE'))))");

        later.Stdout.Should().Contain("absent").And.Contain("[]");
    }

    [Fact]
    public async Task What_the_executor_does_not_take__is_refused()
    {
        using var client = Client();
        using var ruby = await client.PostAsJsonAsync("execute", Request("ruby", "puts 1"), Cancellation);
        using var network = await client.PostAsJsonAsync("execute", Request("python", "print(1)") with { AllowNetwork = true }, Cancellation);
        using var empty = await client.PostAsJsonAsync("execute", Request("python", string.Empty), Cancellation);
        var climbing = await RunAsync("python", "print(1)", files: [new RemoteSandboxFile("../escape.txt", Convert.ToBase64String("x"u8.ToArray()))]);
        using var anonymous = factory.CreateClient();
        using var refused = await anonymous.PostAsJsonAsync("execute", Request("python", "print(1)"), Cancellation);
        using var health = await anonymous.GetAsync(new Uri("health", UriKind.Relative), Cancellation);

        ruby.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        network.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        climbing.ExitCode.Should().Be(2);
        climbing.Stderr.Should().Contain("not a plain file name");
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        health.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Health__names_the_languages()
    {
        using var client = Client();

        var health = await client.GetFromJsonAsync<JsonElement>("health", Cancellation);

        health.GetProperty("languages").EnumerateArray().Select(language => language.GetString()).Should().Equal("python", "javascript");
    }

    [Fact]
    public async Task A_cancelled_request__stops_the_program()
    {
        using var client = Client();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var act = () => client.PostAsJsonAsync("execute", Request("python", "import time\ntime.sleep(60)", timeoutMs: 120_000), stop.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static RemoteExecuteRequest Request(string language, string code, IReadOnlyDictionary<string, JsonNode?>? inputs = null, IReadOnlyList<RemoteSandboxFile>? files = null, long timeoutMs = 30_000) =>
        new(language, code, inputs ?? new Dictionary<string, JsonNode?>(), files ?? [], timeoutMs, null, false);

    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ExecutorFactory.Token);
        return client;
    }

    private async Task<RemoteExecuteResponse> RunAsync(string language, string code, IReadOnlyDictionary<string, JsonNode?>? inputs = null, IReadOnlyList<RemoteSandboxFile>? files = null, long timeoutMs = 30_000)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("execute", Request(language, code, inputs, files, timeoutMs), Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonSerializer.Deserialize<RemoteExecuteResponse>(text, JsonSerializerOptions.Web)!;
    }
}
