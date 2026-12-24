using System.Text.Json;
using Prism.Agents.Conformance.Sandbox;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.2: <c>TCK-SANDBOX</c>'s contract on the container provider, over the machine's engine (design 10, section 16), and the cases
/// of Prism-RAG's kit that the contract does not hold, as they passed on Prism-RAG's provider (the extraction record, section 5): the memory
/// limit, the closed network, JavaScript with its inputs, and an error's traceback. The matrix of runtimes and engines is WP-6.9's.</summary>
[Trait("Category", "Conformance")]
public sealed class ContainerSandboxConformance(ContainerFixture fixture) : SandboxProviderConformanceTests<ContainerFixture>(fixture), IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_memory_limit_stops_a_program_that_exceeds_it()
    {
        var execution = await Fixture.RunAsync("blocks = []\nfor _ in range(64):\n    blocks.append(bytearray(16 * 1024 * 1024))\nprint(len(blocks))", memory: 128L * 1024 * 1024, ct: Ct);
        execution.ExitCode.Should().NotBe(0);
        execution.StandardOutput.Should().NotContain("64");
        execution.TimedOut.Should().BeFalse("the memory limit stops it first");
    }

    [Fact]
    public async Task The_network_is_closed()
    {
        var execution = await Fixture.RunAsync("import socket\ntry:\n    socket.create_connection(('1.1.1.1', 443), timeout=3).close()\n    print('connected')\nexcept OSError as error:\n    print('refused', error)", ct: Ct);
        execution.StandardOutput.Should().StartWith("refused");
    }

    [Fact]
    public async Task JavaScript_runs_with_its_inputs_and_returns_its_value()
    {
        await using var sandbox = await Fixture.Provider.AcquireAsync(ContainerFixture.Spec(language: "javascript"), Ct);
        var execution = await sandbox.ExecuteAsync(new SandboxRequest("javascript", "function main({ a, b }) { console.log('js'); return { sum: a + b }; }")
        {
            Inputs = new Dictionary<string, JsonElement> { ["a"] = JsonElement.Parse("4"), ["b"] = JsonElement.Parse("5") },
        }, Ct);
        execution.ExitCode.Should().Be(0, execution.StandardError);
        execution.StandardOutput.Should().Contain("js");
        execution.Result!.Value.GetProperty("sum").GetInt32().Should().Be(9);
    }

    [Fact]
    public async Task An_error_in_the_code_is_its_traceback_and_a_failed_exit()
    {
        var execution = await Fixture.RunAsync("raise ValueError('wrong value')", ct: Ct);
        execution.ExitCode.Should().Be(1);
        execution.StandardError.Should().Contain("ValueError: wrong value");
        execution.Result.Should().BeNull();
    }

    [Fact]
    public async Task A_program_that_returns_nothing_has_no_result_and_a_stale_result_is_not_returned_again()
    {
        await using var sandbox = await Fixture.Provider.AcquireAsync(ContainerFixture.Spec(), Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest("python", "def main():\n    return [1, 2]"), Ct)).Result!.Value.GetArrayLength().Should().Be(2);
        (await sandbox.ExecuteAsync(new SandboxRequest("python", "print('no main')"), Ct)).Result.Should().BeNull();
    }

    [Fact]
    public async Task After_a_time_limit_the_sandbox_runs_again_and_keeps_its_files()
    {
        await using var sandbox = await Fixture.Provider.AcquireAsync(ContainerFixture.Spec(), Ct);
        await sandbox.ExecuteAsync(new SandboxRequest("python", "open('kept.txt', 'w').write('kept')"), Ct);
        var stopped = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os, time\nif os.fork() == 0:\n    time.sleep(600)\nwhile True:\n    pass") { TimeLimit = TimeSpan.FromSeconds(1) }, Ct);
        (stopped.TimedOut, stopped.ExitCode).Should().Be((true, 137));
        var after = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nprint(open('kept.txt').read(), len([p for p in os.listdir('/proc') if p.isdigit()]))"), Ct);
        after.StandardOutput.Should().StartWith("kept");
        int.Parse(after.StandardOutput.Trim().Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture).Should().BeLessThan(6, "the program and what it forked were stopped");
    }
}
