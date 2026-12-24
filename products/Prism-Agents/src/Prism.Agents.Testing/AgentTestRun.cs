using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Runs;

namespace Prism.Agents.Testing;

/// <summary>A run that <see cref="AgentTestHost.RunAsync(string, string, CancellationToken)"/> ran to its end: its result, its events and its tool
/// calls, with assertions that fail with a readable account of what the run did (design 13, section 4; EVL-5; WP-8.6). The assertions throw
/// <see cref="AgentTestAssertionException"/>, which any test framework reports as a failure.</summary>
public sealed class AgentTestRun
{
    private static readonly JsonSerializerOptions Compact = new(AIJsonUtilities.DefaultOptions) { WriteIndented = false };

    internal AgentTestRun(RunResult result, IReadOnlyList<RunEvent> events)
    {
        Result = result;
        Events = events;
        var results = result.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => r.Result, StringComparer.Ordinal);
        ToolCalls = [.. result.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Select(c => new AgentTestToolCall(c.Name, c.CallId, c.Arguments is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(c.Arguments, StringComparer.Ordinal), results.GetValueOrDefault(c.CallId)))];
    }

    /// <summary>The run's result.</summary>
    public RunResult Result { get; }

    /// <summary>The run's events, in order of their sequence.</summary>
    public IReadOnlyList<RunEvent> Events { get; }

    /// <summary>The tool calls the model asked for, in order, each with the result it was given.</summary>
    public IReadOnlyList<AgentTestToolCall> ToolCalls { get; }

    /// <summary>How the run ended.</summary>
    public RunStatus Status => Result.Status;

    /// <summary>Why the run ended.</summary>
    public RunEndReason EndReason => Result.EndReason;

    /// <summary>The run's final answer.</summary>
    public string? Output => Result.Output;

    /// <summary>Asserts why the run ended.</summary>
    /// <param name="reason">The expected end reason.</param>
    /// <returns>This run.</returns>
    /// <exception cref="AgentTestAssertionException">It ended for another reason.</exception>
    public AgentTestRun ShouldHaveEndedWith(RunEndReason reason)
    {
        if (EndReason != reason)
        {
            throw Fail($"Expected the run to end with {reason}, but it ended with {EndReason} ({Status}){(Result.Error is { } error ? $": {error.Code} {error.Message}" : ".")}");
        }

        return this;
    }

    /// <summary>Asserts that a tool was called, with arguments that include the given ones where they are given.</summary>
    /// <param name="tool">The tool's name.</param>
    /// <param name="arguments">Arguments the call must have, by name, such as an anonymous object <c>new { order = "ORD-1" }</c>; any when null.</param>
    /// <param name="times">How many such calls are expected; at least one when null.</param>
    /// <returns>This run.</returns>
    /// <exception cref="AgentTestAssertionException">No such call, or not as many.</exception>
    public AgentTestRun ShouldHaveCalled(string tool, object? arguments = null, int? times = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        var expected = arguments is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(arguments, Compact);
        var matching = ToolCalls.Count(c => string.Equals(c.Tool, tool, StringComparison.Ordinal) && (expected is null || Includes(c.Arguments, expected.Value)));
        if (times is { } count ? matching != count : matching == 0)
        {
            var what = expected is null ? $"'{tool}'" : $"'{tool}' with {JsonSerializer.Serialize(expected.Value, Compact)}";
            throw Fail(string.Create(CultureInfo.InvariantCulture, $"Expected {(times is { } n ? $"{n} call(s)" : "a call")} of {what}, but found {matching}."));
        }

        return this;
    }

    /// <summary>Asserts that a tool was not called.</summary>
    /// <param name="tool">The tool's name.</param>
    /// <returns>This run.</returns>
    /// <exception cref="AgentTestAssertionException">It was.</exception>
    public AgentTestRun ShouldNotHaveCalled(string tool) => ShouldHaveCalled(tool, times: 0);

    /// <summary>Asserts that the run emitted an event of a type, matching a condition where one is given.</summary>
    /// <typeparam name="TEvent">The event's type, such as <see cref="ToolCompletedEvent"/>.</typeparam>
    /// <param name="match">The condition; any event of the type when null.</param>
    /// <returns>The first matching event.</returns>
    /// <exception cref="AgentTestAssertionException">No such event.</exception>
    public TEvent ShouldHaveEmitted<TEvent>(Func<TEvent, bool>? match = null)
        where TEvent : RunEvent =>
        Events.OfType<TEvent>().FirstOrDefault(e => match is null || match(e))
        ?? throw Fail($"Expected an event of type {typeof(TEvent).Name}{(match is null ? string.Empty : " that matches the condition")}, but none was emitted.");

    /// <summary>What the run did, as lines: its end, its tool calls and its events.</summary>
    /// <returns>The account.</returns>
    public override string ToString()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Run {Result.Run} ended {Status} with {EndReason} after {Result.Steps} step(s).").AppendLine();
        foreach (var call in ToolCalls)
        {
            text.Append(CultureInfo.InvariantCulture, $"  tool {call.Tool}({JsonSerializer.Serialize(call.Arguments, Compact)})").AppendLine();
        }

        text.Append("  events: ").Append(string.Join(", ", Events.Select(e => e.Type)));
        return text.ToString();
    }

    private AgentTestAssertionException Fail(string message) => new(message + Environment.NewLine + this);

    // Whether every member of the expected object is an argument of the call with the same JSON value.
    private static bool Includes(IReadOnlyDictionary<string, object?> actual, JsonElement expected)
    {
        if (expected.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var member in expected.EnumerateObject())
        {
            if (!actual.TryGetValue(member.Name, out var value))
            {
                return false;
            }

            var element = value is JsonElement json ? json : JsonSerializer.SerializeToElement(value, Compact);
            if (!JsonElement.DeepEquals(element, member.Value))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A tool call of a test run.</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="CallId">The call's identifier.</param>
/// <param name="Arguments">The arguments the model gave.</param>
/// <param name="Result">The result the model was given; null when it got none.</param>
public sealed record AgentTestToolCall(string Tool, string CallId, IReadOnlyDictionary<string, object?> Arguments, object? Result);

/// <summary>An assertion of the testing package that did not hold.</summary>
public sealed class AgentTestAssertionException : Exception
{
    /// <summary>Creates the exception.</summary>
    public AgentTestAssertionException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was expected, and what the run did.</param>
    public AgentTestAssertionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="inner">The cause.</param>
    public AgentTestAssertionException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
