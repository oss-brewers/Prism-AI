using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;

namespace PrismRag.Infrastructure.Jobs;

/// <summary>
/// The typed view of a job's envelope that its handler receives. The envelope carries an id and routing values,
/// never the job's data: the handler loads that from its module's own record of the job.
/// </summary>
/// <typeparam name="TSelf">The payload type itself.</typeparam>
public interface IJobPayload<TSelf>
    where TSelf : IJobPayload<TSelf>
{
    /// <summary>The job type the payload belongs to, which selects the handler.</summary>
    static abstract string JobType { get; }

    /// <summary>Reads the payload from the envelope.</summary>
    static abstract TSelf FromEnvelope(JobEnvelope envelope);
}

/// <summary>Runs jobs of one type.</summary>
/// <typeparam name="TPayload">The payload of the job type.</typeparam>
public interface IJobHandler<in TPayload>
    where TPayload : IJobPayload<TPayload>
{
    /// <summary>
    /// Runs the job. Delivery is at least once, so the handler is idempotent. It honours the cancellation token,
    /// which ends when the worker stops or the lease is lost; an exception is retried by the retry policy.
    /// </summary>
    Task<JobOutcome> HandleAsync(TPayload payload, JobContext context, CancellationToken cancellationToken);
}

/// <summary>What a handler knows about the job besides its payload.</summary>
/// <param name="Envelope">The job's envelope.</param>
/// <param name="Attempt">The lease of the job this is, from 1; a stopping worker's lease is not counted.</param>
/// <param name="MaximumAttempts">How many attempts the retry policy allows the job type.</param>
public sealed record JobContext(JobEnvelope Envelope, int Attempt, int MaximumAttempts)
{
    /// <summary>True on the last attempt the retry policy allows.</summary>
    public bool IsLastAttempt => Attempt >= MaximumAttempts;
}

/// <summary>How a job ended, which decides what the worker tells the queue.</summary>
public abstract record JobOutcome
{
    private protected JobOutcome()
    {
    }

    /// <summary>The job is done: it is removed from the queue.</summary>
    public static JobOutcome Completed { get; } = new CompletedJobOutcome();

    /// <summary>The job was cancelled on purpose, for example by its user: it is removed from the queue, as when done.</summary>
    public static JobOutcome Cancelled { get; } = new CancelledJobOutcome();

    /// <summary>
    /// The job failed for a reason that may pass: it is tried again after the delay, or after the retry policy's
    /// delay when none is given, unless that was its last attempt.
    /// </summary>
    public static JobOutcome Retry(string reason, TimeSpan? delay = null) => new RetryJobOutcome(reason, delay);

    /// <summary>The job cannot succeed: it is set aside for an operator, with the reason.</summary>
    public static JobOutcome Fail(string reason) => new FailedJobOutcome(reason);

    /// <summary>The outcome's name, for telemetry.</summary>
    public abstract string Name { get; }
}

/// <summary>See <see cref="JobOutcome.Completed"/>.</summary>
public sealed record CompletedJobOutcome : JobOutcome
{
    /// <inheritdoc />
    public override string Name => "completed";
}

/// <summary>See <see cref="JobOutcome.Cancelled"/>.</summary>
public sealed record CancelledJobOutcome : JobOutcome
{
    /// <inheritdoc />
    public override string Name => "cancelled";
}

/// <summary>See <see cref="JobOutcome.Retry"/>.</summary>
/// <param name="Reason">Why.</param>
/// <param name="Delay">How long to wait, or null for the retry policy's delay.</param>
public sealed record RetryJobOutcome(string Reason, TimeSpan? Delay) : JobOutcome
{
    /// <inheritdoc />
    public override string Name => "retry";
}

/// <summary>See <see cref="JobOutcome.Fail"/>.</summary>
/// <param name="Reason">Why.</param>
public sealed record FailedJobOutcome(string Reason) : JobOutcome
{
    /// <inheritdoc />
    public override string Name => "failed";
}

/// <summary>The routing values the platform puts in a job's envelope.</summary>
public static class JobRouting
{
    /// <summary>The W3C trace context of the change that scheduled the job, so that the job continues its trace.</summary>
    public const string TraceParent = "traceparent";
}

/// <summary>How often and how soon a failed job is tried again.</summary>
public sealed class JobRetryOptions
{
    /// <summary>The delay before the second attempt; it doubles with every further one.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest delay.</summary>
    public TimeSpan MaximumDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How many attempts a job has before it is set aside.</summary>
    public int MaximumAttempts { get; set; } = 5;

    /// <summary>How far a delay may stray either way, as a fraction, so that jobs that failed together do not return together.</summary>
    public double Jitter { get; set; } = 0.2;

    /// <summary>Settings of a job type that differ from the above, by job type.</summary>
    public Dictionary<string, JobTypeRetryOptions> JobTypes { get; } = new(StringComparer.Ordinal);
}

/// <summary>The retry settings of one job type; what is not set comes from <see cref="JobRetryOptions"/>.</summary>
public sealed class JobTypeRetryOptions
{
    /// <summary>See <see cref="JobRetryOptions.BaseDelay"/>.</summary>
    public TimeSpan? BaseDelay { get; set; }

    /// <summary>See <see cref="JobRetryOptions.MaximumDelay"/>.</summary>
    public TimeSpan? MaximumDelay { get; set; }

    /// <summary>See <see cref="JobRetryOptions.MaximumAttempts"/>.</summary>
    public int? MaximumAttempts { get; set; }
}

/// <summary>Exponential backoff with jitter and a maximum number of attempts, per job type.</summary>
/// <param name="options">The settings.</param>
/// <param name="sample">A number in [0, 1] per call, for the jitter. A secure random number unless a test supplies one.</param>
public sealed class JobRetryPolicy(JobRetryOptions options, Func<double>? sample = null)
{
    private readonly Func<double> _sample = sample ?? (() => RandomNumberGenerator.GetInt32(0, 1_000_001) / 1_000_000.0);

    /// <summary>How many attempts a job of the type has.</summary>
    public int MaximumAttempts(string jobType) => Of(jobType)?.MaximumAttempts ?? options.MaximumAttempts;

    /// <summary>The delay before the attempt after <paramref name="attempt"/> failed.</summary>
    public TimeSpan DelayAfter(string jobType, int attempt)
    {
        var type = Of(jobType);
        var baseDelay = type?.BaseDelay ?? options.BaseDelay;
        var maximum = type?.MaximumDelay ?? options.MaximumDelay;
        var delay = baseDelay * Math.Pow(2, Math.Clamp(attempt - 1, 0, 30));
        var capped = delay < maximum ? delay : maximum;
        var factor = 1 + (options.Jitter * ((2 * _sample()) - 1));
        var jittered = capped * factor;
        return jittered < maximum ? jittered : maximum;
    }

    private JobTypeRetryOptions? Of(string jobType) => options.JobTypes.GetValueOrDefault(jobType);
}

/// <summary>A job type's handler, as the worker calls it.</summary>
/// <param name="JobType">The job type.</param>
/// <param name="Invoke">Reads the payload from the envelope and calls the handler resolved from the job's scope.</param>
public sealed record JobRegistration(string JobType, Func<IServiceProvider, JobContext, CancellationToken, Task<JobOutcome>> Invoke);

/// <summary>Maps job types to their handlers. A job type has one.</summary>
public sealed class JobRegistry
{
    private readonly Dictionary<string, JobRegistration> _registrations = new(StringComparer.Ordinal);

    /// <summary>Creates the registry from the registrations.</summary>
    /// <exception cref="InvalidOperationException">A job type is registered twice.</exception>
    public JobRegistry(IEnumerable<JobRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        foreach (var registration in registrations)
        {
            if (!_registrations.TryAdd(registration.JobType, registration))
            {
                throw new InvalidOperationException($"The job type '{registration.JobType}' has two handlers; a job type has one.");
            }
        }
    }

    /// <summary>The job types with a handler.</summary>
    public IReadOnlyCollection<string> JobTypes => _registrations.Keys;

    /// <summary>The registration of a job type, or null.</summary>
    public JobRegistration? Find(string jobType) => _registrations.GetValueOrDefault(jobType);
}

/// <summary>Registers job handlers.</summary>
public static class JobServiceCollectionExtensions
{
    /// <summary>Registers the handler of a job type. The worker resolves it from a scope of its own per job.</summary>
    public static IServiceCollection AddJobHandler<TPayload, THandler>(this IServiceCollection services)
        where TPayload : IJobPayload<TPayload>
        where THandler : class, IJobHandler<TPayload>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<THandler>();
        services.AddSingleton(new JobRegistration(
            TPayload.JobType,
            (provider, context, cancellationToken) => provider.GetRequiredService<THandler>().HandleAsync(TPayload.FromEnvelope(context.Envelope), context, cancellationToken)));
        return services;
    }
}
