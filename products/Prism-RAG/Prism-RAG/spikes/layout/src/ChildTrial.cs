using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LayoutSpike;

/// <summary>
/// The child side: reads one request per line, answers with one line. It is what the parser host of design
/// document 05, section 5 would be, reduced to what the containment trial needs.
/// </summary>
public static class ChildCommand
{
    public const string Marker = "@@";

    public static int Run(Options options)
    {
        var manifest = PackManifest.Load(options.Require("pack"));
        var models = options.Require("models");
        var threads = options.Get("threads", 4);
        Pack? pack = null;
        Pipeline? pipeline = null;
        Reply(new { ready = true, pid = Environment.ProcessId });
        while (Console.ReadLine() is { } line)
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            var operation = root.GetProperty("op").GetString();
            try
            {
                switch (operation)
                {
                    case "page":
                    {
                        // Models load on the first page, not at start: a host that only renders never pays for them.
                        pack ??= new Pack(manifest, models, threads);
                        pipeline ??= new Pipeline(pack, new PipelineOptions());
                        var clock = Stopwatch.StartNew();
                        var result = pipeline.Process(File.ReadAllBytes(root.GetProperty("pdf").GetString()!), 0, root.GetProperty("language").GetString()!);
                        Reply(new { ok = true, regions = result.Regions.Count, lines = result.Regions.Sum(region => region.Lines.Count), milliseconds = Math.Round(clock.Elapsed.TotalMilliseconds), workingSetMiB = Environment.WorkingSet / 1048576 });
                        break;
                    }

                    case "render":
                    {
                        // The renderer alone, without the managed reader in front of it.
                        using var bitmap = PdfRenderer.Render(File.ReadAllBytes(root.GetProperty("pdf").GetString()!), 0, 200);
                        Reply(new { ok = true, width = bitmap.Width, height = bitmap.Height });
                        break;
                    }

                    case "crash":
                        Crash(root.GetProperty("how").GetString()!);
                        break;
                    case "hog-native":
                        HogNative();
                        break;
                    case "hog-managed":
                        HogManaged();
                        break;
                    case "hang":
                        Thread.Sleep(Timeout.Infinite);
                        break;
                    case "exit":
                        return 0;
                    default:
                        Reply(new { ok = false, error = $"unknown operation {operation}" });
                        break;
                }
            }
            catch (Exception exception) when (exception is not AccessViolationException)
            {
                // A failure the runtime can report is answered; the process lives on.
                Reply(new { ok = false, error = exception.GetType().Name, message = exception.Message.Length > 200 ? exception.Message[..200] : exception.Message, workingSetMiB = Environment.WorkingSet / 1048576 });
            }
        }

        return 0;
    }

    private static void Reply(object value)
    {
        Console.Out.WriteLine(Marker + JsonSerializer.Serialize(value));
        Console.Out.Flush();
    }

    private static unsafe void Crash(string how)
    {
        switch (how)
        {
            case "native-fault":
                // A fault inside native code: the C library is asked to write through a wild pointer. (A write
                // to the first page from managed code would not do: the runtime turns that into an exception.)
                if (OperatingSystem.IsWindows())
                {
                    MemsetWindows((void*)0x10000, 1, 4096);
                }
                else
                {
                    MemsetUnix((void*)0x10000, 1, 4096);
                }

                break;
            case "abort":
                Environment.FailFast("Deliberate abort for the containment trial.");
                break;
            case "stack-overflow":
                Recurse(1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(how));
        }
    }

    [DllImport("ucrtbase", EntryPoint = "memset")]
    private static extern unsafe void* MemsetWindows(void* destination, int value, nuint count);

    [DllImport("libc", EntryPoint = "memset")]
    private static extern unsafe void* MemsetUnix(void* destination, int value, nuint count);

    private static int Recurse(int depth) => depth + Recurse(depth + 1) + Recurse(depth + 2);

    private static void HogNative()
    {
        // Native memory, as a renderer or an inference session takes it: outside the managed heap, so that
        // only the watchdog can see it. Every page is touched, or it would not count as resident.
        const int Chunk = 32 * 1024 * 1024;
        while (true)
        {
            var block = Marshal.AllocHGlobal(Chunk);
            unsafe
            {
                new Span<byte>((void*)block, Chunk).Fill(1);
            }

            Thread.Sleep(10);
        }
    }

    private static void HogManaged()
    {
        var blocks = new List<byte[]>();
        while (true)
        {
            var block = new byte[32 * 1024 * 1024];
            Array.Fill(block, (byte)1);
            blocks.Add(block);
        }
    }
}

/// <summary>
/// The parent side: starts the child, gives it work, watches its memory and its time, and starts a new one
/// when it dies. Every scenario ends with an ordinary page, to show that the parent still works.
/// </summary>
public static class TrialCommand
{
    private sealed class Child : IDisposable
    {
        private readonly Process _process;
        private readonly Thread _watchdog;
        private volatile bool _stop;

        public Child(string[] arguments, long residentLimit, long? heapLimit)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(typeof(TrialCommand).Assembly.Location);
            start.ArgumentList.Add("child");
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            if (heapLimit is { } heap)
            {
                // The runtime's own hard limit for the managed heap, in hexadecimal bytes.
                start.Environment["DOTNET_GCHeapHardLimit"] = heap.ToString("X", CultureInfo.InvariantCulture);
            }

            // No crash dialogs and no dump files: the parent is the one that deals with a dead child.
            start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
            var clock = Stopwatch.StartNew();
            _process = Process.Start(start) ?? throw new InvalidOperationException("The child could not be started.");
            _process.ErrorDataReceived += (_, _) => { };
            _process.BeginErrorReadLine();
            _watchdog = new Thread(() =>
            {
                while (!_stop)
                {
                    try
                    {
                        _process.Refresh();
                        if (_process.HasExited)
                        {
                            return;
                        }

                        var resident = _process.WorkingSet64;
                        PeakSeen = Math.Max(PeakSeen, resident);
                        if (resident > residentLimit)
                        {
                            KilledByWatchdogAt = resident;
                            _process.Kill(entireProcessTree: true);
                            return;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }

                    Thread.Sleep(25);
                }
            })
            { IsBackground = true };
            _watchdog.Start();
            var ready = ReadReply(TimeSpan.FromSeconds(60), out _);
            StartMilliseconds = clock.Elapsed.TotalMilliseconds;
            if (ready is null)
            {
                throw new InvalidOperationException("The child did not report that it is ready.");
            }
        }

        public double StartMilliseconds { get; }

        public long PeakSeen { get; private set; }

        public long? KilledByWatchdogAt { get; private set; }

        public bool HasExited => _process.HasExited;

        public int ExitCode => _process.ExitCode;

        /// <summary>Sends a request and waits for the answer. Null means the child died or the time ran out.</summary>
        public JsonElement? Ask(object request, TimeSpan limit, out bool timedOut)
        {
            timedOut = false;
            try
            {
                _process.StandardInput.WriteLine(JsonSerializer.Serialize(request));
                _process.StandardInput.Flush();
            }
            catch (IOException)
            {
                return null;
            }

            var reply = ReadReply(limit, out var deadlinePassed);
            if (reply is null && deadlinePassed && !_process.HasExited)
            {
                // The time limit: the child is alive but silent.
                timedOut = true;
                _process.Kill(entireProcessTree: true);
            }

            // A dying child closes its output a moment before the system reports it gone.
            _process.WaitForExit(reply is null ? 10_000 : 0);
            return reply;
        }

        private JsonElement? ReadReply(TimeSpan limit, out bool deadlinePassed)
        {
            deadlinePassed = false;
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < limit)
            {
                var read = _process.StandardOutput.ReadLineAsync();
                if (!read.Wait(limit - deadline.Elapsed))
                {
                    deadlinePassed = true;
                    return null;
                }

                if (read.Result is null)
                {
                    return null;
                }

                if (read.Result.StartsWith(ChildCommand.Marker, StringComparison.Ordinal))
                {
                    return JsonDocument.Parse(read.Result[ChildCommand.Marker.Length..]).RootElement.Clone();
                }
            }

            deadlinePassed = true;
            return null;
        }

        public void Dispose()
        {
            _stop = true;
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(10_000);
                }
            }
            catch (InvalidOperationException)
            {
            }

            _process.Dispose();
        }
    }

    public static int Run(Options options)
    {
        var set = options.Require("set");
        var residentLimitMiB = options.Get("resident-limit", 3072);
        var heapLimitMiB = options.Get("heap-limit", 1024);
        string[] childArguments = ["--pack", options.Require("pack"), "--models", options.Require("models"), "--threads", options.Get("threads", "4")];
        var goodPage = new { op = "page", pdf = Path.GetFullPath(Path.Combine(set, options.Get("page", "d01-single-column-en.pdf"))), language = "en" };
        var work = Path.Combine(Path.GetTempPath(), "layout-spike-trial-" + Environment.ProcessId);
        Directory.CreateDirectory(work);
        var results = new List<Dictionary<string, object?>>();
        var allHeld = true;

        Child Start() => new(childArguments, residentLimitMiB * 1048576L, heapLimitMiB * 1048576L);

        void Scenario(string name, string expectation, Func<Child, (string Outcome, bool Held)> act)
        {
            var row = new Dictionary<string, object?> { ["scenario"] = name, ["expected"] = expectation };
            var child = Start();
            try
            {
                var first = child.Ask(goodPage, TimeSpan.FromMinutes(3), out _);
                var (outcome, held) = act(child);
                row["outcome"] = outcome;
                row["childExited"] = child.HasExited;
                row["exitCode"] = child.HasExited ? child.ExitCode : null;
                row["peakResidentMiB"] = child.PeakSeen / 1048576;
                row["killedByWatchdogAtMiB"] = child.KilledByWatchdogAt / 1048576;

                // The parent goes on: a new child if the old one died, and an ordinary page.
                var restartClock = Stopwatch.StartNew();
                if (child.HasExited)
                {
                    child.Dispose();
                    child = Start();
                    row["restartMilliseconds"] = Math.Round(child.StartMilliseconds);
                }

                var after = child.Ask(goodPage, TimeSpan.FromMinutes(3), out _);
                row["firstPageAfterMilliseconds"] = Math.Round(restartClock.Elapsed.TotalMilliseconds);
                var recovered = first is not null && after is { } reply && reply.GetProperty("ok").GetBoolean();
                row["nextPageSucceeded"] = recovered;
                row["held"] = held && recovered;
                allHeld &= held && recovered;
            }
            finally
            {
                child.Dispose();
            }

            results.Add(row);
            Console.WriteLine(JsonSerializer.Serialize(row));
        }

        Scenario("ordinary page", "the child answers and stays", child =>
        {
            var reply = child.Ask(goodPage, TimeSpan.FromMinutes(3), out _);
            return ($"answered: {reply}", reply is not null && !child.HasExited);
        });

        foreach (var how in new[] { "native-fault", "abort", "stack-overflow" })
        {
            Scenario($"crash: {how}", "the child dies; the parent sees it and starts another", child =>
            {
                var clock = Stopwatch.StartNew();
                var reply = child.Ask(new { op = "crash", how }, TimeSpan.FromSeconds(60), out var timedOut);
                return (reply is null ? $"no answer; exit seen after {clock.Elapsed.TotalMilliseconds:0} ms" : $"answered: {reply}", reply is null && !timedOut && child.HasExited);
            });
        }

        // Inputs that are broken, as opposed to operations that break the process.
        var good = File.ReadAllBytes(goodPage.pdf);
        var broken = new (string Name, byte[] Bytes)[]
        {
            ("empty file", []),
            ("random bytes", RandomBytes(20_000)),
            ("PDF cut off in the middle", good[..(good.Length / 2)]),
            ("PDF with its cross-reference table damaged", Damage(good)),
            ("PDF header followed by random bytes", [.. "%PDF-1.7\n"u8, .. RandomBytes(20_000)]),
        };
        foreach (var (name, bytes) in broken)
        {
            var path = Path.Combine(work, name.Replace(' ', '-') + ".pdf");
            File.WriteAllBytes(path, bytes);
            foreach (var (operation, reader) in new[] { ("page", "whole pipeline"), ("render", "renderer alone") })
            {
                Scenario($"broken input, {reader}: {name}", "an error is answered or the page is read all the same; the child stays", child =>
                {
                    var reply = child.Ask(new { op = operation, pdf = path, language = "en" }, TimeSpan.FromSeconds(60), out var timedOut);
                    return (reply is null ? (timedOut ? "timed out" : "the child died") : $"answered: {reply}", reply is not null && !child.HasExited);
                });
            }
        }

        Scenario("native memory without end", $"the watchdog kills the child soon after {residentLimitMiB} MiB resident", child =>
        {
            var clock = Stopwatch.StartNew();
            var reply = child.Ask(new { op = "hog-native" }, TimeSpan.FromMinutes(2), out var timedOut);
            return ($"killed after {clock.Elapsed.TotalMilliseconds:0} ms", reply is null && !timedOut && child.KilledByWatchdogAt is not null);
        });

        Scenario("managed memory without end", $"the runtime refuses at its heap limit of {heapLimitMiB} MiB; the child answers with the error and stays, or dies below the watchdog's limit", child =>
        {
            var reply = child.Ask(new { op = "hog-managed" }, TimeSpan.FromMinutes(2), out var timedOut);
            return (reply is null ? "the child died" : $"answered: {reply}", !timedOut && child.KilledByWatchdogAt is null);
        });

        Scenario("a request that never returns", "the time limit kills the child", child =>
        {
            var clock = Stopwatch.StartNew();
            var reply = child.Ask(new { op = "hang" }, TimeSpan.FromSeconds(5), out var timedOut);
            return ($"killed after {clock.Elapsed.TotalMilliseconds:0} ms", reply is null && timedOut);
        });

        Directory.Delete(work, recursive: true);
        var output = options.Get("out");
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, JsonSerializer.Serialize(
                new Dictionary<string, object?>
                {
                    ["environment"] = new Dictionary<string, object?> { ["os"] = RuntimeInformation.OSDescription, ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(), ["runtime"] = RuntimeInformation.FrameworkDescription },
                    ["residentLimitMiB"] = residentLimitMiB,
                    ["heapLimitMiB"] = heapLimitMiB,
                    ["parentSurvived"] = true,
                    ["allHeld"] = allHeld,
                    ["scenarios"] = results,
                },
                Golden.TruthJson.Options));
        }

        Console.WriteLine(allHeld ? "The parent survived every scenario, and every scenario ended as expected." : "The parent survived, but at least one scenario did not end as expected.");
        return allHeld ? 0 : 1;
    }

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        new Random(11).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Damage(byte[] pdf)
    {
        // Overwrite the last kilobyte, where the cross-reference table and the trailer are.
        var copy = (byte[])pdf.Clone();
        new Random(13).NextBytes(copy.AsSpan(copy.Length - 1024));
        return copy;
    }
}
