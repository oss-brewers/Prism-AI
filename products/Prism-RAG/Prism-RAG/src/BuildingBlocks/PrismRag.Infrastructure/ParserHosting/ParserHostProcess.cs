using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// One parser host process (design document 05, section 5.3). It is started with the runtime's hard heap limit, announces
/// itself, and then runs one operation at a time while its time and resident memory are watched: past either limit it is
/// killed. What it writes to standard error is kept, the last lines of it for the fault, and logged.
/// </summary>
public sealed partial class ParserHostProcess : IParserHostChild
{
    private const int DiagnosticLines = 100;
    private static readonly TimeSpan _exitWait = TimeSpan.FromSeconds(2);

    private readonly Process _process;
    private readonly ParserHostFrameWriter _writer;
    private readonly ParserHostFrameReader _reader;
    private readonly Channel<ParserHostMessage> _inbox = Channel.CreateUnbounded<ParserHostMessage>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Queue<string> _diagnostics = new();
    private readonly Lock _diagnosticsLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ParserHostOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private Task _readLoop = Task.CompletedTask;
    private volatile bool _faulted;
    private volatile bool _disposed;
    private int _served;
    private long _sequence;

    private ParserHostProcess(Process process, ParserHostOptions options, TimeProvider time, ILogger logger)
    {
        _process = process;
        _options = options;
        _time = time;
        _logger = logger;
        _writer = new ParserHostFrameWriter(process.StandardInput.BaseStream);
        _reader = new ParserHostFrameReader(process.StandardOutput.BaseStream);
        ProcessId = process.Id;
    }

    /// <inheritdoc />
    public int ProcessId { get; }

    /// <summary>What the process announced.</summary>
    public ReadyMessage? Ready { get; private set; }

    /// <inheritdoc />
    public bool IsHealthy => !_faulted && !_disposed && !HasExited;

    /// <inheritdoc />
    public int RequestsServed => Volatile.Read(ref _served);

    /// <summary>The last lines the process wrote to standard error.</summary>
    public string Diagnostics
    {
        get
        {
            lock (_diagnosticsLock)
            {
                return string.Join('\n', _diagnostics);
            }
        }
    }

    private bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    /// <summary>Starts a process as the launch says and waits until it has announced itself.</summary>
    /// <exception cref="ParserHostFaultException">It could not be started, did not announce itself in time, or speaks another protocol.</exception>
    public static async Task<ParserHostProcess> StartAsync(ParserHostLaunch launch, ParserHostOptions options, TimeProvider time, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        var child = Launch(launch, options, time, logger);
        using var timeout = new CancellationTokenSource(options.StartTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            child.Begin();
            child.Ready = ParserHostProtocol.CheckHandshake(await child.FirstMessageAsync(linked.Token).ConfigureAwait(false));
            LogStarted(logger, child.ProcessId, child.Ready.Parsers.Count, child.Ready.Analyzers.Count);
            return child;
        }
        catch (Exception exception) when (exception is ParserHostProtocolException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            var diagnostics = child.Diagnostics;
            await child.AbandonAsync().ConfigureAwait(false);
            var message = exception is OperationCanceledException
                ? $"The parser host did not announce itself within {options.StartTimeout.TotalSeconds:0} seconds."
                : $"The parser host could not be used: {exception.Message}";
            throw new ParserHostFaultException(ParserHostFaultReason.StartFailed, message, diagnostics, exception);
        }
        catch
        {
            await child.AbandonAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<ParserHostMessage> SendAsync(ParserHostMessage request, IProgress<ProgressMessage>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsHealthy)
            {
                throw Fault(ParserHostFaultReason.Crashed, "The parser host process has ended.");
            }

            var id = request.Id ?? string.Create(CultureInfo.InvariantCulture, $"op-{Interlocked.Increment(ref _sequence)}");
            request = request with { Id = id };
            if (request is not PingMessage)
            {
                Interlocked.Increment(ref _served);
            }

            try
            {
                await _writer.WriteAsync(request, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw Fault(ParserHostFaultReason.Crashed, $"The parser host process could not be reached: {exception.Message}", exception);
            }

            var started = _time.GetTimestamp();
            var reply = ReceiveAsync(id, progress);
            while (true)
            {
                var tick = Task.Delay(_options.MonitorInterval, _time, CancellationToken.None);
                if (await Task.WhenAny(reply, tick).ConfigureAwait(false) == reply)
                {
                    return await reply.ConfigureAwait(false);
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    await CancelAsync(id, reply).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (_time.GetElapsedTime(started) > _options.TimeLimit)
                {
                    Kill();
                    await ObserveAsync(reply).ConfigureAwait(false);
                    throw Fault(ParserHostFaultReason.TimeLimit, $"The parser host ran the operation for longer than the limit of {Describe(_options.TimeLimit)} and was stopped.");
                }

                var resident = ResidentBytes();
                if (resident > (long)_options.MemoryLimitMegabytes * 1024 * 1024)
                {
                    Kill();
                    await ObserveAsync(reply).ConfigureAwait(false);
                    throw Fault(ParserHostFaultReason.MemoryLimit, $"The parser host used {resident / (1024 * 1024)} MiB, more than the limit of {_options.MemoryLimitMegabytes} MiB, and was stopped.");
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!HasExited)
        {
            try
            {
                using var shutdown = new CancellationTokenSource(_exitWait, _time);
                await _writer.WriteAsync(new ShutdownMessage(), shutdown.Token).ConfigureAwait(false);
                await _process.WaitForExitAsync(shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // It did not stop when asked; it is stopped.
            }

            Kill();
        }

        await ObserveAsync(_readLoop).ConfigureAwait(false);
        _process.Dispose();
        _writer.Dispose();
        _gate.Dispose();
    }

#pragma warning disable CA2000 // The process is handed to the ParserHostProcess, which disposes it; the caller disposes that.
    private static ParserHostProcess Launch(ParserHostLaunch launch, ParserHostOptions options, TimeProvider time, ILogger logger)
    {
        var process = new Process { StartInfo = launch.ToStartInfo(), EnableRaisingEvents = true };
        try
        {
            process.Start();
            return new ParserHostProcess(process, options, time, logger);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            process.Dispose();
            throw new ParserHostFaultException(ParserHostFaultReason.StartFailed, $"The parser host '{launch.FileName}' could not be started: {exception.Message}", innerException: exception);
        }
    }
#pragma warning restore CA2000

    private static string Describe(TimeSpan span) => span.TotalMinutes >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{span.TotalMinutes:0.#} minutes")
        : string.Create(CultureInfo.InvariantCulture, $"{span.TotalSeconds:0.#} seconds");

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.WaitAsync(_exitWait).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The outcome of a task that is given up is not wanted, whatever it is; it must only not go unobserved.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private async Task AbandonAsync()
    {
        _faulted = true;
        Kill();
        await DisposeAsync().ConfigureAwait(false);
    }

    private void Begin()
    {
        _process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not { } data)
            {
                return;
            }

            lock (_diagnosticsLock)
            {
                _diagnostics.Enqueue(data.Length > 2000 ? data[..2000] : data);
                while (_diagnostics.Count > DiagnosticLines)
                {
                    _diagnostics.Dequeue();
                }
            }

            LogChildOutput(_logger, ProcessId, data);
        };
        _process.BeginErrorReadLine();
        _readLoop = Task.Run(ReadLoopAsync);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _reader.ReadAsync(CancellationToken.None).ConfigureAwait(false) is { } message)
            {
                _inbox.Writer.TryWrite(message);
            }

            _inbox.Writer.TryComplete();
        }
        catch (Exception exception) when (exception is ParserHostProtocolException or IOException or ObjectDisposedException)
        {
            _inbox.Writer.TryComplete(exception);
        }
    }

    private async Task<ParserHostMessage?> FirstMessageAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _inbox.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException closed) when (closed.InnerException is ParserHostProtocolException protocol)
        {
            throw protocol;
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    private async Task<ParserHostMessage> ReceiveAsync(string id, IProgress<ProgressMessage>? progress)
    {
        while (true)
        {
            ParserHostMessage message;
            try
            {
                message = await _inbox.Reader.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (ChannelClosedException closed)
            {
                if (closed.InnerException is ParserHostProtocolException protocol)
                {
                    Kill();
                    throw Fault(ParserHostFaultReason.ProtocolViolation, $"The parser host broke the protocol and was stopped: {protocol.Message}", protocol);
                }

                throw Fault(ParserHostFaultReason.Crashed, await ExitDescriptionAsync().ConfigureAwait(false));
            }

            switch (message)
            {
                // A reply to an operation that was given up earlier is no longer wanted.
                case { } other when other.Id != id:
                    continue;
                case ProgressMessage report:
                    progress?.Report(report);
                    continue;
                case ResultMessage or ErrorMessage:
                    return message;
                default:
                    Kill();
                    throw Fault(ParserHostFaultReason.ProtocolViolation, $"The parser host answered with a '{message.GetType().Name}' message and was stopped.");
            }
        }
    }

    private async Task CancelAsync(string id, Task<ParserHostMessage> reply)
    {
        try
        {
            await _writer.WriteAsync(new CancelMessage { Id = id }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The process is gone already.
        }

        var grace = Task.Delay(_options.CancellationGrace, _time, CancellationToken.None);
        if (await Task.WhenAny(reply, grace).ConfigureAwait(false) == reply && reply.IsCompletedSuccessfully)
        {
            return;
        }

        // A child that does not stop when asked is not trusted with another operation.
        _faulted = true;
        Kill();
        await ObserveAsync(reply).ConfigureAwait(false);
    }

    private async Task<string> ExitDescriptionAsync()
    {
        try
        {
            using var wait = new CancellationTokenSource(_exitWait, _time);
            await _process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return string.Create(CultureInfo.InvariantCulture, $"The parser host process exited with code {_process.ExitCode} while it ran the operation.");
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
        {
            return "The parser host process stopped answering while it ran the operation.";
        }
    }

    private long ResidentBytes()
    {
        try
        {
            _process.Refresh();
            return _process.WorkingSet64;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It has exited already.
        }
    }

    private ParserHostFaultException Fault(ParserHostFaultReason reason, string message, Exception? innerException = null)
    {
        _faulted = true;
        var diagnostics = Diagnostics;
        LogFault(_logger, ProcessId, reason, message, diagnostics);
        return new ParserHostFaultException(reason, message, diagnostics, innerException);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Parser host {ProcessId} started with {Parsers} parsers and {Analyzers} layout analysers.")]
    private static partial void LogStarted(ILogger logger, int processId, int parsers, int analyzers);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Parser host {ProcessId}: {Line}")]
    private static partial void LogChildOutput(ILogger logger, int processId, string line);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Parser host {ProcessId} was given up ({Reason}): {Message} Its last diagnostics: {Diagnostics}")]
    private static partial void LogFault(ILogger logger, int processId, ParserHostFaultReason reason, string message, string diagnostics);
}

/// <summary>How a parser host process is started: the program, its arguments and its environment.</summary>
/// <param name="FileName">The program: the parser host itself, or the .NET host that runs its assembly.</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="Environment">The variables set in its environment.</param>
public sealed record ParserHostLaunch(string FileName, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>The name of the parser host's assembly.</summary>
    public const string AssemblyName = "PrismRag.ParserHost";

    // The child inherits the worker's environment but for the settings and secrets of the platform, which it does not need
    // and must not see; the settings it needs are given to it explicitly.
    private static readonly string[] _withheldPrefixes = ["Prism__Rag__", "PRISM_RAG_", "ConnectionStrings__", "OTEL_"];

    /// <summary>The folder the child runs in, or null for the worker's.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Finds the parser host: the configured path when there is one; otherwise, next to this host, its assembly run by the
    /// .NET host when this host runs that way, or else its own executable, or else its assembly run by <c>dotnet</c>.
    /// </summary>
    /// <exception cref="ParserHostFaultException">No parser host is installed where it is looked for.</exception>
    public static (string FileName, IReadOnlyList<string> Arguments) Locate(string? configuredPath, string baseDirectory, string? currentProcessPath, string? dotnetHostPath)
    {
        ArgumentNullException.ThrowIfNull(baseDirectory);
        var dotnet = dotnetHostPath
            ?? (currentProcessPath is not null && Path.GetFileNameWithoutExtension(currentProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? currentProcessPath : null);

        if (configuredPath is not null)
        {
            var full = Path.GetFullPath(configuredPath, baseDirectory);
            return full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? (dotnet ?? "dotnet", [full]) : (full, []);
        }

        var assembly = Path.Combine(baseDirectory, AssemblyName + ".dll");
        var executable = Path.Combine(baseDirectory, OperatingSystem.IsWindows() ? AssemblyName + ".exe" : AssemblyName);
        if (File.Exists(assembly) && dotnet is not null)
        {
            return (dotnet, [assembly]);
        }

        if (File.Exists(executable))
        {
            return (executable, []);
        }

        if (File.Exists(assembly))
        {
            return ("dotnet", [assembly]);
        }

        throw new ParserHostFaultException(ParserHostFaultReason.StartFailed, $"The parser host is not installed: neither '{executable}' nor '{assembly}' exists. Set '{ParserHostOptions.Section}:{nameof(ParserHostOptions.ExecutablePath)}' to its path.");
    }

    /// <summary>The start information of the process.</summary>
    public ProcessStartInfo ToStartInfo()
    {
        var start = new ProcessStartInfo(FileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (WorkingDirectory is not null)
        {
            start.WorkingDirectory = WorkingDirectory;
        }

        foreach (var argument in Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var name in start.Environment.Keys.Where(name => _withheldPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        return start;
    }
}

/// <summary>Starts real parser host processes, as the launch says.</summary>
/// <param name="launch">How to start one; read once, at the first start.</param>
/// <param name="options">The limits.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">Where the processes' diagnostics go.</param>
public sealed class ParserHostProcessFactory(Func<ParserHostLaunch> launch, ParserHostOptions options, TimeProvider time, ILogger<ParserHostProcess> logger) : IParserHostChildFactory
{
    private readonly Lazy<ParserHostLaunch> _launch = new(launch);

    /// <inheritdoc />
    public async Task<IParserHostChild> StartAsync(CancellationToken cancellationToken)
    {
        ParserHostLaunch resolved;
        try
        {
            resolved = _launch.Value;
        }
        catch (Exception exception) when (exception is not ParserHostFaultException)
        {
            throw new ParserHostFaultException(ParserHostFaultReason.StartFailed, $"The parser host could not be prepared: {exception.Message}", innerException: exception);
        }

        return await ParserHostProcess.StartAsync(resolved, options, time, logger, cancellationToken).ConfigureAwait(false);
    }
}
