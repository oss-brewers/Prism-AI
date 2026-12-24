using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway;

namespace Prism.Agents.Evaluation;

/// <summary>Runs an evaluation set against an agent and scores every run (design 13, section 7; EVL-3): offline on a test host with scripted
/// models, replayed from a cassette, or live on a host's own services. Each case is an ordinary run, started through the host's
/// <see cref="IAgentRunner"/>, so tenancy, limits, policy and audit apply to it. Cases run with bounded concurrency, each is scored by the
/// built-in evaluators, the evaluators given and the set's graders, all of the library's <see cref="IEvaluator"/>, and a model-graded evaluator
/// judges with a model reached through Prism Gateway.</summary>
/// <example>
/// <code>
/// EvaluationReport report = await EvaluationRunner.For(host, "support")
///     .WithCases(await EvaluationSet.LoadAsync("cases/refunds.jsonl"))
///     .WithEvaluators(new RelevanceEvaluator())
///     .WithJudge("scripted/judge")
///     .RunAsync(cancellationToken);
/// </code>
/// </example>
public sealed class EvaluationRunner
{
    /// <summary>The feature a judging model's calls are made for, which Prism Gateway's usage records.</summary>
    public const string JudgeFeature = "evaluation";

    private readonly IAgentRunner _runner;
    private readonly IModelGateway? _gateway;
    private readonly TenantId _tenant;
    private readonly TimeProvider _time;
    private readonly List<IEvaluator> _evaluators = [];
    private string? _agent;
    private EvaluationSet? _set;
    private bool _builtIns = true;
    private string? _judgeModel;
    private ChatConfiguration? _judge;
    private int _concurrency = 1;
    private TimeSpan _caseTimeout = TimeSpan.FromMinutes(5);
    private ClaimsPrincipal? _caller;
    private string? _execution;

    private EvaluationRunner(IAgentRunner runner, IModelGateway? gateway, TenantId tenant, TimeProvider time, string? agent)
    {
        _runner = runner;
        _gateway = gateway;
        _tenant = tenant;
        _time = time;
        _agent = agent;
    }

    /// <summary>A runner on a test host: its scripted models, or its cassette, answer the runs, and its clock dates the report.</summary>
    /// <param name="host">The host.</param>
    /// <param name="agent">The agent; the set's when null.</param>
    /// <returns>The runner.</returns>
    public static EvaluationRunner For(AgentTestHost host, string? agent = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new EvaluationRunner(host.Runner, host.Gateway, host.Tenant, host.Time, agent);
    }

    /// <summary>A runner on a host's own services, for a live evaluation: its runner, its model gateway for a judging model, and its clock. The
    /// host's run host must be started.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="agent">The agent; the set's when null.</param>
    /// <param name="tenant">The tenant of a judging model's calls; the default tenant when null. The runs' tenant is the one the host resolves
    /// for the caller (<see cref="WithCaller"/>).</param>
    /// <returns>The runner.</returns>
    public static EvaluationRunner ForServices(IServiceProvider services, string? agent = null, TenantId? tenant = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new EvaluationRunner(services.GetRequiredService<IAgentRunner>(), services.GetService<IModelGateway>(), tenant ?? TenantId.Default,
            services.GetService<TimeProvider>() ?? TimeProvider.System, agent);
    }

    /// <summary>Gives the cases.</summary>
    /// <param name="set">The set.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithCases(EvaluationSet set)
    {
        _set = set ?? throw new ArgumentNullException(nameof(set));
        return this;
    }

    /// <summary>Gives the cases, as a set named <c>cases</c>.</summary>
    /// <param name="cases">The cases.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithCases(IEnumerable<EvaluationCase> cases) => WithCases(new EvaluationSet("cases", cases ?? throw new ArgumentNullException(nameof(cases))));

    /// <summary>Adds evaluators, after the built-in ones: code-based or model-graded, any of the library's.</summary>
    /// <param name="evaluators">The evaluators.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithEvaluators(params IEvaluator[] evaluators)
    {
        ArgumentNullException.ThrowIfNull(evaluators);
        _evaluators.AddRange(evaluators.Select(e => e ?? throw new ArgumentException("An evaluator is null.", nameof(evaluators))));
        return this;
    }

    /// <summary>Leaves the built-in evaluators out: only the evaluators given and the set's graders score.</summary>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithoutBuiltInEvaluators()
    {
        _builtIns = false;
        return this;
    }

    /// <summary>Names the judging model of the model-graded evaluators, reached through the host's Prism Gateway for the runner's tenant, with
    /// the feature <see cref="JudgeFeature"/>.</summary>
    /// <param name="model">The model, <c>connection/model</c>.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithJudge(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        _judgeModel = model;
        _judge = null;
        return this;
    }

    /// <summary>Gives the judging model's chat configuration directly.</summary>
    /// <param name="judge">The configuration.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithJudge(ChatConfiguration judge)
    {
        _judge = judge ?? throw new ArgumentNullException(nameof(judge));
        _judgeModel = null;
        return this;
    }

    /// <summary>Sets how many cases run at once; one by default, which a scripted model, answering in order, needs.</summary>
    /// <param name="maxConcurrency">At least one.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithConcurrency(int maxConcurrency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        _concurrency = maxConcurrency;
        return this;
    }

    /// <summary>Sets how long a case's run may take before the case fails; five minutes by default. The run itself goes on.</summary>
    /// <param name="timeout">The time, in real time.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithCaseTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        _caseTimeout = timeout;
        return this;
    }

    /// <summary>Sets the caller of every run, from which the host resolves the runs' tenant.</summary>
    /// <param name="caller">The caller.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithCaller(ClaimsPrincipal caller)
    {
        _caller = caller ?? throw new ArgumentNullException(nameof(caller));
        return this;
    }

    /// <summary>Names the execution, which the library's store groups results by; the time the evaluation begins otherwise.</summary>
    /// <param name="execution">The name.</param>
    /// <returns>This runner.</returns>
    public EvaluationRunner WithExecutionName(string execution)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(execution);
        _execution = execution;
        return this;
    }

    /// <summary>Runs every case and scores it.</summary>
    /// <param name="ct">Cancels the evaluation.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">No cases, no agent, or graders without a judging model.</exception>
    public async Task<EvaluationReport> RunAsync(CancellationToken ct = default)
    {
        var set = _set ?? throw new InvalidOperationException("No cases: give an evaluation set with WithCases.");
        var agent = _agent ?? set.Agent ?? throw new InvalidOperationException($"No agent: the set '{set.Name}' names none, so name one to EvaluationRunner.For.");
        var evaluators = (_builtIns ? BuiltInEvaluators.Create() : []).Concat(_evaluators).Concat(set.Graders.Select(QualityGraders.Create)).ToList();
        if (evaluators.Count == 0)
        {
            throw new InvalidOperationException("No evaluator: the built-in evaluators were left out and none was given.");
        }

        var judge = await JudgeAsync(ct);
        if (judge is null && set.Graders.Count > 0)
        {
            throw new InvalidOperationException($"The set '{set.Name}' asks for the graders {string.Join(", ", set.Graders)}, which need a judging model: name one with WithJudge.");
        }

        var createdAt = _time.GetUtcNow();
        var execution = _execution ?? createdAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        using var slots = new SemaphoreSlim(_concurrency, _concurrency);
        var results = await Task.WhenAll(set.Cases.Select(async c =>
        {
            await slots.WaitAsync(ct);
            try
            {
                return await RunCaseAsync(set, agent, c, evaluators, judge, ct);
            }
            finally
            {
                slots.Release();
            }
        }));
        return new EvaluationReport(set.Name, agent, execution, createdAt, results);
    }

    private async ValueTask<ChatConfiguration?> JudgeAsync(CancellationToken ct)
    {
        if (_judge is not null || _judgeModel is null)
        {
            return _judge;
        }

        var gateway = _gateway ?? throw new InvalidOperationException($"The judging model '{_judgeModel}' is reached through Prism Gateway, and the host has no IModelGateway.");
        var request = ModelRequest.For(_judgeModel, JudgeFeature) with { Tenant = _tenant.Value };
        return new ChatConfiguration(await gateway.GetChatClientAsync(request, ct));
    }

    private async Task<EvaluationCaseResult> RunCaseAsync(EvaluationSet set, string agent, EvaluationCase evaluationCase, IReadOnlyList<IEvaluator> evaluators,
        ChatConfiguration? judge, CancellationToken ct)
    {
        List<ChatMessage> input = [.. evaluationCase.History.Select(m => m.Clone()), new ChatMessage(ChatRole.User, evaluationCase.Input)];
        var request = new RunRequest
        {
            Agent = agent,
            Input = input,
            Caller = _caller,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["evaluation.set"] = set.Name, ["evaluation.case"] = evaluationCase.Id },
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_caseTimeout);
        RunResult result;
        var events = new List<RunEvent>();
        try
        {
            var handle = await _runner.StartAsync(request, timeout.Token);
            result = await handle.WaitAsync(timeout.Token);
            await foreach (var e in handle.ReadEventsAsync(0, timeout.Token))
            {
                events.Add(e);
            }
        }
        catch (RunRefusedException e)
        {
            return WithoutRun(evaluationCase, input, $"The run was refused: {e.Error.Code} {e.Error.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return WithoutRun(evaluationCase, input, string.Create(CultureInfo.InvariantCulture, $"The run did not end within {_caseTimeout}."));
        }

        var context = new AgentRunContext(evaluationCase, result, events);
        var response = new ChatResponse([.. Answer(result.Messages, input)])
        {
            Usage = new UsageDetails { InputTokenCount = result.Usage.InputTokens, OutputTokenCount = result.Usage.OutputTokens, TotalTokenCount = result.Usage.TotalTokens },
        };
        var metrics = new List<EvaluationMetric>();
        foreach (var evaluator in evaluators)
        {
            try
            {
                var evaluation = await evaluator.EvaluateAsync(input, response, judge, [context], ct);
                metrics.AddRange(evaluation.Metrics.Values);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var metric = new BooleanMetric(evaluator.EvaluationMetricNames.FirstOrDefault() ?? evaluator.GetType().Name, null, $"{evaluator.GetType().Name} failed: {e.Message}");
                metric.AddDiagnostics(EvaluationDiagnostic.Error($"{evaluator.GetType().Name} failed: {e.Message}"));
                metrics.Add(metric);
            }
        }

        // Two evaluators may name a metric alike: the library's result keys them apart, the report keeps both in order.
        var library = new Dictionary<string, EvaluationMetric>(StringComparer.Ordinal);
        foreach (var metric in metrics)
        {
            var key = metric.Name;
            for (var n = 2; library.ContainsKey(key); n++)
            {
                key = string.Create(CultureInfo.InvariantCulture, $"{metric.Name} ({n})");
            }

            library[key] = metric;
        }

        return new EvaluationCaseResult
        {
            Case = evaluationCase.Id,
            Tags = evaluationCase.Tags,
            Run = result.Run,
            Status = result.Status,
            EndReason = result.EndReason,
            Output = result.Output,
            Error = result.Error is { } error ? $"{error.Code}: {error.Message}" : null,
            Metrics = [.. metrics.Select(EvaluationMetricResult.From)],
            Steps = result.Steps,
            InputTokens = result.Usage.InputTokens,
            OutputTokens = result.Usage.OutputTokens,
            Cost = result.EstimatedCost,
            Currency = result.Currency,
            Messages = input,
            Response = response,
            Evaluation = new EvaluationResult(library),
        };
    }

    // A case with no run fails on one metric, "Run", whose reason says why.
    private static EvaluationCaseResult WithoutRun(EvaluationCase evaluationCase, List<ChatMessage> input, string why)
    {
        var metric = new BooleanMetric("Run", false, why) { Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Unacceptable, failed: true, why) };
        return new EvaluationCaseResult
        {
            Case = evaluationCase.Id,
            Tags = evaluationCase.Tags,
            Error = why,
            Metrics = [EvaluationMetricResult.From(metric)],
            Messages = input,
            Evaluation = new EvaluationResult(metric),
        };
    }

    // The messages the run added after its input: the run's session holds the input first.
    private static IEnumerable<ChatMessage> Answer(IReadOnlyList<ChatMessage> messages, List<ChatMessage> input)
    {
        var echoed = messages.Count >= input.Count && input.Select((m, i) => m.Role == messages[i].Role && string.Equals(m.Text, messages[i].Text, StringComparison.Ordinal)).All(b => b);
        return echoed ? messages.Skip(input.Count) : messages.Where(m => m.Role != ChatRole.User);
    }
}
