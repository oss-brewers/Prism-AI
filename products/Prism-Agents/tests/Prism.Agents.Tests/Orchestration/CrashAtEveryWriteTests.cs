using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway;
using static Prism.Agents.Tests.Orchestration.Delegations;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>Exit criterion 3 of phase 7 (plan 07; WP-7.2, WP-7.3): delegation and handoff survive a crash at every write. Each scenario is run
/// once to count its writes (every write of the step journal, T1 to T5, and of the run store, of every run of the tree), then once for every
/// write with the process stopped just before it, and once with it stopped just after it is durable; a new process then resumes the root from its
/// record with new steppers, as a host would, and the tree must end as the clean run did, through the step journal's replay (design 04, section
/// 5.4): no second child, no step committed twice, no response asked for again once journalled, and a state-changing call run twice only where
/// the stop fell between its start (T3) and its result (T4).</summary>
/// <remarks>These are the scenarios plan 07 adds to <c>CrashAtEveryWriteTests</c> of WP-4.13, which is not built yet: they run here, in the
/// component tier, on the in-memory stores and the stepper that both hosts share (STATUS.md, section 4).</remarks>
[Trait("Category", "Component")]
public sealed class CrashAtEveryWriteTests
{
    [Fact]
    public async Task The_delegation_scenario_survives_a_crash_at_every_write_of_parent_and_child()
    {
        var clean = await DelegationAsync(null, before: false);
        clean.Writes.Should().Contain(w => w.StartsWith("create:", StringComparison.Ordinal), "the child's creation is a write");
        clean.Writes.Should().HaveCountGreaterThan(10);
        var failures = new List<string>();
        for (var write = 0; write < clean.Writes.Count; write++)
        {
            foreach (var before in new[] { true, false })
            {
                var crashed = await DelegationAsync(write, before);
                failures.AddRange(crashed.Check(clean, $"{(before ? "before" : "after")} write {write} ({clean.Writes[write]})"));
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task The_handoff_scenario_survives_a_crash_at_every_write()
    {
        var clean = await HandoffAsync(null, before: false);
        clean.Writes.Should().Contain(w => w.StartsWith("T5:", StringComparison.Ordinal));
        var failures = new List<string>();
        for (var write = 0; write < clean.Writes.Count; write++)
        {
            foreach (var before in new[] { true, false })
            {
                var crashed = await HandoffAsync(write, before);
                failures.AddRange(crashed.Check(clean, $"{(before ? "before" : "after")} write {write} ({clean.Writes[write]})"));
            }
        }

        failures.Should().BeEmpty();
    }

    // The root delegates to researcher, which issues a refund (state-changing: T3 and T4) and answers; the root answers with what it read.
    private static Task<Outcome> DelegationAsync(int? write, bool before) => RunAsync(write, before, "Where is my order 42?",
        a => a.UseModel("scripted/conversation").DelegateTo("researcher", "Finds sources and refunds."), r => r.UseModel("scripted/conversation"), b => { },
        async (rig, cursor, outcome) =>
        {
            var tree = await rig.Rig.TreeAsync(cursor);
            outcome.Runs = tree.Count;
            outcome.Child = tree.Count > 1 ? tree[1] : null;
            outcome.SideEffects = rig.IssueRefund.Calls.Count;
            outcome.Attempts = outcome.Child is null ? 0 : (await rig.Rig.Journal.ReadAsync(cursor.Tenant, outcome.Child.Id, 0, Ct)).Step?.Calls.Single().Attempts ?? 0;
        });

    // The root hands off to billing, which opens an invoice (read-only) and answers, in the same run and session.
    private static Task<Outcome> HandoffAsync(int? write, bool before) => RunAsync(write, before, "I need billing.",
        a => a.UseModel("scripted/conversation").HandOffTo("billing"), r => { }, b => b.UseModel("scripted/conversation"),
        async (rig, cursor, outcome) =>
        {
            outcome.Runs = (await rig.Rig.TreeAsync(cursor)).Count;
            outcome.SideEffects = rig.Invoice.Calls.Count;
            var run = await rig.Rig.RecordAsync(cursor);
            outcome.SessionAgent = (await rig.Rig.Host.Services.GetRequiredService<ISessionStore>().GetAsync(cursor.Tenant, run.Session, Ct))!.ActiveAgent;
        });

    private static async Task<Outcome> RunAsync(int? write, bool before, string input, Action<Prism.Agents.Definition.AgentBuilder> support, Action<Prism.Agents.Definition.AgentBuilder> researcher,
        Action<Prism.Agents.Definition.AgentBuilder> billing, Func<DelegationRig, RunCursor, Outcome, Task> observe)
    {
        var plan = new CrashPlan();
        var model = new ConversationModel();
        await using var rig = await Delegations.TeamAsync([], support, researcher, billing, host: h => h
            .WithModels(p =>
            {
                p.AddChatModel("conversation");
                p.SetChatClient("conversation", model, ModelCapabilities.Tools | ModelCapabilities.Streaming);
            })
            .WithServices(s => s
                .Decorate<IStepJournal>((inner, _) => new CrashingJournal(inner, plan))
                .Decorate<IRunStore>((inner, _) => new CrashingRunStore(inner, plan))));
        var cursor = await rig.Rig.StartAsync(input);
        var admitted = plan.Count;
        var outcome = new Outcome { Crash = write };
        if (write is { } at)
        {
            (plan.At, plan.Before) = (admitted + at, before);
            try
            {
                await rig.Rig.RunAsync(cursor);
            }
            catch (SimulatedCrashException e)
            {
                outcome.CrashedAt = e.Message;
            }
        }

        // The process that resumes: new steppers, from the run's record, on another host instance.
        var record = await rig.Rig.RecordAsync(cursor);
        var resumed = await rig.Rig.RunAsync(new RunCursor(cursor.Run, cursor.Tenant, record.NextStep, RunCursor.CurrentFormatVersion), new TestSegment("instance-2"));
        outcome.Completion = Completion(resumed.Last());
        outcome.Root = await rig.Rig.RecordAsync(cursor);
        outcome.ModelCalls = model.Calls;
        outcome.Writes = [.. plan.Writes.Skip(admitted)];
        await observe(rig, cursor, outcome);
        return outcome;
    }

    private sealed class Outcome
    {
        public int? Crash { get; init; }

        public string? CrashedAt { get; set; }

        public RunCompletion Completion { get; set; } = null!;

        public RunRecord Root { get; set; } = null!;

        public RunRecord? Child { get; set; }

        public int Runs { get; set; }

        public int ModelCalls { get; set; }

        public int SideEffects { get; set; }

        public int Attempts { get; set; }

        public string? SessionAgent { get; set; }

        public List<string> Writes { get; set; } = [];

        // What must hold after a crash at a write, against the clean run.
        public IEnumerable<string> Check(Outcome clean, string point)
        {
            if (Crash is not null && CrashedAt is null)
            {
                yield return $"{point}: the process did not stop";
            }

            if (Completion.Status != clean.Completion.Status || Completion.Output != clean.Completion.Output)
            {
                yield return $"{point}: the run ended {Completion.Status} with '{Completion.Output}' ({Completion.Error?.Code}: {Completion.Error?.Message}), not as the clean run did";
            }

            if (Runs != clean.Runs)
            {
                yield return $"{point}: the tree has {Runs} runs, not {clean.Runs}";
            }

            if (Child is not null && (Child.Status != clean.Child!.Status || Child.Output != clean.Child.Output || Child.StepCount != clean.Child.StepCount))
            {
                yield return $"{point}: the child ended {Child.Status} with '{Child.Output}' after {Child.StepCount} steps";
            }

            if (Root.StepCount != clean.Root.StepCount || Root.ActiveAgent != clean.Root.ActiveAgent || SessionAgent != clean.SessionAgent)
            {
                yield return $"{point}: the root has {Root.StepCount} steps under '{Root.ActiveAgent}', the session '{SessionAgent}'";
            }

            // A response is asked for again only where it was lost before it was journalled (T1).
            var lostResponse = CrashedAt?.Contains("before write", StringComparison.Ordinal) == true && CrashedAt.Contains("(T1:", StringComparison.Ordinal);
            if (ModelCalls != clean.ModelCalls + (lostResponse ? 1 : 0))
            {
                yield return $"{point}: the model was called {ModelCalls} times, against {clean.ModelCalls} in the clean run";
            }

            // A call runs again only where the stop fell between its start (T3) and its result (T4): the at-least-once case. A stop just after
            // T3 comes before the tool ran, so it then runs once, in its second attempt.
            var between = CrashedAt is not null && ((CrashedAt.Contains("after write", StringComparison.Ordinal) && CrashedAt.Contains("(T3:", StringComparison.Ordinal))
                || (CrashedAt.Contains("before write", StringComparison.Ordinal) && CrashedAt.Contains("(T4:", StringComparison.Ordinal)));
            if (SideEffects > clean.SideEffects + 1 || (!between && SideEffects != clean.SideEffects) || (Child is not null && (SideEffects > Attempts || SideEffects < 1)))
            {
                yield return $"{point}: the tool ran {SideEffects} times in {Attempts} attempts";
            }

            foreach (var repeated in Writes.Where(w => w.StartsWith("T1:", StringComparison.Ordinal) || w.StartsWith("T5:", StringComparison.Ordinal) || w.StartsWith("create:", StringComparison.Ordinal))
                .GroupBy(w => w, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                yield return $"{point}: {repeated.Key} was written {repeated.Count()} times";
            }
        }
    }
}
