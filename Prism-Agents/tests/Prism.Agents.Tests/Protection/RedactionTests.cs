using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;
using GatewayHosting = Prism.Gateway.Hosting;

namespace Prism.Agents.Tests.Protection;

/// <summary>WP-3.9: redaction of content (design 02, section 9; design 09, section 9; SEC-8, SEC-9; ADR-017): each purpose at its points, what is
/// stored is the redacted form, what a resumed step needs exactly stays exact until the step's commit, a redactor with no key provider under a
/// durable host is refused unless the lossy resume is accepted, and a redactor that fails refuses the write.</summary>
[Trait("Category", "Component")]
public sealed class RedactionTests
{
    private static readonly TenantId Acme = new("acme");

    [Fact]
    public async Task Persisted_content_is_the_redacted_form_and_the_tool_still_runs_with_the_exact_arguments()
    {
        var redactor = new Recording();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "SECRET-42" }, "c1"), ScriptedSteps.Answer("Your SECRET order shipped.")],
            host: h => h.WithServices(s => s.AddPrismAgents().UseRedactor(redactor)));
        rig.Find.Returns("order SECRET-42: shipped on Monday");
        var cursor = await rig.StartAsync("Where is SECRET-42?");

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("SECRET-42", "the tool runs with what the model asked");
        var history = await rig.HistoryAsync(cursor);
        string.Join("\n", history.Select(m => JsonSerializer.Serialize(m))).Should().NotContain("SECRET").And.Contain("[redacted]");
        var step = await rig.StepAsync(cursor, 0);
        step!.Response.Response.GetRawText().Should().NotContain("SECRET");
        var call = step.Calls.Single();
        call.Arguments.GetRawText().Should().NotContain("SECRET");
        call.Result!.Value.GetRawText().Should().NotContain("SECRET");
        call.ArgumentsSha256.Should().NotBe(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(call.Arguments.GetRawText()))),
            "the hash is of the content before redaction, which the audit record names");
        (await rig.RecordAsync(cursor)).Output.Should().Be("Your [redacted] order shipped.");
    }

    [Fact]
    public async Task The_stores_redact_for_persistence_alone_and_no_other_purpose_is_asked_in_a_run()
    {
        var redactor = new Recording();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            host: h => h.WithServices(s => s.AddPrismAgents().UseRedactor(redactor)));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        redactor.Contexts.Should().NotBeEmpty().And.OnlyContain(c => c.Purpose == RedactionPurpose.Persistence && c.Tenant == cursor.Tenant,
            "telemetry and model-bound redaction are off by default (design 09, section 9)");
    }

    [Fact]
    public void Prism_Gateways_redaction_reaches_the_host_redactor_with_the_purpose_of_a_model_call_or_of_telemetry()
    {
        var redactor = new Recording();
        var services = new ServiceCollection();
        services.AddPrismAgents().UseRedactor(redactor);
        var gateway = services.BuildServiceProvider().GetRequiredService<GatewayHosting.IRedactor>();

        gateway.Redact("a SECRET", new GatewayHosting.RedactionContext(GatewayHosting.RedactionPurpose.ModelCall, "acme")).Should().Be("a [redacted]");
        gateway.Redact("b", new GatewayHosting.RedactionContext(GatewayHosting.RedactionPurpose.Telemetry, "$system"));
        redactor.Contexts.Should().Equal(new RedactionContext(RedactionPurpose.ModelCall, Acme), new RedactionContext(RedactionPurpose.Telemetry, null));

        var own = Substitute.For<GatewayHosting.IRedactor>();
        var kept = new ServiceCollection().AddSingleton(own);
        kept.AddPrismAgents().UseRedactor<Recording>();
        kept.BuildServiceProvider().GetRequiredService<GatewayHosting.IRedactor>().Should().BeSameAs(own, "a redactor the host gave the gateway is kept");
    }

    [Fact]
    public void Telemetry_and_logs_withhold_content_the_redactor_fails_on_and_a_result_bound_for_a_model_is_refused()
    {
        var recording = new Recording();
        RedactionPoints.ForTelemetry(recording, Acme, "SECRET").Should().Be("[redacted]");
        RedactionPoints.ForLogging(recording, Acme, "SECRET").Should().Be("[redacted]");
        RedactionPoints.ForModelCall(recording, Acme, "SECRET").Should().Be("[redacted]");
        recording.Contexts.Select(c => c.Purpose).Should().Equal(RedactionPurpose.Telemetry, RedactionPurpose.Logging, RedactionPurpose.ModelCall);
        RedactionPoints.ForTelemetry(null, Acme, "x").Should().Be("x");
        RedactionPoints.ForModelCall(null, Acme, "x").Should().Be("x");
        RedactionPoints.ForTelemetry(recording, Acme, null).Should().BeNull();

        var throwing = new Throwing();
        RedactionPoints.ForTelemetry(throwing, Acme, "SECRET").Should().Be(RedactionPoints.Withheld);
        RedactionPoints.ForLogging(throwing, Acme, "SECRET").Should().Be(RedactionPoints.Withheld);
        var model = () => RedactionPoints.ForModelCall(throwing, Acme, "SECRET");
        model.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.RedactionFailed);
    }

    [Fact]
    public async Task Pending_arguments_and_the_response_stay_exact_until_the_step_is_committed()
    {
        var (stores, run) = await StoresWithRunAsync(new ContentProtector(new Recording(), null));
        await stores.Journal.RecordResponseAsync(Acme, run, 0, Response("calling SECRET"), [Call("c1", """{"number":"SECRET-42"}""", ToolVerdict.Approval)], Ct);

        var recorded = (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!;
        recorded.Response.Response.GetRawText().Should().Contain("SECRET", "a resumed step replays the response exactly");
        recorded.Calls.Single().Arguments.GetRawText().Should().Contain("SECRET-42");

        await stores.Journal.RecordDecisionsAsync(Acme, run, 0, [new ToolCallDecision { CallId = "c1", Decision = ToolDecisionKind.Approved, DecidedBy = "lead", EffectiveArguments = JsonElement.Parse("""{"number":"SECRET-43"}"""), At = Next() }], Ct);
        await stores.Journal.MarkCallStartedAsync(Acme, run, 0, "c1", Next(), Ct);
        (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!.Calls.Single().EffectiveArguments!.Value.GetRawText().Should().Contain("SECRET-43", "the call has not run");
        await stores.Journal.RecordResultAsync(Acme, run, 0, "c1", new ToolResultRecord { Succeeded = true, Result = JsonElement.Parse("\"SECRET done\""), CompletedAt = Next() }, Audit(run), Ct);
        await stores.Journal.CommitStepAsync(Acme, run, 0, new StepCommit { Writer = "w", CommittedAt = Next() }, Ct);

        var committed = (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!;
        committed.Response.Response.GetRawText().Should().NotContain("SECRET");
        committed.Calls.Single().ArgumentsSha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData("""{"number":"SECRET-42"}"""u8)), "the hash is of the exact arguments");
        var call = committed.Calls.Single();
        (call.Arguments.GetRawText(), call.EffectiveArguments!.Value.GetRawText(), call.Result!.Value.GetRawText())
            .Should().Be(("""{"number":"[redacted]-42"}""", """{"number":"[redacted]-43"}""", "\"[redacted] done\""));
    }

    [Fact]
    public async Task With_the_lossy_resume_what_a_resumed_step_needs_is_redacted_when_it_is_recorded()
    {
        var (stores, run) = await StoresWithRunAsync(new ContentProtector(new Recording(), null, allowLossyResume: true));
        await stores.Journal.RecordResponseAsync(Acme, run, 0, Response("calling SECRET"), [Call("c1", """{"number":"SECRET-42"}""", ToolVerdict.Allow)], Ct);

        var recorded = (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!;
        recorded.Response.Response.GetRawText().Should().NotContain("SECRET");
        var call = recorded.Calls.Single();
        call.Arguments.GetRawText().Should().Be("""{"number":"[redacted]-42"}""");
        call.ArgumentsSha256.Should().NotBe(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(call.Arguments.GetRawText()))),
            "the hash stays that of the exact arguments, so that a resumed step can tell they were changed");
    }

    [Fact]
    public async Task A_redactor_with_no_key_provider_under_a_durable_host_is_refused_unless_the_lossy_resume_is_accepted()
    {
        var refused = async () => await StartAsync(s => s.AddPrismAgents().UseRedactor(new Recording()), durable: true);
        var error = (await refused.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        error.Setting.Should().Be("Prism:Agents:Redaction:AllowLossyResume");
        error.Fix.Should().Contain("UseKeyProvider").And.Contain("AllowLossyResume");

        await StartAsync(s => s.AddPrismAgents(o => o.Redaction.AllowLossyResume = true).UseRedactor(new Recording()), durable: true);
        await StartAsync(s => s.AddPrismAgents().UseRedactor(new Recording()).UseDevelopmentKeyProvider(), durable: true);
        await StartAsync(s => s.AddPrismAgents().UseRedactor(new Recording()), durable: false);
    }

    [Fact]
    public async Task A_redactor_with_no_key_provider_over_a_durable_journal_is_refused_whatever_the_run_host()
    {
        // WP-9.4, R-21: an in-process host over durable stores would keep a waiting call's exact arguments in clear at rest.
        var journal = Substitute.For<IStepJournal>();
        journal.Descriptor.Returns(new StoreDescriptor("postgresql", Durable: true));
        var refused = async () => await StartAsync(s => s.AddPrismAgents().UseRedactor(new Recording()).Services.AddSingleton(journal), durable: false);

        var error = (await refused.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        error.Setting.Should().Be("Prism:Agents:Redaction:AllowLossyResume");
        error.Message.Should().Contain("step journal is durable");
        await StartAsync(s => s.AddPrismAgents(o => o.Redaction.AllowLossyResume = true).UseRedactor(new Recording()).Services.AddSingleton(journal), durable: false);
        await StartAsync(s => s.AddPrismAgents().UseRedactor(new Recording()).UseDevelopmentKeyProvider().Services.AddSingleton(journal), durable: false);
    }

    [Fact]
    public async Task A_run_that_ends_while_a_step_waits_for_approval_keeps_nothing_exact()
    {
        // WP-9.4, R-20: an expiry, a cancellation or a limit ends the run with no commit of the waiting step; the end itself redacts what a resumed
        // step would have needed exactly.
        var (stores, run) = await StoresWithRunAsync(new ContentProtector(new Recording(), null));
        await stores.Journal.RecordResponseAsync(Acme, run, 0, Response("calling SECRET"), [Call("c1", """{"number":"SECRET-42"}""", ToolVerdict.Approval)], Ct);
        (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!.Calls.Single().Arguments.GetRawText().Should().Contain("SECRET-42", "the call waits");

        var ended = await stores.Runs.ProjectAsync(Acme, run, new RunProjection
        {
            Status = RunStatus.Cancelled,
            Sequence = 1,
            At = Next(),
            End = new RunEnd { Reason = RunEndReason.ApprovalExpired, Status = RunStatus.Cancelled },
        }, Ct);

        ended.Should().BeTrue();
        var step = (await stores.Journal.ReadAsync(Acme, run, 0, Ct)).Step!;
        (step.Response.Response.GetRawText(), step.Calls.Single().Arguments.GetRawText()).Should().Be(("""{"text":"calling [redacted]"}""", """{"number":"[redacted]-42"}"""));
        step.Calls.Single().ArgumentsSha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData("""{"number":"SECRET-42"}"""u8)), "the hash stays that of the exact arguments");
    }

    [Fact]
    public async Task A_redactor_that_throws_refuses_the_write_and_stores_nothing()
    {
        var (stores, run) = await StoresWithRunAsync(new ContentProtector(new Throwing(), null));
        var session = (await stores.Runs.GetAsync(Acme, run, Ct))!.Session;
        var before = (await stores.Sessions.GetAsync(Acme, session, Ct))!.NextSeq;

        var append = () => stores.Sessions.AppendAsync(Acme, session, before, [NewMessage.From(new ChatMessage(ChatRole.User, "SECRET"), Next())], Ct).AsTask();
        var error = (await append.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Message.Contains("SECRET", StringComparison.Ordinal)).Should().Be((AgentErrorCodes.RedactionFailed, false));
        (await stores.Sessions.GetAsync(Acme, session, Ct))!.NextSeq.Should().Be(before);

        var create = () => stores.Runs.CreateAsync(Acme, NewRun("SECRET input"), Ct).AsTask();
        (await create.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RedactionFailed);
    }

    [Fact]
    public async Task The_development_key_provider_is_refused_in_production_and_a_host_with_no_redactor_says_so()
    {
        var production = async () => await StartAsync(s => s.AddPrismAgents(o => o.Stores.InMemory.AllowInProduction = true).UseDevelopmentKeyProvider(),
            durable: false, environment: Environments.Production);
        (await production.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle(e => e.Setting == nameof(IKeyProvider));

        var logs = new Logs();
        await StartAsync(s => s.AddPrismAgents().Services.AddSingleton<ILoggerProvider>(logs), durable: false);
        logs.Messages.Should().Contain(m => m.StartsWith("No redactor is registered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_host_that_allows_plain_http_names_it_in_the_start_up_log_and_one_that_requires_TLS_does_not()
    {
        // NFR-SEC-1, design 09, section 11: the start-up log names each plain-text connection (WP-9.4, finding R-16).
        var plain = new Logs();
        await StartAsync(s => s.AddPrismAgents(o => o.Http.Outbound.RequireTls = false).Services.AddSingleton<ILoggerProvider>(plain), durable: false);
        var tls = new Logs();
        await StartAsync(s => s.AddPrismAgents().Services.AddSingleton<ILoggerProvider>(tls), durable: false);

        plain.Messages.Should().ContainSingle(m => m.StartsWith("Prism:Agents:Http:Outbound:RequireTls is false", StringComparison.Ordinal) && m.Contains("plain http", StringComparison.Ordinal));
        tls.Messages.Should().NotContain(m => m.Contains("RequireTls", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_connection_that_a_setting_of_its_own_lets_use_plain_text_is_named_in_the_start_up_log()
    {
        // NFR-SEC-1, design 09, section 11: a package reports the connections its settings let use plain text, and the check names each (R-16).
        var logs = new Logs();
        var source = Substitute.For<IPlainTextConnectionSource>();
        source.PlainTextConnections().Returns([new PlainTextConnection("The remote sandbox executor", "http://executor.internal:8080", "Prism:Agents:Sandbox:Remote:AllowPlainHttp")]);
        await StartAsync(s => s.AddPrismAgents().Services.AddSingleton<ILoggerProvider>(logs).AddSingleton(source), durable: false);

        logs.Messages.Should().ContainSingle(m => m == "The remote sandbox executor at http://executor.internal:8080 uses plain text, without TLS, as Prism:Agents:Sandbox:Remote:AllowPlainHttp allows.");
        logs.Messages.Should().NotContain(m => m.Contains("RequireTls", StringComparison.Ordinal), "the guard's switch for every connection is still on");
    }

    [Fact]
    public async Task The_development_key_provider_derives_a_key_per_tenant_and_version_and_keeps_old_versions_readable()
    {
        var provider = new DevelopmentKeyProvider(new byte[32]);
        var first = await provider.GetCurrentKeyAsync(Acme, ContentProtector.KeyPurpose, Ct);
        provider.Rotate().Should().Be(2);
        var second = await provider.GetCurrentKeyAsync(Acme, ContentProtector.KeyPurpose, Ct);
        (first.Id, second.Id).Should().Be(("dev-1", "dev-2"));
        var row = new ContentBinding(Acme, "t", "c", "k");
        var sealedByFirst = ContentProtector.Seal(first, row, "hello"u8);
        var reader = new ContentProtector(null, new DevelopmentKeyProvider(new byte[32]) { });
        var stale = () => reader.OpenAsync(row, sealedByFirst, Ct).AsTask();
        (await stale.Should().NotThrowAsync()).Subject.ToArray().Should().Equal("hello"u8.ToArray(), "the same master key derives the same key in another process");
        (await provider.GetKeyAsync(Acme, ContentProtector.KeyPurpose, "dev-3", Ct)).Should().BeNull("a version not yet reached");
        (await provider.GetKeyAsync(Acme, ContentProtector.KeyPurpose, "other-1", Ct)).Should().BeNull();
        var other = ContentProtector.Seal(await provider.GetCurrentKeyAsync(new TenantId("globex"), ContentProtector.KeyPurpose, Ct), row with { Tenant = new TenantId("globex") }, "x"u8);
        ContentEnvelope.KeyId(other).Should().Be("dev-2");
        var shortKey = () => new DevelopmentKeyProvider(new byte[8]);
        shortKey.Should().Throw<ArgumentException>();
    }

    private static async Task StartAsync(Action<IServiceCollection> configure, bool durable, string environment = "Development")
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = environment });
        configure(builder.Services);
        var host = Substitute.For<IRunHost>();
        host.Descriptor.Returns(new RunHostDescriptor("test", durable, default));
        builder.Services.AddSingleton(host);
        using var app = builder.Build();
        await app.StartAsync(Ct);
        await app.StopAsync(Ct);
    }

    private static async Task<(InMemoryStores Stores, RunId Run)> StoresWithRunAsync(ContentProtector content)
    {
        var stores = new InMemoryStores(new FakeTimeProvider(), content: content);
        var run = NewRun("hello");
        await stores.Runs.CreateAsync(Acme, run with { Input = [] }, Ct);
        return (stores, run.Id);
    }

    private static NewRun NewRun(string input)
    {
        var id = RunId.New(TimeProvider.System);
        return new NewRun
        {
            Id = id,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Next() },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "c0ffee",
            Limits = RunLimits.Default,
            Input = [NewMessage.From(new ChatMessage(ChatRole.User, input), Next(), id)],
            CreatedAt = Next(),
        };
    }

    private static ModelResponseRecord Response(string text) => new()
    {
        AgentName = "support",
        Response = JsonSerializer.SerializeToElement(new { text }),
        StartedAt = Next(),
        RespondedAt = Next(),
    };

    private static ToolCallRecord Call(string id, string arguments, ToolVerdict verdict) => new()
    {
        CallId = id,
        Tool = "refund_order",
        Risk = ToolRisk.StateChanging,
        Arguments = JsonElement.Parse(arguments),
        Verdict = verdict,
    };

    private static AuditRecordDraft Audit(RunId run) => new()
    {
        At = Next(),
        ActorKind = "service",
        ActorId = "test",
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = "refund_order",
        Outcome = "completed",
        Run = run,
    };

    private static long _ticks = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero).UtcTicks;

    private static DateTimeOffset Next() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerMillisecond), TimeSpan.Zero);

    private sealed class Recording : IRedactor
    {
        private readonly ConcurrentQueue<RedactionContext> _contexts = new();

        public IReadOnlyList<RedactionContext> Contexts => [.. _contexts];

        public string Redact(string text, RedactionContext context)
        {
            _contexts.Enqueue(context);
            return text.Replace("SECRET", "[redacted]", StringComparison.Ordinal);
        }
    }

    private sealed class Throwing : IRedactor
    {
        public string Redact(string text, RedactionContext context) => throw new InvalidOperationException($"no: {text}");
    }

    private sealed class Logs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(Logs logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                logs.Messages.Enqueue(formatter(state, exception));
        }
    }
}
