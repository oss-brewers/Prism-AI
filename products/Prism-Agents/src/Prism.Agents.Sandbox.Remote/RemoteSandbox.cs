using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Prism.Agents.Sandbox.Remote;

/// <summary>A sandbox of an executor (design 10, section 8): a session the executor keeps for the tenant and the session, or, with an executor
/// that keeps none, a sandbox for each execution, whose files travel inline. Files are streamed with the executor's file routes where it
/// offers them; otherwise they are held, within the limits of one execution, until the execution that carries them. An execution is sent once,
/// and a connection lost during it is a failed execution, never retried, since the code may have run.</summary>
internal sealed class RemoteSandbox : ISandbox
{
    private readonly RemoteSandboxProvider _provider;
    private readonly RemoteExecutor _executor;
    private readonly SandboxSpec _spec;
    private readonly string? _sessionId;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<(string Name, byte[] Content)> _pending = [];
    private Dictionary<string, byte[]> _lastFiles = new(StringComparer.Ordinal);

    public RemoteSandbox(RemoteSandboxProvider provider, RemoteExecutor executor, SandboxSpec spec, string? sessionId, SandboxIsolation isolation, string? imageDigest, bool isNew)
    {
        _provider = provider;
        _executor = executor;
        _spec = spec;
        _sessionId = sessionId;
        Isolation = isolation;
        ImageDigest = imageDigest ?? string.Empty;
        IsNew = isNew;
        Id = sessionId is null ? $"remote-{Guid.NewGuid():N}" : $"remote-{sessionId[..16]}";
    }

    public string Id { get; }

    /// <summary>The level of the executor's sandbox, as it last reported it and as far as it is trusted.</summary>
    public SandboxIsolation Isolation { get; private set; }

    /// <summary>The image the executor last reported; empty where it names none, as an executor of 1.0 does.</summary>
    public string ImageDigest { get; private set; }

    public bool IsNew { get; }

    private bool Streams => _sessionId is not null && _executor.FileStreams;

    public async ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        CheckName(name);
        if (length > _spec.Limits.FileBytes)
        {
            throw new PermanentPortException($"The file '{name}' has {length} bytes, above the limit of {_spec.Limits.FileBytes} bytes a file.");
        }

        if (Streams)
        {
            using var body = new StreamContent(new KeptOpenStream(content));
            body.Headers.ContentLength = length;
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            await _gate.WaitAsync(ct);
            try
            {
                using var request = await _provider.RequestAsync(HttpMethod.Put, $"sessions/{_sessionId}/files/{Escape(name)}", body, ct);
                using var response = await SendOnceAsync(_provider.Client, request, "the file route", null, ct);
                await _provider.EnsureAsync(response, "the file route", execution: false, ct);
            }
            finally
            {
                _gate.Release();
            }

            return;
        }

        // Inline: the file goes with the next execution, within the limits of one execution.
        var bytes = await ReadBoundedAsync(content, length, ct);
        lock (_pending)
        {
            if (_pending.Count + 1 > _spec.Limits.ExecutionFiles || _pending.Sum(p => (long)p.Content.Length) + bytes.Length > _spec.Limits.ExecutionFileBytes)
            {
                throw new PermanentPortException($"The file '{name}' would pass the limits of the files of one execution.");
            }

            _pending.RemoveAll(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            _pending.Add((name, bytes));
        }
    }

    public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.Language, _spec.Language, StringComparison.OrdinalIgnoreCase))
        {
            throw new PermanentPortException($"The sandbox runs '{_spec.Language}', not '{request.Language}'.");
        }

        var wallClock = request.TimeLimit is { } asked && asked < _spec.Limits.WallClock ? asked : _spec.Limits.WallClock;
        await _gate.WaitAsync(ct);
        try
        {
            List<(string Name, byte[] Content)> files;
            lock (_pending)
            {
                files = [.. _pending];
                _pending.Clear();
            }

            var limits = RemoteProtocol.LimitsOf(_spec.Limits, wallClock);
            var message = new ExecuteMessage
            {
                Language = _spec.Language,
                Code = request.Code,
                Inputs = request.Inputs,
                Files = [.. files.Select(f => new ProtocolFile(f.Name, Convert.ToBase64String(f.Content)))],
                TimeoutMs = limits.TimeoutMs!.Value,
                MemoryBytes = limits.MemoryBytes,
                AllowNetwork = !_spec.Network.IsClosed,
                Limits = limits with { TimeoutMs = null, MemoryBytes = null },
                Network = RemoteSandboxProvider.NetworkOf(_spec.Network),
                Session = _sessionId is null ? null : new ProtocolSession(_sessionId, RemoteSandboxProvider.Seconds(_spec.IdleLimit)),
                MinimumIsolation = RemoteProtocol.NameOf(_spec.MinimumIsolation),
            };

            var started = _provider.Time.GetTimestamp();
            using var client = _provider.ExecutionClient(wallClock);
            using var post = await _provider.RequestAsync(HttpMethod.Post, "execute", JsonContent.Create(message, options: RemoteProtocol.Json), ct);
            ExecuteAnswer answer;
            using (var response = await SendOnceAsync(client, post, "execute", wallClock, ct))
            {
                await _provider.EnsureAsync(response, "execute", execution: true, ct);
                // Both streams, escaped, and the inline files of the execution, in base64, with room for the rest of the answer.
                var bound = (_spec.Limits.OutputBytes * 2 * 6) + (_spec.Limits.ExecutionFileBytes * 4 / 3) + (1024 * 1024);
                answer = await ReadOnceAsync(response, bound, wallClock, ct);
            }

            return Map(answer, _provider.Time.GetElapsedTime(started));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct)
    {
        if (!Streams)
        {
            return [.. _lastFiles.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new SandboxFileInfo(f.Key, f.Value.Length))];
        }

        await _gate.WaitAsync(ct);
        try
        {
            var answer = await _provider.SendAsync<FileListAnswer>(HttpMethod.Get, $"sessions/{_sessionId}/files", null, retry: true, ct);
            return [.. (answer.Files ?? []).Select(f => new SandboxFileInfo(f.Name, f.Length))];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct)
    {
        CheckPath(name);
        if (!Streams)
        {
            return _lastFiles.TryGetValue(name, out var content)
                ? content.Length > _spec.Limits.FileBytes
                    ? throw new PermanentPortException($"The file '{name}' has {content.Length} bytes, above the limit of {_spec.Limits.FileBytes}.")
                    : new MemoryStream(content, writable: false)
                : throw new PermanentPortException($"The sandbox has no file '{name}'.");
        }

        await _gate.WaitAsync(ct);
        HttpResponseMessage? response = null;
        try
        {
            using var request = await _provider.RequestAsync(HttpMethod.Get, $"sessions/{_sessionId}/files/{EscapePath(name)}", null, ct);
            response = await SendOnceAsync(_provider.Client, request, "the file route", null, ct);
            await _provider.EnsureAsync(response, "the file route", execution: false, ct);
            if (response.Content.Headers.ContentLength > _spec.Limits.FileBytes)
            {
                throw new PermanentPortException($"The file '{name}' has {response.Content.Headers.ContentLength} bytes, above the limit of {_spec.Limits.FileBytes}.");
            }

            var stream = await response.Content.ReadAsStreamAsync(ct);
            var bounded = new BoundedResponseStream(stream, response, _spec.Limits.FileBytes, name);
            response = null;
            return bounded;
        }
        finally
        {
            response?.Dispose();
            _gate.Release();
        }
    }

    /// <summary>The executor keeps a session's sandbox until the session ends or goes idle; a sandbox of one execution is already gone.</summary>
    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }

    private SandboxExecution Map(ExecuteAnswer answer, TimeSpan elapsed)
    {
        if (answer.Isolation is { } reported)
        {
            Isolation = _provider.Trusted(RemoteProtocol.LevelOf(reported));
        }

        if (answer.ImageDigest is { Length: > 0 } digest)
        {
            ImageDigest = digest;
        }

        _lastFiles = (answer.Files ?? []).Where(f => IsRelative(f.Name))
            .GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => Convert.FromBase64String(g.Last().Content), StringComparer.Ordinal);
        var truncated = answer.OutputTruncated;
        string Bound(string? text)
        {
            text ??= string.Empty;
            if (text.Length <= _spec.Limits.OutputBytes)
            {
                return text;
            }

            truncated = true;
            return text[..(int)_spec.Limits.OutputBytes];
        }

        var stdout = Bound(answer.Stdout);
        var stderr = Bound(answer.Stderr);
        var reached = answer.LimitsReached?.ToList() ?? [];
        if (answer.TimedOut && !reached.Contains(nameof(SandboxLimits.WallClock)))
        {
            reached.Add(nameof(SandboxLimits.WallClock));
        }

        if (truncated && !reached.Contains(nameof(SandboxLimits.OutputBytes)))
        {
            reached.Add(nameof(SandboxLimits.OutputBytes));
        }

        var result = answer.Result is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value ? value : (JsonElement?)null;
        var duration = answer.DurationMs is { } ms and >= 0 ? TimeSpan.FromMilliseconds(ms) : elapsed;
        return new SandboxExecution(answer.ExitCode, stdout, stderr, result, duration, answer.TimedOut, truncated) { LimitsReached = reached, SessionReset = answer.SessionReset };
    }

    // An execution is sent once. A connection refused before the request left is a failure in which nothing ran; one lost after it left, or an
    // answer that did not come within the limit and the margin, is a failure of the execution, which may have run (design 10, section 8.3).
    private async Task<HttpResponseMessage> SendOnceAsync(HttpClient client, HttpRequestMessage request, string what, TimeSpan? wallClock, CancellationToken ct)
    {
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError)
        {
            throw new TransientPortException($"The executor at {_provider.Root.Host} could not be reached for {what} ({exception.HttpRequestError}); nothing ran.", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Lost(what, exception, wallClock is not null);
        }
        catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw NoAnswer(what, exception, client.Timeout, wallClock is not null);
        }
    }

    private async Task<ExecuteAnswer> ReadOnceAsync(HttpResponseMessage response, long bound, TimeSpan wallClock, CancellationToken ct)
    {
        try
        {
            return await RemoteSandboxProvider.ReadAsync<ExecuteAnswer>(response, bound, "execute", ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Lost("execute", exception, execution: true);
        }
        catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw NoAnswer("execute", exception, wallClock + _provider.Options.ExecutionMargin, execution: true);
        }
    }

    private PermanentPortException Lost(string what, Exception exception, bool execution) => new(
        $"The connection to the executor at {_provider.Root.Host} was lost during {what}"
        + (execution ? "; the program may have run, and it is not sent again." : "."), exception);

    private PermanentPortException NoAnswer(string what, Exception exception, TimeSpan waited, bool execution) => new(
        $"The executor at {_provider.Root.Host} did not answer {what} within {waited.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s"
        + (execution ? "; the program may have run, and it is not sent again." : "."), exception);

    private static async Task<byte[]> ReadBoundedAsync(Stream content, long length, CancellationToken ct)
    {
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await content.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                throw new PermanentPortException($"The file ended after {read} of the {length} bytes it was said to have.");
            }

            read += n;
        }

        return buffer;
    }

    private static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsRelative(name))
        {
            throw new PermanentPortException($"The name '{name}' is not a relative path of plain segments in the work folder.");
        }
    }

    private static void CheckPath(string name) => CheckName(name);

    private static bool IsRelative(string name) =>
        !string.IsNullOrEmpty(name) && name[0] != '/' && !name.Contains('\\', StringComparison.Ordinal) && !name.Any(char.IsControl)
        && name.Split('/').All(s => s.Length is > 0 and <= 255 && s is not ("." or ".."));

    private static string Escape(string name) => EscapePath(name);

    private static string EscapePath(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));

    /// <summary>The caller's stream, which the request does not close.</summary>
    private sealed class KeptOpenStream(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A file's content from the executor, refused past the file limit, which disposes of its answer when it is disposed of.</summary>
    private sealed class BoundedResponseStream(Stream inner, HttpResponseMessage response, long limit, string name) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Count(int read)
        {
            _read += read;
            return _read > limit ? throw new PermanentPortException($"The file '{name}' is larger than the limit of {limit} bytes.") : read;
        }
    }
}
