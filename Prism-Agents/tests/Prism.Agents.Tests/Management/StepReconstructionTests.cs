using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Contexts;
using Prism.Agents.Hosting;
using Prism.Agents.Management;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Contexts;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Management;

/// <summary>WP-8.3: reconstructing a step (design 11, section 6; design 07, section 1; OBS-6): the request rebuilt from the journal equals the
/// request the scripted model recorded, for a plain step, a step after compaction, a step with a context provider and a step with a tool
/// selection; content that is gone is flagged, not invented; the reconstruction needs <c>runs.read_content</c> and is audited.</summary>
[Trait("Category", "Component")]
public sealed class StepReconstructionTests
{
    [Fact]
    public async Task The_reconstructed_request_of_a_plain_step_equals_the_request_the_model_recorded()
    {
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.Authorizing());
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        for (var step = 0; step < 2; step++)
        {
            var rebuilt = (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, step, Ct))!;
            Same(rebuilt, rig.Model.Requests[step]);
            rebuilt.Gaps.Should().BeEmpty();
            rebuilt.IsExact.Should().BeTrue();
            (rebuilt.Run, rebuilt.Step, rebuilt.AgentName, rebuilt.AgentVersion).Should().Be((cursor.Run, step, "support", (await rig.RecordAsync(cursor)).AgentVersion));
            rebuilt.Response.Should().BeEquivalentTo((await rig.StepAsync(cursor, step))!.Response);
            rebuilt.Tools.Should().OnlyContain(t => t.Description != null && t.ParameterSchema != null);
            rebuilt.Parameters.Should().NotBeNull();
        }

        (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 7, Ct)).Should().BeNull("the run has no step 7");
    }

    [Fact]
    public async Task The_reconstructed_request_of_a_step_after_compaction_equals_the_request_the_model_recorded()
    {
        await using var rig = await RigAsync([], a => a.UseModel("scripted/tiny").WithContextStrategy(ContextStrategies.DropOldest(2)), h => h.Authorizing().WithModels(p =>
            p.AddChatModel("tiny", contextWindow: 6_096).Enqueue(ScriptedSteps.Answer("Order 99 is on its way."))));
        var cursor = await LongSessionAsync(rig, turns: 60);
        await rig.RunAsync(cursor);

        var rebuilt = (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 0, Ct))!;

        var sent = rig.Host.Model("tiny").Requests.Single();
        sent.Messages.Count.Should().BeLessThan(121, "the strategy reduced the history");
        Same(rebuilt, sent);
        rebuilt.Gaps.Should().BeEmpty();
        rebuilt.Manifest!.Value.GetProperty("history").GetProperty("kept_ranges").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task The_reconstructed_request_of_a_step_with_context_providers_equals_the_request_the_model_recorded()
    {
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("It shipped.")],
            a => a.AddContextProvider(new NoteProvider("Order 42 is a gift.", stateKey: "crm"), new ContextProviderOptions { Key = "crm", Cadence = ContextCadence.Step })
                .AddContextProvider(new NoteProvider("Refunds take 30 days.", stateKey: "policies"), new ContextProviderOptions { Key = "policies", Cadence = ContextCadence.Run }),
            h => h.Authorizing());
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        for (var step = 0; step < 2; step++)
        {
            var rebuilt = (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, step, Ct))!;
            Same(rebuilt, rig.Model.Requests[step]);
            rebuilt.Messages.Should().Contain(m => m.Text.Contains("<context source=\"crm\">", StringComparison.Ordinal));
            rebuilt.Messages.Should().Contain(m => m.Text.Contains("<context source=\"policies\">", StringComparison.Ordinal));
            rebuilt.Gaps.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task The_reconstructed_request_of_a_step_with_a_tool_selection_equals_the_request_the_model_recorded()
    {
        var selector = new StubSelector(_ => ToolSelection.Only("find_order"));
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("Shipped.")], a => a.WithToolSelector(selector), h => h.Authorizing());
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        var rebuilt = (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 1, Ct))!;

        Same(rebuilt, rig.Model.Requests[1]);
        rebuilt.Tools.Select(t => t.Name).Should().Equal("find_order");
        rebuilt.Gaps.Should().BeEmpty();
    }

    [Fact]
    public async Task Deleted_content_and_a_version_that_is_gone_are_flagged_not_invented()
    {
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.Authorizing());
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);
        var services = rig.Host.Services;

        // The session's first message was deleted, as retention deletes it, and the catalogue no longer holds the agent.
        var gone = new Overriding(services, new Dictionary<Type, object>
        {
            [typeof(IAgentCatalog)] = Substitute.For<IAgentCatalog>(),
        });
        var reconstructor = new StepReconstructor(CallerAccess.Of(gone), services.GetRequiredService<IStepJournal>(), new Hiding(services.GetRequiredService<ISessionStore>(), seq: 0));

        var rebuilt = (await reconstructor.ReconstructAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 1, Ct))!;

        rebuilt.IsExact.Should().BeFalse();
        rebuilt.Gaps.Select(g => g.Part).Should().BeEquivalentTo([ReconstructedPart.History, ReconstructedPart.Tools]);
        rebuilt.Gaps.Single(g => g.Part == ReconstructedPart.History).Reason.Should().Contain("deleted");
        rebuilt.Instructions.Should().Be("You resolve order problems.", "the record of versions keeps the instructions of a version the catalogue no longer holds");
        rebuilt.Messages.Should().NotContain(m => m.Role == ChatRole.User, "the deleted question is not invented");
        rebuilt.Tools.Select(t => (t.Name, t.Description)).Should().Equal(("find_order", (string?)null), ("refund_order", null), ("close_account", null));

        // Without the record of versions, the instructions are flagged and left out.
        gone = new Overriding(services, new Dictionary<Type, object>
        {
            [typeof(IAgentCatalog)] = Substitute.For<IAgentCatalog>(),
            [typeof(IAgentVersionStore)] = Substitute.For<IAgentVersionStore>(),
        });
        rebuilt = (await new StepReconstructor(CallerAccess.Of(gone), services.GetRequiredService<IStepJournal>(), services.GetRequiredService<ISessionStore>())
            .ReconstructAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 1, Ct))!;
        rebuilt.Instructions.Should().BeNull("instructions that are gone are not invented");
        rebuilt.Gaps.Select(g => g.Part).Should().BeEquivalentTo([ReconstructedPart.Instructions, ReconstructedPart.Tools]);
    }

    [Fact]
    public async Task A_registered_redactor_makes_the_content_parts_inexact()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.Authorizing().WithServices(s => s.AddPrismAgents().UseRedactor(new PassThrough())));
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        var rebuilt = (await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 0, Ct))!;

        rebuilt.Gaps.Select(g => g.Part).Should().BeEquivalentTo([ReconstructedPart.History, ReconstructedPart.Context, ReconstructedPart.Response]);
    }

    [Fact]
    public async Task It_needs_the_permission_and_is_audited()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.Authorizing());
        var cursor = await rig.StartAsync();
        await rig.RunAsync(cursor);

        var refused = async () => await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsRead), cursor.Run, 0, Ct);
        await refused.Should().ThrowAsync<PermissionDeniedException>();
        var elsewhere = async () => await rig.Host.Reader().ReconstructStepAsync(Callers.Of(Callers.OtherTenant, Permissions.RunsReadContent), cursor.Run, 0, Ct);
        (await elsewhere.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound, "another tenant's run does not exist");

        await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), cursor.Run, 0, Ct);

        var audit = await rig.Host.AuditAsync();
        var record = audit.Should().ContainSingle(r => r.Action == AuditActions.RunReconstruct).Subject;
        (record.TargetKind, record.TargetId, record.Run, record.ActorId, record.Details["step"]).Should().Be(("run", cursor.Run.Value, (RunId?)cursor.Run, "user:ana", "0"));
    }

    // The request as the model received it and as it was rebuilt: the instructions, each message's role and contents, and the tools offered.
    private static void Same(StepReconstruction rebuilt, ScriptedRequest sent)
    {
        rebuilt.Instructions.Should().Be(sent.Options?.Instructions);
        rebuilt.Messages.Select(Shape).Should().Equal(sent.Messages.Select(Shape));
        rebuilt.Tools.Select(t => t.Name).Should().Equal((sent.Options?.Tools ?? []).OfType<AIFunctionDeclaration>().Select(t => t.Name));
    }

    private static string Shape(ChatMessage message) =>
        message.Role.Value + ": " + string.Join(" | ", message.Contents.Select(c => c switch
        {
            TextContent text => text.Text,
            FunctionCallContent call => $"call {call.CallId} {call.Name} {JsonSerializer.Serialize(call.Arguments)}",
            FunctionResultContent result => $"result {result.CallId} {result.Result}",
            _ => c.GetType().Name,
        }));

    // A session of many turns, then a run that continues it.
    private static async Task<RunCursor> LongSessionAsync(Rig rig, int turns)
    {
        const string Filler = "with enough words in it to take room in the window of a small model, as a long conversation does";
        var sessions = rig.Host.Services.GetRequiredService<ISessionStore>();
        var session = SessionId.New(rig.Host.Time);
        await sessions.GetOrCreateAsync(rig.Host.Tenant, session, new NewSession { EntryAgent = "support", CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);
        var messages = new List<NewMessage>();
        for (var i = 0; i < turns; i++)
        {
            messages.Add(NewMessage.From(new ChatMessage(ChatRole.User, $"Question {i} about order {i} {Filler}"), rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
            messages.Add(NewMessage.From(new ChatMessage(ChatRole.Assistant, $"Answer {i} {Filler}"), rig.Host.Time.GetUtcNow(), ordinal: messages.Count));
        }

        (await sessions.AppendAsync(rig.Host.Tenant, session, 0, messages, Ct)).Appended.Should().BeTrue();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask("What about order 99?")] }, Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }

    private sealed class PassThrough : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text;
    }

    private sealed class Overriding(IServiceProvider inner, Dictionary<Type, object> overrides) : IServiceProvider
    {
        public object? GetService(Type serviceType) => overrides.TryGetValue(serviceType, out var service) ? service : inner.GetService(serviceType);
    }

    private sealed class Hiding(ISessionStore inner, long seq) : ISessionStore
    {
        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<SessionRecord> GetOrCreateAsync(TenantId tenant, SessionId session, NewSession defaults, CancellationToken ct) => inner.GetOrCreateAsync(tenant, session, defaults, ct);

        public ValueTask<SessionRecord?> GetAsync(TenantId tenant, SessionId session, CancellationToken ct) => inner.GetAsync(tenant, session, ct);

        public ValueTask<SessionAppendResult> AppendAsync(TenantId tenant, SessionId session, long expectedNextSeq, IReadOnlyList<NewMessage> messages, CancellationToken ct) =>
            inner.AppendAsync(tenant, session, expectedNextSeq, messages, ct);

        public async IAsyncEnumerable<StoredMessage> ReadMessagesAsync(TenantId tenant, SessionId session, MessageRange range, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var message in inner.ReadMessagesAsync(tenant, session, range, ct))
            {
                if (message.Seq != seq)
                {
                    yield return message;
                }
            }
        }

        public ValueTask<Page<SessionRecord>> ListAsync(TenantId tenant, SessionQuery query, CancellationToken ct) => inner.ListAsync(tenant, query, ct);

        public ValueTask DeleteAsync(TenantId tenant, SessionId session, CancellationToken ct) => inner.DeleteAsync(tenant, session, ct);
    }
}
