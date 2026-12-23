using System.Collections.Concurrent;
using System.Text.Json;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow.Probe;

// The port of design 08, section 1, as far as the probe needs it. The probe's own copies: the real types arrive with WP-1.8 and
// WP-4.1, and the probe tests the engine, not them.

/// <summary>What a host checkpoints: run, tenant, step and format version (design 08 §1).</summary>
public sealed record RunCursor(string Run, string Tenant, int Step, int FormatVersion = 1)
{
    public RunCursor Next() => this with { Step = Step + 1 };
}

/// <summary>What one advance of the stepper returns (design 08 §1).</summary>
public abstract record StepOutcome
{
    public sealed record Continue(RunCursor Next) : StepOutcome;

    public sealed record Wait(RunCursor Resume, IReadOnlyList<PendingRequest> Requests) : StepOutcome;

    public sealed record Suspend(RunCursor Resume, string Reason) : StepOutcome;

    public sealed record Finished(bool Failed, string? Reason) : StepOutcome;
}

/// <summary>A request a step waits for: an approval of a tool call, or a question to the user.</summary>
public sealed record PendingRequest(string RequestId, string Subject, string Tool, string ArgumentsJson, bool IsInput = false);

/// <summary>The answer to a request, as the segment that resumes the step carries it.</summary>
public sealed record RequestAnswer(string RequestId, ApprovalState State, string? DecidedBy, string? Reason, string? ModifiedArgumentsJson);

/// <summary>A tool call the scripted model asks for in a step.</summary>
public sealed record ProbeToolCall(string CallId, string Tool, string ArgumentsJson);

/// <summary>What a step of the scripted run does.</summary>
public abstract record StepScript
{
    /// <summary>The model answers without a tool call; the step commits.</summary>
    public sealed record Answer : StepScript;

    /// <summary>The model asks for tool calls. A call whose effective gate is not autonomous waits for approval.</summary>
    public sealed record Calls(IReadOnlyList<ProbeToolCall> ToolCalls) : StepScript;

    /// <summary>The model asks the user a question (the built-in tool <c>ask_user</c>).</summary>
    public sealed record Ask(string Question) : StepScript;

    /// <summary>The step commits, and the run is suspended after it (an operator's pause, a suspended tenant).</summary>
    public sealed record SuspendAfter(string Reason) : StepScript;

    /// <summary>The step ends the run failed: the engine has committed its end.</summary>
    public sealed record Fail(string Reason) : StepScript;
}

/// <summary>What a host lends the stepper for one advance (design 08 §1, <c>IRunSegment</c>).</summary>
public sealed record ProbeSegment(string HostInstance, IReadOnlyList<RequestAnswer> Answers, Func<string, ApprovalGate> EffectiveGate);

/// <summary>A tool the stepper executed, with the arguments it executed it with, or the rejection it returned to the model.</summary>
public sealed record ToolExecution(string Run, int Step, string CallId, string Tool, string? ArgumentsJson, bool Executed, string? Rejection);

/// <summary>
/// The scripted stand-in for the stepper of design 08, with the stores of Prism-Agents it relies on: the journal of committed steps and
/// recorded model responses. Shared by every process of a probe, as the database is, and keyed by run and step. A step is safe to advance
/// twice: a committed step returns <see cref="StepOutcome.Continue"/> at once, and a step whose model response is recorded does not call
/// the model again. A model call that is interrupted (the step's hook is cancelled) records nothing, so the next advance calls it again.
/// </summary>
public sealed class ProbeStepper
{
    private readonly ConcurrentDictionary<int, StepScript> _script = new();
    private readonly ConcurrentDictionary<(string Run, int Step), int> _modelCalls = new();
    private readonly ConcurrentDictionary<(string Run, int Step), string> _committed = new();
    private readonly ConcurrentDictionary<(string Run, int Step), byte> _responses = new();
    private readonly ConcurrentDictionary<(string Run, int Step), StepOutcome> _ends = new();
    private readonly ConcurrentDictionary<int, Func<RunCursor, CancellationToken, Task>> _hooks = new();
    private readonly ConcurrentQueue<ToolExecution> _executions = new();
    private readonly ConcurrentQueue<StepAdvance> _advances = new();

    /// <summary>The step that ends the run, completed.</summary>
    public int LastStep { get; set; } = 3;

    public void Script(int step, StepScript script) => _script[step] = script;

    /// <summary>Runs during the step's model call, before its response is recorded: a test blocks, fails or interferes here.</summary>
    public void Hook(int step, Func<RunCursor, CancellationToken, Task> hook) => _hooks[step] = hook;

    public void Unhook(int step) => _hooks.TryRemove(step, out _);

    /// <summary>How often the model was called for a step, over every run or for one.</summary>
    public int ModelCalls(int step, string? run = null) => _modelCalls.Where(kv => kv.Key.Step == step && (run is null || kv.Key.Run == run)).Sum(kv => kv.Value);

    /// <summary>How often a step was advanced, over every run or for one.</summary>
    public int AdvancesOf(int step, string? run = null) => _advances.Count(a => a.Step == step && (run is null || a.Run == run));

    /// <summary>Which process committed a step, or null.</summary>
    public string? CommittedBy(int step, string? run = null) => _committed.FirstOrDefault(kv => kv.Key.Step == step && (run is null || kv.Key.Run == run)).Value;

    public int CommittedCount(string? run = null) => _committed.Keys.Count(k => run is null || k.Run == run);

    public IReadOnlyList<ToolExecution> Executions => [.. _executions];

    /// <summary>Every advance, in order.</summary>
    public IReadOnlyList<StepAdvance> Advances => [.. _advances];

    public async ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, ProbeSegment segment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(segment);
        var key = (cursor.Run, cursor.Step);
        _advances.Enqueue(new StepAdvance(cursor.Run, cursor.Step, segment.HostInstance, segment.Answers.Count));

        // Reconciliation (design 08 §3.4): a committed step is not done again.
        if (_committed.ContainsKey(key))
        {
            return _ends.TryGetValue(key, out StepOutcome? end) ? end : Next(cursor);
        }

        // The journal returns the model's recorded response: the model is called again only if no response was recorded.
        if (!_responses.ContainsKey(key))
        {
            _modelCalls.AddOrUpdate(key, 1, (_, n) => n + 1);
            if (_hooks.TryGetValue(cursor.Step, out Func<RunCursor, CancellationToken, Task>? hook))
            {
                await hook(cursor, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _responses.TryAdd(key, 0);
        }

        StepScript script = _script.GetValueOrDefault(cursor.Step) ?? new StepScript.Answer();
        switch (script)
        {
            case StepScript.Calls calls:
                {
                    var needing = calls.ToolCalls.Where(c => segment.EffectiveGate(c.Tool).Mode != ExecutionMode.Autonomous).ToList();
                    var requests = needing.Select(c => new PendingRequest(RequestId(cursor, c.CallId), "tool:" + c.Tool, c.Tool, c.ArgumentsJson)).ToList();
                    if (requests.Any(r => segment.Answers.All(a => a.RequestId != r.RequestId)))
                    {
                        return new StepOutcome.Wait(cursor, requests);
                    }

                    if (!TryCommit(key, segment))
                    {
                        return Next(cursor);
                    }

                    foreach (ProbeToolCall call in calls.ToolCalls)
                    {
                        RequestAnswer? answer = segment.Answers.FirstOrDefault(a => a.RequestId == RequestId(cursor, call.CallId));
                        _executions.Enqueue(answer switch
                        {
                            null => new ToolExecution(cursor.Run, cursor.Step, call.CallId, call.Tool, call.ArgumentsJson, Executed: true, Rejection: null),
                            { State: ApprovalState.Approved } => new ToolExecution(cursor.Run, cursor.Step, call.CallId, call.Tool,
                                answer.ModifiedArgumentsJson ?? call.ArgumentsJson, Executed: true, Rejection: null),
                            _ => new ToolExecution(cursor.Run, cursor.Step, call.CallId, call.Tool, null, Executed: false,
                                Rejection: answer.State == ApprovalState.Expired || answer.DecidedBy is null
                                    ? "the approval expired"
                                    : $"rejected by {answer.DecidedBy}: {answer.Reason}")
                        });
                    }

                    return Next(cursor);
                }

            case StepScript.Ask ask:
                {
                    string requestId = RequestId(cursor, "ask");
                    if (segment.Answers.All(a => a.RequestId != requestId))
                    {
                        return new StepOutcome.Wait(cursor, [new PendingRequest(requestId, "input", "ask_user", JsonSerializer.Serialize(new { question = ask.Question }), IsInput: true)]);
                    }

                    TryCommit(key, segment);
                    return Next(cursor);
                }

            case StepScript.SuspendAfter suspend:
                TryCommit(key, segment);
                return new StepOutcome.Suspend(cursor.Next(), suspend.Reason);

            case StepScript.Fail fail:
                TryCommit(key, segment);
                return _ends.GetOrAdd(key, new StepOutcome.Finished(Failed: true, fail.Reason));

            default:
                TryCommit(key, segment);
                return Next(cursor);
        }
    }

    /// <summary><c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>: stable across a resume (design 08 §4.1).</summary>
    public static string RequestId(RunCursor cursor, string callId) => $"{cursor.Run}/{cursor.Step}/{callId}";

    /// <summary>The step commit is conditional on the step index: of two processes in one step, one commits (design 08 §3.8).</summary>
    private bool TryCommit((string Run, int Step) key, ProbeSegment segment) => _committed.TryAdd(key, segment.HostInstance);

    private StepOutcome Next(RunCursor cursor)
        => cursor.Step >= LastStep ? new StepOutcome.Finished(Failed: false, null) : new StepOutcome.Continue(cursor.Next());
}

/// <summary>One advance of a step: the run, the step, the process, how many answers its segment carried.</summary>
public sealed record StepAdvance(string Run, int Step, string Host, int Answers);
