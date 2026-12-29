using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Prism.Studio.E2E.Tests;

/// <summary>The built host, run as a process on a free port with the given settings as environment variables.</summary>
public sealed class HostProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _output = new();

    private HostProcess(Process process, Uri address)
    {
        _process = process;
        Address = address;
        _process.OutputDataReceived += (_, e) => { lock (_output) { _output.AppendLine(e.Data); } };
        _process.ErrorDataReceived += (_, e) => { lock (_output) { _output.AppendLine(e.Data); } };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public Uri Address { get; }

    public string Output { get { lock (_output) { return _output.ToString(); } } }

    public bool HasExited => _process.HasExited;

    /// <summary>The folder the host runs from, with every assembly it may load.</summary>
    public static string HostDirectory
    {
        get
        {
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
            return Path.Combine(FindProductRoot(), "hosts", "Prism.Studio.Host", "bin", configuration, "net11.0");
        }
    }

    public static HostProcess Start(IReadOnlyDictionary<string, string> settings)
    {
        var port = FreePort();
        var dll = Path.Combine(HostDirectory, "Prism.Studio.Host.dll");
        var info = new ProcessStartInfo("dotnet", $"\"{dll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        foreach (var (key, value) in settings)
        {
            info.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
        }

        return new HostProcess(Process.Start(info)!, new Uri($"http://127.0.0.1:{port}"));
    }

    /// <summary>Runs the built migrator with arguments; its exit code and output.</summary>
    public static async Task<(int Exit, string Output)> RunMigratorAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var root = FindProductRoot();
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        var dll = Path.Combine(root, "hosts", "Prism.Studio.Migrator", "bin", configuration, "net11.0", "Prism.Studio.Migrator.dll");
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(dll)! };
        info.ArgumentList.Add(dll);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await output + await error);
    }

    /// <summary>Waits until the route answers 200, the process exits, or the time runs out. A request that is refused or that times out on the
    /// client means the host is not ready yet; only the caller's own cancellation ends the wait early.</summary>
    public Task<HttpStatusCode?> WaitForAsync(string path, TimeSpan timeout, CancellationToken ct) =>
        PollAsync(Address, path, timeout, TimeSpan.FromSeconds(5), () => _process.HasExited, ct);

    /// <summary>The wait of <see cref="WaitForAsync"/>, for any address: each request may take <paramref name="requestTimeout"/>.</summary>
    internal static async Task<HttpStatusCode?> PollAsync(Uri address, string path, TimeSpan timeout, TimeSpan requestTimeout, Func<bool> exited, CancellationToken ct)
    {
        using var client = new HttpClient { BaseAddress = address, Timeout = requestTimeout };
        var deadline = DateTimeOffset.UtcNow + timeout;
        HttpStatusCode? last = null;
        while (DateTimeOffset.UtcNow < deadline && !exited())
        {
            try
            {
                using var response = await client.GetAsync(new Uri(path, UriKind.Relative), ct);
                last = response.StatusCode;
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return last;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // The client's own timeout: a host still starting may take longer than one request's five seconds to answer.
            }

            await Task.Delay(500, ct);
        }

        return last;
    }

    /// <summary>Kills the host and every process it started, and waits for them to end, so that no host outlives its test.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // It ended between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // It is ending already: the wait below sees it go.
        }

        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            try
            {
                await _process.WaitForExitAsync(wait.Token);
            }
            catch (OperationCanceledException)
            {
                // A process that does not end within the time is left to the operating system rather than hanging the test run.
            }
        }

        _process.Dispose();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindProductRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Prism.Studio.slnx not found.");
    }
}
