using System.Security.Claims;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Framework;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.Tests.Framework;

/// <summary>WP-1.12: an agent of Prism-Agents is an Agent Framework agent (design 04, section 3.1; PLT-1). A <see cref="PrismAgent"/> runs
/// wherever the framework takes an <see cref="AIAgent"/> (a run, a streaming run, a function of another agent, a participant of a framework
/// workflow) with no adapter code; its sessions round-trip through serialisation; usage is reported in the framework's shape; an approval is
/// asked and answered in the framework's terms; a failed run throws.</summary>
[Trait("Category", "Component")]
public sealed class FrameworkAgentCompatibilityTests
{
    [Fact]
    public async Task It_is_registered_as_a_keyed_AIAgent_under_its_name_and_says_what_it_is()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], runHost: true);

        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");

        agent.Should().BeOfType<PrismAgent>();
        (agent.Name, agent.Id).Should().Be(("support", "prism:support"));
        agent.GetService<AgentDefinition>()!.Instructions.Should().Be("You resolve order problems.");
        agent.GetService<AIAgentMetadata>()!.ProviderName.Should().Be("prism-agents");
        agent.GetService<PrismAgent>().Should().BeSameAs(agent);
    }

    [Fact]
    public async Task A_run_returns_the_answer_with_its_calls_results_and_usage_in_the_frameworks_shape()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), ScriptedSteps.Answer("It shipped on Monday.").WithUsage(150, 20)], runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");

        var response = await agent.RunAsync("Where is my order 42?", cancellationToken: Ct);

        response.Text.Should().Be("It shipped on Monday.");
        response.Messages.SelectMany(m => m.Contents).Should().Contain(c => c is FunctionCallContent).And.Contain(c => c is FunctionResultContent);
        (response.Usage!.InputTokenCount, response.Usage.OutputTokenCount, response.Usage.TotalTokenCount).Should().Be((250L, 30L, 280L));
        var run = await rig.Runs.GetAsync(rig.Host.Tenant, new RunId(response.ResponseId!), Ct);
        (run!.Status, run.AgentName, run.StepCount).Should().Be((RunStatus.Completed, "support", 2), "it was a governed run of the runner");
    }

    [Fact]
    public async Task A_streaming_run_turns_the_runs_events_into_updates()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), new ScriptedResponse { Text = "It shipped on Monday.", ChunkSize = 4 }.WithUsage(150, 20)],
            runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");

        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("Where is my order 42?", cancellationToken: Ct))
        {
            updates.Add(update);
        }

        var contents = updates.SelectMany(u => u.Contents).ToList();
        string.Concat(contents.OfType<TextContent>().Select(t => t.Text)).Should().Be("It shipped on Monday.", "the deltas, and no repeat of them");
        contents.OfType<TextContent>().Count().Should().BeGreaterThan(1, "the answer came in deltas");
        contents.Should().ContainSingle(c => c is FunctionCallContent).And.ContainSingle(c => c is FunctionResultContent);
        contents.IndexOf(contents.OfType<FunctionResultContent>().Single()).Should().BeLessThan(contents.IndexOf(contents.OfType<TextContent>().First()));
        contents.OfType<UsageContent>().Should().ContainSingle().Which.Details.TotalTokenCount.Should().Be(280);
        updates.ToAgentResponse().Text.Should().Be("It shipped on Monday.");
    }

    [Fact]
    public async Task A_step_without_deltas_streams_its_text_from_its_messages()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")], host: h => h.WithServices(s => s.AddSingleton<Prism.Agents.Hosting.IRunStepper>(sp =>
            new Prism.Agents.Runtime.RunStepper(sp, sp.GetRequiredService<IStepJournal>(), sp.GetRequiredService<ISessionStore>(), sp.GetRequiredService<ITenantStore>(),
                sp.GetRequiredService<IAgentCatalog>(), sp.GetRequiredService<TimeProvider>()))), runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");

        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("Finish.", cancellationToken: Ct))
        {
            updates.Add(update);
        }

        updates.ToAgentResponse().Text.Should().Be("Done.");
    }

    [Fact]
    public async Task It_runs_as_a_function_of_another_agent()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped on Monday.")], runHost: true);
        var support = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var manager = new ChatClientAgent(new CallingClient(support.Name!, """{ "query": "Where is order 42?" }"""), new ChatClientAgentOptions
        {
            Name = "manager",
            ChatOptions = new ChatOptions { Tools = [support.AsAIFunction()] },
        });

        var response = await manager.RunAsync("Ask support about order 42.", cancellationToken: Ct);

        response.Text.Should().Be("support said: Order 42 shipped on Monday.");
        (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Should().ContainSingle(r => r.AgentName == "support" && r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task It_runs_as_a_participant_of_a_framework_workflow()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped on Monday.")], runHost: true);
        var support = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var workflow = AgentWorkflowBuilder.BuildSequential(support);

        await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") }, cancellationToken: Ct);
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        List<ChatMessage>? output = null;
        await foreach (var e in run.WatchStreamAsync(Ct))
        {
            if (e is WorkflowOutputEvent { Data: List<ChatMessage> messages })
            {
                output = messages;
                break;
            }
        }

        output!.Last().Text.Should().Be("Order 42 shipped on Monday.");
    }

    // WP-4.14 (design 08, section 7): bound with the framework's own BindAsExecutor, it is one node of a framework workflow, and its run is a
    // governed run of the runner.
    [Fact]
    public async Task It_runs_bound_as_an_executor_of_a_framework_workflow()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 shipped on Monday.")], runHost: true);
        var support = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var node = support.BindAsExecutor(emitEvents: true);
        var workflow = new WorkflowBuilder(node).WithOutputFrom(node).Build();

        await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") }, cancellationToken: Ct);
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        var text = new System.Text.StringBuilder();
        await foreach (var e in run.WatchStreamAsync(Ct))
        {
            if (e is AgentResponseUpdateEvent update)
            {
                text.Append(update.Update.Text);
            }
            else if (e is WorkflowOutputEvent or WorkflowErrorEvent or ExecutorFailedEvent)
            {
                (e as WorkflowErrorEvent)?.Data.Should().BeNull("the bound agent's node does not fail");
                (e as ExecutorFailedEvent)?.Data.Should().BeNull("the bound agent's node does not fail");
                break;
            }
        }

        text.ToString().Should().Be("Order 42 shipped on Monday.", "the bound executor streams the governed run's answer");
        (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Should().ContainSingle(r => r.AgentName == "support" && r.Status == RunStatus.Completed);
    }

    [Fact]
    public async Task Sessions_round_trip_through_serialisation_and_continue_the_conversation()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It is order 42."), ScriptedSteps.Answer("It shipped.")], runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var session = await agent.CreateSessionAsync(Ct);
        session.StateBag.SetValue("note", "kept");
        await agent.RunAsync("Which order?", session, cancellationToken: Ct);

        var serialized = await agent.SerializeSessionAsync(session, cancellationToken: Ct);
        var restored = (PrismAgentSession)await agent.DeserializeSessionAsync(JsonElement.Parse(serialized.GetRawText()), cancellationToken: Ct);
        var second = await agent.RunAsync("And its status?", restored, cancellationToken: Ct);

        (restored.Session, restored.Tenant).Should().Be((((PrismAgentSession)session).Session, rig.Host.Tenant));
        restored.StateBag.GetValue<string>("note").Should().Be("kept");
        second.Text.Should().Be("It shipped.");
        var runs = (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery { Session = restored.Session }, Ct)).Items;
        runs.Should().HaveCount(2, "both runs are in the one session");
        rig.Model.Requests[^1].Messages.Should().Contain(m => m.Text == "Which order?", "the second run reads the conversation from the session store");
    }

    [Fact]
    public async Task A_session_of_another_tenant_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")],
            host: h => h.WithServices(s => s.AddSingleton(Tenancy.TenantResolvers.From(c => c.Caller?.FindFirst("tenant")?.Value is { } t ? new Tenancy.TenantId(t) : null))),
            runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var ours = new PrismRunOptions { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant", "default")], "test")) };
        var theirs = new PrismRunOptions { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant", "other")], "test")) };
        var session = (PrismAgentSession)await agent.CreateSessionAsync(Ct);
        session.Tenant.Should().BeNull("no caller, no tenant yet: the first run binds it");
        var serialized = await agent.SerializeSessionAsync(session, cancellationToken: Ct);
        await agent.RunAsync("Hello.", session, ours, Ct);
        var bound = await agent.SerializeSessionAsync(session, cancellationToken: Ct);

        var foreign = async () => await agent.RunAsync("Hello.", await agent.DeserializeSessionAsync(bound, cancellationToken: Ct), theirs, Ct);
        var unbound = async () => await agent.RunAsync("Hello.", await agent.DeserializeSessionAsync(serialized, cancellationToken: Ct), cancellationToken: Ct);

        (await foreign.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        (await unbound.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantUnresolved);
        var wrongKind = async () => await agent.RunAsync("Hello.", new ForeignSession(), ours, Ct);
        await wrongKind.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task A_run_that_waits_for_approval_asks_in_the_frameworks_terms_and_takes_the_callers_answer()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var session = await agent.CreateSessionAsync(Ct);
        var lead = new PrismRunOptions { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user:lead"), new Claim(ClaimTypes.Role, "support-leads")], "test")) };

        var asked = await agent.RunAsync("Refund order 42.", session, lead, Ct);
        var request = asked.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Should().ContainSingle().Which;
        var answered = await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(approved: true, reason: "fine")]), session, lead, Ct);

        ((FunctionCallContent)request.ToolCall).Name.Should().Be("refund_order");
        ((FunctionCallContent)request.ToolCall).Arguments!["number"]!.ToString().Should().Be("42");
        answered.Text.Should().Be("Refunded.");
        rig.Refund.Calls.Should().ContainSingle();
        var run = new RunId(answered.ResponseId!);
        (await rig.Journal.ReadAsync(rig.Host.Tenant, run, 0, Ct)).Step!.Calls[0].DecidedBy.Should().Be("user:lead", "the caller decided");
        ((PrismAgentSession)session).WaitingRun.Should().BeNull();
    }

    [Fact]
    public async Task A_streaming_run_that_waits_for_approval_ends_its_stream_with_the_request_and_a_rejection_goes_to_the_model()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Not refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var session = await agent.CreateSessionAsync(Ct);

        var first = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("Refund order 42.", session, cancellationToken: Ct))
        {
            first.Add(update);
        }

        var request = first.SelectMany(u => u.Contents).OfType<ToolApprovalRequestContent>().Should().ContainSingle().Which;
        var serialized = await agent.SerializeSessionAsync(session, cancellationToken: Ct);
        var restored = await agent.DeserializeSessionAsync(serialized, cancellationToken: Ct);
        var unanswered = await agent.RunAsync("Any news?", restored, cancellationToken: Ct);
        var second = new List<AgentResponseUpdate>();
        var lead = new PrismRunOptions { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user:lead"), new Claim(ClaimTypes.Role, "support-leads")], "test")) };
        await foreach (var update in agent.RunStreamingAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(false, "no")]), restored, lead, Ct))
        {
            second.Add(update);
        }

        unanswered.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Should().ContainSingle("the run still waits, and says so again");
        second.ToAgentResponse().Text.Should().Be("Not refunded.");
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_caller_who_does_not_hold_the_assigned_group_cannot_decide_through_the_agent()
    {
        // WP-9.4, finding R-5: the decider's groups are the caller's roles; neither a caller without the group nor an unnamed caller decides.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var session = await agent.CreateSessionAsync(Ct);
        var outsider = new PrismRunOptions { Caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user:mallory")], "test")) };
        var asked = await agent.RunAsync("Refund order 42.", session, outsider, Ct);
        var request = asked.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Should().ContainSingle().Which;

        var byOutsider = async () => await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(approved: true)]), session, outsider, Ct);
        var byNobody = async () => await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(approved: true)]), session, cancellationToken: Ct);

        (await byOutsider.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await byNobody.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_run_throws_with_its_run_and_error()
    {
        await using var rig = await RigAsync([ScriptedResponse.Failing(new ModelRequestException("400", null, null))], runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");

        var run = async () => await agent.RunAsync("Hello.", cancellationToken: Ct);
        var stream = async () =>
        {
            await foreach (var _ in agent.RunStreamingAsync("Hello.", cancellationToken: Ct))
            {
            }
        };

        var failure = (await run.Should().ThrowAsync<AgentRunFailedException>()).Which;
        failure.Error.Code.Should().Be(AgentErrorCodes.ModelBadRequest);
        (await rig.Runs.GetAsync(rig.Host.Tenant, failure.Run, Ct))!.EndReason.Should().Be(RunEndReason.ModelFailed);
        rig.Model.Enqueue(ScriptedResponse.Failing(new ModelRequestException("400", null, null)));
        (await stream.Should().ThrowAsync<AgentRunFailedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ModelBadRequest);
    }

    [Fact]
    public async Task The_run_options_carry_the_callers_key_user_and_limits()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")], runHost: true);
        var agent = rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var options = new PrismRunOptions { IdempotencyKey = "once", User = new RunPrincipal(new UserId("ana")), Limits = RunLimits.Default with { MaxSteps = 3 } };

        var session = await agent.CreateSessionAsync(Ct);
        var response = await agent.RunAsync("Hello.", session, options.Clone(), Ct);
        var again = await agent.RunAsync("Hello.", session, options, Ct);

        var run = await rig.Runs.GetAsync(rig.Host.Tenant, new RunId(response.ResponseId!), Ct);
        (run!.IdempotencyKey, run.User, run.Limits.MaxSteps).Should().Be(("once", new UserId("ana"), 3));
        again.ResponseId.Should().Be(response.ResponseId, "a retried start returns the first run");
    }

    // A chat client that calls one function, then answers with what the function returned.
    private sealed class CallingClient(string function, string arguments) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var result = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().FirstOrDefault();
            return Task.FromResult(new ChatResponse(result is null
                ? new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("m1", function, JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments))])
                : new ChatMessage(ChatRole.Assistant, $"{function} said: {Text(result.Result)}")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private static string? Text(object? result) => result switch
        {
            JsonElement { ValueKind: JsonValueKind.String } s => s.GetString(),
            JsonElement e => e.TryGetProperty("text", out var t) ? t.GetString() : e.ToString(),
            AgentResponse r => r.Text,
            _ => result?.ToString(),
        };
    }

    private sealed class ForeignSession : AgentSession;
}
