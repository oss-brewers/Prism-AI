using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Prism.Agents.Events;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using Prism.Agents.Tools.Results;
using static Prism.Agents.Tests.Runtime.Steppers;
using static Prism.Agents.Tests.ToolCalls.ExecutionRigs;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3, WP-2.4 and WP-2.10: what the parts of the pipeline refuse, what they log, and the details a direct call records.</summary>
[Trait("Category", "Unit")]
public sealed class ToolPipelineGuardTests
{
    private static readonly AIFunction Function = new FakeTool("find_order");
    private static readonly AIFunctionArguments Arguments = [];
    private static readonly ResultOwner Owner = new(new TenantId("acme"), RunId.New(TimeProvider.System), SessionId.New(TimeProvider.System), "find_order", "call/1:x");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ToolContext Context => new()
    {
        Tenant = new TenantId("acme"),
        Session = SessionId.New(TimeProvider.System),
        Run = RunId.New(TimeProvider.System),
        Agent = "support",
        Step = 0,
        CallId = "c1",
        Logger = NullLogger.Instance,
        Services = new ServiceCollection().BuildServiceProvider(),
    };

    [Fact]
    public async Task The_invocation_refuses_what_is_missing()
    {
        var pipeline = new ToolCallPipeline(new ServiceCollection().BuildServiceProvider());
        var request = new ToolCallRequest("find_order", JsonElement.Parse("{}"), ToolCallOrigin.Delegate, "c1") { Tenant = new TenantId("acme"), Run = RunId.New(TimeProvider.System), Step = 0 };

        await FluentActions.Awaiting(() => pipeline.InvokeAsync(null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => pipeline.InvokeAsync(request with { Tool = " " }, Ct).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => pipeline.InvokeAsync(request with { CallId = "" }, Ct).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => ToolCallPipeline.InvokeFunctionAsync(null!, Arguments, Context, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => ToolCallPipeline.InvokeFunctionAsync(Function, null!, Context, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => ToolCallPipeline.InvokeFunctionAsync(Function, Arguments, null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => ToolCallPipeline.Bind(null!, Context)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolCallPipeline.Bind(Arguments, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task The_execution_refuses_what_is_missing()
    {
        var executor = new ToolExecutor(new ServiceCollection().BuildServiceProvider(), TimeProvider.System, NullLogger.Instance);

        await FluentActions.Awaiting(() => executor.ExecuteAsync(null!, null!, Function, Arguments, true, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => executor.RunAsync(null!, null, Function, Arguments, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => executor.RunAsync(Context, null, null!, Arguments, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => executor.RunAsync(Context, null, Function, null!, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => ToolExecutor.With(null!, Ct)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolExecutor.ContextOf(null!, "a", 0, "c", 1, Context.Services, NullLogger.Instance, Ct)).Should().Throw<ArgumentNullException>();
        await FluentActions.Awaiting(() => ToolTimeout.RunAsync(null!, TimeSpan.FromSeconds(1), TimeProvider.System, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => ToolRetrier.RunAsync(null!, ToolRetryPolicy.None, TimeProvider.System, null, Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => ToolRetrier.Attempts(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolRetrier.Delay(null!, 1)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolErrorMapper.Map(null!, "t", "e", NullLogger.Instance)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolErrorMapper.Map(new InvalidOperationException(), "t", "e", null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task The_results_refuse_what_is_missing()
    {
        var policy = new ToolResultPolicy(null, new ResultMasker(null, false), TimeProvider.System, NullLogger.Instance);
        var agent = new AgentDefinition { Name = "a", Instructions = "i", Model = new Prism.Gateway.ModelTarget.Route("fast") };

        await FluentActions.Awaiting(() => policy.ApplyAsync(null!, null, "x", Ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        FluentActions.Invoking(() => ToolResultPolicy.Truncate(null!, 10, 20)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ToolResultPolicy.Head(null!, 10)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ResultDelimiter.Escape(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ResultDelimiter.OriginOf(null!, "t")).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ResultDelimiter.Delimit(null!, agent)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ResultDelimiter.Delimit([], null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ResultMasker.Of(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_failure_is_logged_with_the_errors_identifier_and_its_detail()
    {
        var logs = new CapturedLogs();
        var logger = logs.CreateLogger("pipeline");

        var timedOut = ToolErrorMapper.Map(new ToolTimedOutException(TimeSpan.FromMilliseconds(1500)), "slow", "r/0/c1#1", logger);
        var declined = ToolErrorMapper.Map(new ToolException("Declined.", "card.declined", new InvalidOperationException("gateway said 402")), "charge", "r/0/c2#1", logger);

        timedOut.Should().Be(new ToolFailure("The tool 'slow' did not answer within its time limit of 1.5 seconds, and it was stopped.", AgentErrorCodes.ToolFailed));
        declined.Should().Be(new ToolFailure("Declined.", "card.declined"));
        logs.Records.Should().HaveCount(2);
        logs.Records.Should().Contain(r => r.Message.Contains("slow", StringComparison.Ordinal) && r.Message.Contains("r/0/c1#1", StringComparison.Ordinal));
        logs.Records.Should().Contain(r => r.Exception is ToolException && r.Message.Contains("card.declined", StringComparison.Ordinal) && r.Message.Contains("r/0/c2#1", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Security")]
    public void A_failure_that_echoes_a_revealed_secret_is_logged_masked()
    {
        // WP-9.4, finding R-10: a tool's failure may echo the credential it was given; the log never holds it.
        var logs = new CapturedLogs();
        var secret = new Prism.Gateway.Hosting.SecretValue($"fixture-secret-{Guid.NewGuid():N}").Reveal();

        ToolErrorMapper.Map(new InvalidOperationException($"the server refused the key {secret}"), "fetch", "r/0/c3#1", logs.CreateLogger("pipeline"));
        ToolErrorMapper.Map(new ToolException("Refused.", "server.refused", new HttpRequestException($"401 for {secret}")), "fetch", "r/0/c4#1", logs.CreateLogger("pipeline"));

        logs.Records.Should().HaveCount(2).And.OnlyContain(r => !r.Message.Contains(secret, StringComparison.Ordinal) && r.Exception == null);
    }

    [Fact]
    public async Task A_stored_results_file_is_named_after_its_tool_and_call()
    {
        var files = Substitute.For<IFileStore>();
        NewFile? written = null;
        files.WriteAsync(default, default!, default!, default).ReturnsForAnyArgs(c =>
        {
            written = c.ArgAt<NewFile>(1);
            return ValueTask.FromResult(new FileRecord
            {
                Tenant = c.ArgAt<TenantId>(0),
                Id = new FileId("01a318ca-2d00-75bf-9320-b958b5c48171"),
                Name = written.Name,
                MediaType = written.MediaType,
                SizeBytes = 102,
                Sha256 = "00",
                CreatedAt = written.CreatedAt,
            });
        });
        var policy = new ToolResultPolicy(files, new ResultMasker(null, false), TimeProvider.System, NullLogger.Instance);
        var descriptor = new ToolDescriptor { Name = "find_order", Description = "d", ParameterSchema = JsonElement.Parse("{}"), Risk = ToolRisk.ReadOnly, MaxResultBytes = 10, OnOverflow = ResultOverflow.Store };

        var shaped = await policy.ApplyAsync(Owner, descriptor, new string('y', 100), Ct);

        written!.Name.Should().Be("find_order-call_1_x.json");
        (written.Run, written.Session, written.Origin).Should().Be(((RunId?)Owner.Run, (SessionId?)Owner.Session, FileOrigin.Tool));
        shaped.Content.GetString().Should().StartWith("yyyyyyy\n[The result was 102 bytes, over the limit of 10;");
    }

    [Fact]
    [Trait("Category", "Component")]
    public async Task A_direct_call_records_a_bounded_result_and_takes_arguments_that_are_not_given_as_none()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.Answer("unused")], find: o => o.MaxResultBytes = 20, finds: [new string('z', 200)]);
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Provider, "find_order");
        var cursor = await rig.StartAsync();

        var result = await rig.Get<IToolCallPipeline>().InvokeAsync(new ToolCallRequest("find_order", default, ToolCallOrigin.Provider, "p1")
        {
            Tenant = cursor.Tenant,
            Run = cursor.Run,
            Step = 0,
        }, Ct);

        (result.Outcome, result.Truncated).Should().Be((ToolCallOutcome.Succeeded, true));
        rig.Find.Calls.Should().ContainSingle().Which.Arguments.Should().BeEmpty();
        var audit = new List<AuditRecord>();
        await foreach (var record in rig.Get<IAuditStore>().ReadAsync(cursor.Tenant, AuditRange.All, Ct))
        {
            audit.Add(record);
        }

        var call = audit.Should().ContainSingle(r => r.Action == "tool.call").Subject;
        (call.ActorId, call.Details["truncated"], call.Details["arguments_sha256"]).Should()
            .Be(("support", "true", "44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a"), "no arguments are recorded as an empty object");
    }
}
