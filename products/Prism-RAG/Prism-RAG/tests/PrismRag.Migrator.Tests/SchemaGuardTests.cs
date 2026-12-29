using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// A host or the migrator of this build, run as a process from its own build output against a database, as a deployment
/// runs it; what it wrote, and how it ended.
/// </summary>
internal sealed class BuiltProgram : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _output = new();

    private BuiltProgram(Process process)
    {
        _process = process;
        _process.OutputDataReceived += (_, line) => Append(line.Data);
        _process.ErrorDataReceived += (_, line) => Append(line.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>What the process wrote to both streams so far.</summary>
    public string Output
    {
        get
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }
    }

    public bool HasExited => _process.HasExited;

    public int ExitCode => _process.ExitCode;

    /// <summary>
    /// Starts <c>src/Hosts/&lt;project&gt;</c> from its build output in the configuration these tests were built in. The
    /// solution is built before the tests run (<c>./build.ps1 build</c>), so a missing output fails the test with that remedy.
    /// </summary>
    public static BuiltProgram Start(string project, IReadOnlyDictionary<string, string> environment)
    {
        var configuration = typeof(BuiltProgram).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        var assembly = Path.Combine(SolutionRoot(), "src", "Hosts", project, "bin", configuration, "net11.0", $"{project}.dll");
        File.Exists(assembly).Should().BeTrue($"the solution is built before these tests run (./build.ps1 build); {assembly} is missing");

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(assembly)! };
        start.ArgumentList.Add(assembly);
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        return new BuiltProgram(Process.Start(start) ?? throw new InvalidOperationException($"{project} did not start."));
    }

    /// <summary>Waits for the process to end, at most the given time.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan within, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(within);
        try
        {
            await _process.WaitForExitAsync(timeout.Token);

            // The asynchronous readers may still hold the last lines; waiting without a time drains them.
            _process.WaitForExit();
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Waits until the output holds the text, the process has ended, or the time is up; whether the text came.</summary>
    public async Task<bool> WaitForOutputAsync(string text, TimeSpan within, TimeProvider clock, CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < within)
        {
            if (Output.Contains(text, StringComparison.Ordinal))
            {
                return true;
            }

            if (_process.HasExited)
            {
                await WaitForExitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                return Output.Contains(text, StringComparison.Ordinal);
            }

            await Task.Delay(200, cancellationToken);
        }

        return false;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(CancellationToken.None);
        }

        _process.Dispose();
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string SolutionRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }

    private void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_output)
        {
            _output.AppendLine(line);
        }
    }
}

/// <summary>
/// The schema guard with the programs of this build (WP-9.12, FR-ADM-011): a database migrated by a newer release is
/// refused by the hosts and the migrator of this one with a message that says what to do, while a newer minor version of
/// their major version, the state of a rolling upgrade, is run against and never lowered. The hosts and the migrator are
/// started as processes from their build output, against a database the migrator of this build prepared, whose recorded
/// version is then raised as a later release's migrator would raise it.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class SchemaGuardTests(PostgresFixture server)
{
    private static readonly TimeSpan _refusedWithin = TimeSpan.FromSeconds(90);

    private static CancellationToken Cancellation => Databases.Cancellation;

    private static SchemaVersion NewerMajor => new(RelationalSchema.Current.Major + 1, 0);

    private static SchemaVersion NewerMinor => new(RelationalSchema.Current.Major, RelationalSchema.Current.Minor + 3);

    [Theory]
    [InlineData("PrismRag.Worker")]
    [InlineData("PrismRag.Api")]
    public async Task An_old_host__refuses_a_schema_of_a_newer_major_version__with_a_message_that_says_what_to_do(string host)
    {
        var database = await MigratedAsync(NewerMajor);

        await using var program = BuiltProgram.Start(host, HostEnvironment(database));
        var ended = await program.WaitForExitAsync(_refusedWithin, Cancellation);

        ended.Should().BeTrue($"the host stops at once; it wrote: {program.Output}");
        program.ExitCode.Should().NotBe(0);
        program.Output.Should().Contain(
            $"The database schema is at {NewerMajor}, from a newer release; this host understands {RelationalSchema.Current.Major}.x only. Upgrade the host to the release that migrated the database.");
    }

    [Fact]
    public async Task An_old_host__runs_against_a_newer_minor_version_of_its_major_version()
    {
        var database = await MigratedAsync(NewerMinor);
        var blobs = Directory.CreateTempSubdirectory("prismrag-guard-");
        try
        {
            var port = BuiltProgram.FreePort();
            var environment = new Dictionary<string, string>(HostEnvironment(database))
            {
                ["ASPNETCORE_URLS"] = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}"),
                ["Prism__Rag__Plugins__BlobStore__Options__Root"] = blobs.FullName,
            };

            await using var program = BuiltProgram.Start("PrismRag.Worker", environment);
            var accepted = await program.WaitForOutputAsync($"The database schema is at {NewerMinor}; this host needs {RelationalSchema.Current}", _refusedWithin, TimeProvider.System, Cancellation);
            var listening = await program.WaitForOutputAsync("Now listening on", _refusedWithin, TimeProvider.System, Cancellation);

            accepted.Should().BeTrue($"the host accepts the newer minor version; it wrote: {program.Output}");
            listening.Should().BeTrue($"the host starts; it wrote: {program.Output}");
            program.HasExited.Should().BeFalse(program.Output);
        }
        finally
        {
            blobs.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task An_old_migrator__refuses_a_schema_of_a_newer_major_version__and_changes_nothing()
    {
        var database = await MigratedAsync(NewerMajor);

        await using var program = BuiltProgram.Start("PrismRag.Migrator", new Dictionary<string, string> { ["ConnectionStrings__prismrag"] = database });
        var ended = await program.WaitForExitAsync(_refusedWithin, Cancellation);

        ended.Should().BeTrue(program.Output);
        program.ExitCode.Should().Be(1, program.Output);
        program.Output.Should().Contain($"The migration failed: The database schema is at {NewerMajor}, from a newer release; this migrator applies {RelationalSchema.Current}");
        (await Databases.ScalarAsync(database, "SELECT version FROM schema_info WHERE component = 'relational'")).Should().Be(NewerMajor.ToString());
    }

    [Fact]
    public async Task An_old_migrator__keeps_a_newer_minor_version__so_the_newer_hosts_still_start()
    {
        var database = await MigratedAsync(NewerMinor);

        var report = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        report.RecordedVersion.Should().BeNull();
        report.KeptVersion.Should().Be(NewerMinor);
        report.Modules.Should().OnlyContain(module => !module.Applied);
        (await Databases.ScalarAsync(database, "SELECT version FROM schema_info WHERE component = 'relational'")).Should().Be(NewerMinor.ToString());
    }

    [Fact]
    public async Task An_old_migrator__in_a_dry_run__refuses_a_newer_major_version_too()
    {
        var database = await MigratedAsync(NewerMajor);

        var act = () => Databases.Runner(database).RunAsync(new MigrationRunOptions(DryRun: true), Cancellation);

        (await act.Should().ThrowAsync<SchemaVersionMismatchException>()).WithMessage("*from a newer release*Run the migrator of the release that migrated the database*");
    }

    // The environment of a host on this database, as the application model gives it in development.
    private static Dictionary<string, string> HostEnvironment(string database) => new()
    {
        ["DOTNET_ENVIRONMENT"] = "Development",
        ["ASPNETCORE_ENVIRONMENT"] = "Development",
        ["ASPNETCORE_URLS"] = "http://127.0.0.1:0",
        ["ConnectionStrings__prismrag"] = database,
        ["Prism__Rag__Plugins__JobQueue__Options__ConnectionString"] = database,
        ["Prism__Rag__Plugins__SecretStore__Options__ConnectionString"] = database,
        ["Prism__Rag__Plugins__SearchIndex__Options__ConnectionString"] = database,
        ["Prism__Rag__Plugins__BlobStore__Options__Root"] = Path.Combine(Path.GetTempPath(), "prismrag-guard-unused"),

        // Prism Gateway's stores refuse a login that can bypass row-level security, as the test container's can; this guard
        // is Prism-RAG's own, so the gateway keeps its stores in memory here.
        ["Prism__Rag__Models__Store"] = "memory",
    };

    // A database the migrator of this build prepared, then raised to a version a later release's migrator records.
    private async Task<string> MigratedAsync(SchemaVersion raisedTo)
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await Databases.ExecuteAsync(database, $"UPDATE schema_info SET version = '{raisedTo}' WHERE component = 'relational'");
        return database;
    }
}
