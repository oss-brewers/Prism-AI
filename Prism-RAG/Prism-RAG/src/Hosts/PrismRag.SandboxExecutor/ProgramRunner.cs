using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Plugins.Sandbox.Remote;

namespace PrismRag.SandboxExecutor;

/// <summary>
/// Runs one program of the remote sandbox protocol. Each run has a folder of its own, removed when it ends: the runner,
/// the code and the inputs in it, the request's files under <c>in</c>, the program's working folder <c>out</c>, whose files
/// come back, and <c>tmp</c>, its temporary folder and home. The program runs as the executor's user in a process of its
/// own, with an environment of its own, under the request's time limit, and under a memory limit on Linux: an address
/// space limit for Python, a heap limit for JavaScript, whose runtime reserves more address space than it uses. A Python
/// program may define <c>main(**inputs)</c> and a JavaScript one <c>main(inputs)</c>; the value it returns is the result,
/// as in the container sandbox. The executor's container is what keeps a program from the network and from the host.
/// </summary>
internal sealed class ProgramRunner(ExecutorOptions options) : IDisposable
{
    /// <summary>The languages the executor runs.</summary>
    public static IReadOnlyList<string> Languages { get; } = ["python", "javascript"];

    private const string Truncated = "\n[output truncated]";

    private const string PythonRunner = """
        import json, os, sys, traceback
        here = os.path.dirname(os.path.abspath(__file__))
        with open(os.path.join(here, 'inputs.json')) as f:
            inputs = json.load(f)
        scope = {'__name__': '__sandbox__', 'inputs': inputs}
        with open(os.path.join(here, 'main.py')) as f:
            source = f.read()
        result = None
        try:
            exec(compile(source, 'main.py', 'exec'), scope)
            main = scope.get('main')
            result = main(**inputs) if callable(main) else None
        except SystemExit:
            raise
        except BaseException:
            traceback.print_exc()
            sys.stdout.flush()
            sys.exit(1)
        sys.stdout.flush()
        if result is not None:
            with open(os.path.join(here, 'result.json'), 'w') as f:
                json.dump(result, f)
        """;

    private const string JavaScriptRunner = """
        const fs = require('fs');
        const path = require('path');
        const inputs = JSON.parse(fs.readFileSync(path.join(__dirname, 'inputs.json'), 'utf8'));
        const source = fs.readFileSync(path.join(__dirname, 'main.js'), 'utf8');
        (async () => {
          const module = { exports: {} };
          const body = new Function('module', 'exports', 'require', 'inputs', source + '\n;return typeof main === "function" ? main : (typeof module.exports === "function" ? module.exports : module.exports.main);');
          const main = body(module, module.exports, require, inputs);
          const result = typeof main === 'function' ? await main(inputs) : undefined;
          if (result !== undefined) fs.writeFileSync(path.join(__dirname, 'result.json'), JSON.stringify(result));
        })().catch(error => { console.error(error && error.stack ? error.stack : String(error)); process.exitCode = 1; });
        """;

    private readonly SemaphoreSlim _slots = new(options.MaxConcurrent, options.MaxConcurrent);

    /// <summary>Runs the program and says what it did.</summary>
    public async Task<RemoteExecuteResponse> RunAsync(RemoteExecuteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        var root = Path.Combine(options.WorkRoot, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)));
        try
        {
            var run = Path.Combine(root, "run");
            var output = Path.Combine(root, "out");
            var temporary = Path.Combine(root, "tmp");
            foreach (var folder in new[] { run, output, temporary, Path.Combine(root, "in") })
            {
                Directory.CreateDirectory(folder);
            }

            var python = request.Language == "python";
            await File.WriteAllTextAsync(Path.Combine(run, python ? "main.py" : "main.js"), request.Code, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(run, python ? "run.py" : "run.js"), python ? PythonRunner : JavaScriptRunner, cancellationToken).ConfigureAwait(false);
            var inputs = new JsonObject();
            foreach (var (name, value) in request.Inputs ?? new Dictionary<string, JsonNode?>())
            {
                inputs[name] = value?.DeepClone();
            }

            await File.WriteAllTextAsync(Path.Combine(run, "inputs.json"), inputs.ToJsonString(), cancellationToken).ConfigureAwait(false);
            foreach (var file in request.Files ?? [])
            {
                // A name is one file in the input folder; anything that would climb out of it is refused.
                var name = Path.GetFileName(file.Name);
                if (string.IsNullOrEmpty(name) || name != file.Name || name is "." or "..")
                {
                    return Refused($"The file name '{file.Name}' is not a plain file name.");
                }

                await File.WriteAllBytesAsync(Path.Combine(root, "in", name), Convert.FromBase64String(file.Content), cancellationToken).ConfigureAwait(false);
            }

            var timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs > 0 ? request.TimeoutMs : options.DefaultTimeoutSeconds * 1000L, 1, options.MaximumTimeoutSeconds * 1000L));
            var memory = request.MemoryBytes is > 0 and var asked ? asked : options.MemoryLimitMb * 1024L * 1024;
            return await ExecuteAsync(Start(python, run, output, temporary, memory), run, output, timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(root);
            _slots.Release();
        }
    }

    public void Dispose() => _slots.Dispose();

    private static RemoteExecuteResponse Refused(string reason) => new(2, string.Empty, reason, null, [], 0, false);

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file a killed program still held; the container's temporary folder is cleared when it stops.
        }
    }

    private ProcessStartInfo Start(bool python, string run, string output, string temporary, long memory)
    {
        var megabytes = Math.Max(16, memory / (1024 * 1024));
        string[] program = python
            ? [options.Python, "-I", "-u", Path.Combine(run, "run.py")]
            : [options.Node, $"--max-old-space-size={megabytes.ToString(CultureInfo.InvariantCulture)}", Path.Combine(run, "run.js")];
        var start = new ProcessStartInfo
        {
            WorkingDirectory = output,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (OperatingSystem.IsLinux() && python)
        {
            // The address space limit, in KiB, is set by the shell for the interpreter it then becomes.
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add($"ulimit -v {(memory / 1024).ToString(CultureInfo.InvariantCulture)} && exec \"$@\"");
            start.ArgumentList.Add("sandbox");
        }
        else
        {
            start.FileName = program[0];
            program = program[1..];
        }

        foreach (var argument in program)
        {
            start.ArgumentList.Add(argument);
        }

        // An environment of the program's own: the executor's settings and secrets stay out of it.
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var system = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment.Clear();
        start.Environment["PATH"] = path;
        start.Environment["HOME"] = temporary;
        start.Environment["TMPDIR"] = temporary;
        start.Environment["TEMP"] = temporary;
        start.Environment["TMP"] = temporary;
        start.Environment["LANG"] = "C.UTF-8";
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        if (system is not null)
        {
            start.Environment["SystemRoot"] = system;
        }

        return start;
    }

    private async Task<RemoteExecuteResponse> ExecuteAsync(ProcessStartInfo start, string run, string output, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"The interpreter {start.FileName} did not start.");
        process.StandardInput.Close();
        var stdout = ReadAsync(process.StandardOutput);
        var stderr = ReadAsync(process.StandardError);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var exit = process.ExitCode;
        var outText = await stdout.ConfigureAwait(false);
        var errText = await stderr.ConfigureAwait(false);
        if (timedOut)
        {
            errText += $"\n[stopped after {timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s]";
        }

        var resultFile = Path.Combine(run, "result.json");
        JsonNode? result = null;
        if (!timedOut && File.Exists(resultFile))
        {
            try
            {
                result = JsonNode.Parse(await File.ReadAllTextAsync(resultFile, CancellationToken.None).ConfigureAwait(false));
            }
            catch (JsonException exception)
            {
                errText += $"\n[the result is not JSON: {exception.Message}]";
            }
        }

        return new RemoteExecuteResponse(exit, outText, errText, result, await FilesAsync(output).ConfigureAwait(false), Stopwatch.GetElapsedTime(started).TotalMilliseconds, timedOut);
    }

    // What a program wrote, up to the limit; the rest is read and dropped so that the program is never blocked on its pipe.
    private async Task<string> ReadAsync(StreamReader reader)
    {
        var kept = new StringBuilder();
        var buffer = new char[8192];
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            var room = options.MaxOutputBytes - kept.Length;
            if (room > 0)
            {
                kept.Append(buffer, 0, Math.Min(room, read));
            }

            truncated |= read > room;
        }

        return truncated ? kept.Append(Truncated).ToString() : kept.ToString();
    }

    // The files the program left in its working folder, up to the limit.
    private async Task<IReadOnlyList<RemoteSandboxFile>> FilesAsync(string output)
    {
        var files = new List<RemoteSandboxFile>();
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(output).Order(StringComparer.Ordinal))
        {
            var length = new FileInfo(path).Length;
            if (total + length > options.MaxFileBytes)
            {
                break;
            }

            total += length;
            files.Add(new RemoteSandboxFile(Path.GetFileName(path), Convert.ToBase64String(await File.ReadAllBytesAsync(path, CancellationToken.None).ConfigureAwait(false))));
        }

        return files;
    }
}
