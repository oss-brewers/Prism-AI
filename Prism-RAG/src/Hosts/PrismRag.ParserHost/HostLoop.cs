using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.ParserHost;

/// <summary>
/// The protocol loop of the parser host (design document 05, section 5.3). It announces the host, then reads messages:
/// an operation runs in the background, one at a time, while a <c>cancel</c> or a <c>ping</c> is answered at once;
/// <c>shutdown</c> or the end of the input stops it. Every failure of an operation becomes an <c>error</c> reply with its
/// kind, except one after which the process cannot carry on, such as running out of memory: then the loop ends with
/// <see cref="ParserHostExitCodes.Fatal"/> and the worker sees the process exit.
/// </summary>
internal sealed partial class HostLoop(Stream input, Stream output, ParseRequestHandler parse, AnalyzePageRequestHandler analyze, ILogger<HostLoop> logger, ThumbnailRequestHandler? thumbnails = null, RenderPagesRequestHandler? pages = null)
{
    private static readonly TimeSpan _stopWait = TimeSpan.FromSeconds(5);

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        using var writer = new ParserHostFrameWriter(output);
        var reader = new ParserHostFrameReader(input);
        var fatal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Operation? running = null;
        await writer.WriteAsync(new ReadyMessage(ParserHostProtocol.Version, Environment.ProcessId, parse.ParserIds, analyze.AnalyzerIds), cancellationToken).ConfigureAwait(false);

        try
        {
            while (true)
            {
                var next = reader.ReadAsync(cancellationToken).AsTask();
                if (await Task.WhenAny(next, fatal.Task).ConfigureAwait(false) == fatal.Task)
                {
                    return await fatal.Task.ConfigureAwait(false);
                }

                ParserHostMessage? message;
                try
                {
                    message = await next.ConfigureAwait(false);
                }
                catch (ParserHostProtocolException exception)
                {
                    LogProtocolError(logger, exception.Message);
                    return ParserHostExitCodes.ProtocolError;
                }

                switch (message)
                {
                    case null or ShutdownMessage:
                        return ParserHostExitCodes.Stopped;
                    case CancelMessage cancel:
                        if (running is { } current && current.Id == cancel.Id)
                        {
                            current.Cancel();
                        }

                        break;
                    case PingMessage ping:
                        await writer.WriteAsync(PingHandler.Answer(ping), cancellationToken).ConfigureAwait(false);
                        break;
                    case ParseMessage or AnalyzePageMessage or ThumbnailMessage or RenderPagesMessage when message.Id is null:
                        LogProtocolError(logger, "An operation came without an id.");
                        return ParserHostExitCodes.ProtocolError;
                    case ParseMessage or AnalyzePageMessage or ThumbnailMessage or RenderPagesMessage when running is { IsCompleted: false, Replied: false }:
                        await writer.WriteAsync(new ErrorMessage(ParserHostErrorKind.Permanent, "The parser host runs one operation at a time.") { Id = message.Id }, cancellationToken).ConfigureAwait(false);
                        break;
                    case ParseMessage or AnalyzePageMessage or ThumbnailMessage or RenderPagesMessage:
                        // An operation that has replied is only ending: the worker may send the next one at once.
                        if (running is not null)
                        {
                            await running.EndedAsync().ConfigureAwait(false);
                            running.Dispose();
                        }

#pragma warning disable CA2000 // The operation is disposed when the next one starts or the loop ends.
                        running = Start(message, writer, fatal, cancellationToken);
#pragma warning restore CA2000
                        break;
                    default:
                        await writer.WriteAsync(new ErrorMessage(ParserHostErrorKind.Permanent, $"The parser host does not take '{message.GetType().Name}' messages.") { Id = message.Id }, cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
        }
        finally
        {
            if (running is not null)
            {
                await running.StopAsync(_stopWait, CancellationToken.None).ConfigureAwait(false);
                running.Dispose();
            }
        }
    }

    private Operation Start(ParserHostMessage message, ParserHostFrameWriter writer, TaskCompletionSource<int> fatal, CancellationToken cancellationToken)
    {
#pragma warning disable CA2000 // The token source belongs to the operation, which disposes it.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
#pragma warning restore CA2000
        var replied = new StrongBox<bool>();
        var task = Task.Run(() => RunOperationAsync(message, writer, fatal, replied, stop.Token), CancellationToken.None);
        return new Operation(message.Id!, stop, task, replied);
    }

    private async Task RunOperationAsync(ParserHostMessage message, ParserHostFrameWriter writer, TaskCompletionSource<int> fatal, StrongBox<bool> replied, CancellationToken cancellationToken)
    {
        var id = message.Id!;
        var reports = Channel.CreateUnbounded<ProgressMessage>(new UnboundedChannelOptions { SingleReader = true });
        var pump = PumpAsync(reports.Reader, writer, id);
        var progress = new ChannelProgress(reports.Writer);
        ParserHostMessage reply;
        try
        {
            reply = message switch
            {
                ParseMessage request => await parse.RunAsync(request, progress, cancellationToken).ConfigureAwait(false),
                AnalyzePageMessage request => await analyze.RunAsync(request, cancellationToken).ConfigureAwait(false),
                ThumbnailMessage request => await (thumbnails ?? new ThumbnailRequestHandler([])).RunAsync(request, cancellationToken).ConfigureAwait(false),
                RenderPagesMessage request => await (pages ?? new RenderPagesRequestHandler([], new ParserHostOptions())).RunAsync(request, cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidOperationException("Only operations are started."),
            };
        }
        catch (Exception exception) when (IsFatal(exception))
        {
            LogFatal(logger, exception);
            fatal.TrySetResult(ParserHostExitCodes.Fatal);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reply = new ErrorMessage(ParserHostErrorKind.Cancelled, "The operation was cancelled.");
        }
        catch (TransientPortException exception)
        {
            reply = new ErrorMessage(ParserHostErrorKind.Transient, exception.Message);
        }
        catch (PortException exception)
        {
            reply = new ErrorMessage(ParserHostErrorKind.Permanent, exception.Message);
        }
#pragma warning disable CA1031 // Whatever a parser throws is the file's failure, and is reported as such; the process carries on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            reply = new ErrorMessage(ParserHostErrorKind.Permanent, $"The file could not be parsed: {exception.Message}");
        }

        // Every report goes before the reply.
        reports.Writer.TryComplete();
        await pump.ConfigureAwait(false);
        Volatile.Write(ref replied.Value, true);
        try
        {
            await writer.WriteAsync(reply with { Id = id }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            // The worker has gone; the loop ends when its input does.
            LogReplyLost(logger, id, exception.Message);
        }
    }

    private static bool IsFatal(Exception exception) => exception is OutOfMemoryException or InsufficientExecutionStackException;

    private async Task PumpAsync(ChannelReader<ProgressMessage> reports, ParserHostFrameWriter writer, string id)
    {
        await foreach (var report in reports.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            try
            {
                await writer.WriteAsync(report with { Id = id }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                LogReplyLost(logger, id, exception.Message);
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The worker broke the protocol: {Reason}")]
    private static partial void LogProtocolError(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The parser host cannot carry on after this failure and stops.")]
    private static partial void LogFatal(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reply to operation {Id} could not be written: {Reason}")]
    private static partial void LogReplyLost(ILogger logger, string id, string reason);

    private sealed class ChannelProgress(ChannelWriter<ProgressMessage> reports) : IProgress<ProgressMessage>
    {
        public void Report(ProgressMessage value) => reports.TryWrite(value);
    }

    private sealed class Operation(string id, CancellationTokenSource stop, Task task, StrongBox<bool> replied) : IDisposable
    {
        public string Id { get; } = id;

        public bool IsCompleted => task.IsCompleted;

        /// <summary>True once the operation is writing its reply, after which it only ends.</summary>
        public bool Replied => Volatile.Read(ref replied.Value);

        public Task EndedAsync() => task;

        public void Cancel() => stop.Cancel();

        public async Task StopAsync(TimeSpan wait, CancellationToken cancellationToken)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAny(task, Task.Delay(wait, cancellationToken)).ConfigureAwait(false);
        }

        public void Dispose() => stop.Dispose();
    }
}
