using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Definition;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Models;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>What the tests of WP-2.3, WP-2.4 and WP-2.10 share: logs that a test reads, tools that say when they are called, and a host that
/// logs to them.</summary>
internal static class ExecutionRigs
{
    /// <summary>The rig of WP-1.5 (<see cref="Steppers.RigAsync"/>), with settings of the tools' own: <c>find_order</c> read-only,
    /// <c>refund_order</c> state-changing and <c>close_account</c> destructive.</summary>
    /// <param name="script">The model's script.</param>
    /// <param name="find">The settings of <c>find_order</c>.</param>
    /// <param name="refund">The settings of <c>refund_order</c>.</param>
    /// <param name="agent">More of the agent's definition.</param>
    /// <param name="host">More of the host.</param>
    /// <param name="runHost">Whether runs start on the in-process host.</param>
    /// <param name="finds">What <c>find_order</c> returns, in order; <c>order 42: shipped on Monday</c> when null.</param>
    public static async Task<Rig> ToolRigAsync(ScriptedResponse[] script, Action<ToolOptions>? find = null, Action<ToolOptions>? refund = null, Action<AgentBuilder>? agent = null,
        Action<AgentTestHost.Builder>? host = null, bool runHost = false, object?[]? finds = null)
    {
        var findTool = new FakeTool("find_order", "Finds an order.").Returns(finds ?? ["order 42: shipped on Monday"]);
        var refundTool = new FakeTool("refund_order", "Refunds an order.").Returns("refunded");
        var closeTool = new FakeTool("close_account", "Closes an account.").Returns("closed");
        var recording = new RecordingGateway();
        var builder = AgentTestHost.Create()
            .WithModel("helper", script)
            .WithTool(findTool).WithTool(refundTool).WithTool(closeTool)
            .WithAgent("support", a =>
            {
                a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                    .AddTool(findTool, ToolRisk.ReadOnly, find ?? (_ => { })).AddTool(refundTool, ToolRisk.StateChanging, refund ?? (_ => { }))
                    .AddTool(closeTool, ToolRisk.Destructive);
                agent?.Invoke(a);
            })
            .RecordingRequests(recording);
        if (!runHost)
        {
            builder.Idle();
        }

        host?.Invoke(builder);
        return new Rig(await builder.BuildAsync(Steppers.Ct), recording, findTool, refundTool, closeTool);
    }

    /// <summary>The host logs to the provider given.</summary>
    public static AgentTestHost.Builder LoggingTo(this AgentTestHost.Builder builder, CapturedLogs logs) =>
        builder.WithServices(s => s.AddLogging(b => b.AddProvider(logs)));
}

/// <summary>Every log record of a host, with its exception.</summary>
internal sealed class CapturedLogs : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Records { get; } = new();

    /// <summary>Every record's text, its exception's message included.</summary>
    public string All => string.Join("\n", Records.Select(r => r.Message + (r.Exception is { } e ? " | " + e.Message : string.Empty)));

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLogs logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Records.Enqueue((logLevel, formatter(state, exception), exception));
    }
}

/// <summary>A tool that says when it is called, and then waits: until its token is cancelled, or for ever when it ignores the token.</summary>
internal sealed class WaitingTool(string name, bool ignoresCancellation = false) : AIFunction
{
    private static readonly JsonElement Schema = JsonElement.Parse("""{"type":"object"}""");
    private int _calls;

    public override string Name { get; } = name;

    public override string Description => "A tool that does not answer.";

    public override JsonElement JsonSchema => Schema;

    public TaskCompletionSource Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls => Volatile.Read(ref _calls);

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
        Called.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, ignoresCancellation ? CancellationToken.None : cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The delay's own callback may run first, and its continuation inline, so that the registration above is disposed before its
            // callback runs: the cancellation is noted here too, before the tool returns.
            Cancelled.TrySetResult();
            throw;
        }

        return "never";
    }
}

/// <summary>A tool that returns what its function makes of each call.</summary>
internal sealed class ReturningTool(string name, Func<AIFunctionArguments, object?> result) : AIFunction
{
    private static readonly JsonElement Schema = JsonElement.Parse("""{"type":"object"}""");

    public override string Name { get; } = name;

    public override string Description => "A tool that returns what the test gives it.";

    public override JsonElement JsonSchema => Schema;

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => ValueTask.FromResult(result(arguments));
}
