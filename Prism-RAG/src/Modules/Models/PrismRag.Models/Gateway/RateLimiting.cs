using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Gateway;

/// <summary>
/// The rate limits of a provider instance: requests and tokens a minute, from the instance's settings
/// (<c>requestsPerMinute</c>, <c>tokensPerMinute</c>) where its provider declares them, else from the model's metadata
/// (<see cref="ModelDescriptor.Extra"/>, under the same names). A limit that is not given does not apply.
/// </summary>
internal readonly record struct InstanceRateLimits(int? RequestsPerMinute, int? TokensPerMinute)
{
    public const string RequestsPerMinuteName = "requestsPerMinute";

    public const string TokensPerMinuteName = "tokensPerMinute";

    public bool Any => RequestsPerMinute is not null || TokensPerMinute is not null;

    public static InstanceRateLimits From(IReadOnlyDictionary<string, string> settings, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(model);
        return new(Read(RequestsPerMinuteName), Read(TokensPerMinuteName));

        int? Read(string name) =>
            Positive(settings.TryGetValue(name, out var set) ? set : null) ?? Positive(model.Extra is { } extra && extra.TryGetValue(name, out var listed) ? listed : null);

        static int? Positive(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
    }
}

/// <summary>
/// A token bucket that fills continuously: its capacity is a minute's budget, and it refills at a sixtieth of that a
/// second. A take asks for more than is left only to learn how long to wait; a reconciliation may leave it below zero,
/// so that a call that used more than it reserved is paid for by the next.
/// </summary>
internal sealed class TokenBucket
{
    private readonly double _perMinute;
    private readonly double _perSecond;
    private readonly TimeProvider _timeProvider;
    private double _available;
    private long _stamp;

    public TokenBucket(double perMinute, TimeProvider timeProvider)
    {
        _perMinute = perMinute;
        _perSecond = perMinute / 60d;
        _timeProvider = timeProvider;
        _available = perMinute;
        _stamp = timeProvider.GetTimestamp();
    }

    public double Capacity => _perMinute;

    /// <summary>What is left now; the caller holds the budget's lock.</summary>
    public double Available
    {
        get
        {
            Refill();
            return _available;
        }
    }

    /// <summary>How long until the amount is there; zero when it is there now. The caller holds the budget's lock.</summary>
    public TimeSpan WaitFor(double amount)
    {
        Refill();
        var needed = Math.Min(amount, _perMinute) - _available;
        return needed <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(needed / _perSecond);
    }

    public void Take(double amount) => _available -= Math.Min(amount, _perMinute);

    public void Give(double amount)
    {
        Refill();
        _available = Math.Min(_perMinute, _available + amount);
    }

    private void Refill()
    {
        var now = _timeProvider.GetTimestamp();
        _available = Math.Min(_perMinute, _available + (_timeProvider.GetElapsedTime(_stamp, now).TotalSeconds * _perSecond));
        _stamp = now;
    }
}

/// <summary>The request and token budgets of one provider instance, taken together so that a call waits for both.</summary>
internal sealed class InstanceBudget(InstanceRateLimits limits, TimeProvider timeProvider)
{
    private readonly Lock _lock = new();
    private readonly TokenBucket? _requests = limits.RequestsPerMinute is { } requests ? new TokenBucket(requests, timeProvider) : null;
    private readonly TokenBucket? _tokens = limits.TokensPerMinute is { } tokens ? new TokenBucket(tokens, timeProvider) : null;

    /// <summary>The tokens left now, for tests and diagnostics.</summary>
    public double TokensAvailable
    {
        get
        {
            lock (_lock)
            {
                return _tokens?.Available ?? double.PositiveInfinity;
            }
        }
    }

    /// <summary>Takes one request and the tokens, and answers zero; or takes nothing and answers how long to wait.</summary>
    public TimeSpan TryAcquire(int tokens)
    {
        lock (_lock)
        {
            var wait = TimeSpan.Zero;
            if (_requests?.WaitFor(1) is { } forRequest && forRequest > wait)
            {
                wait = forRequest;
            }

            if (_tokens?.WaitFor(tokens) is { } forTokens && forTokens > wait)
            {
                wait = forTokens;
            }

            if (wait == TimeSpan.Zero)
            {
                _requests?.Take(1);
                _tokens?.Take(tokens);
            }

            return wait;
        }
    }

    /// <summary>Settles what a call reserved with what it used: a call that used less gives back, one that used more pays.</summary>
    public void Reconcile(int reserved, int used)
    {
        lock (_lock)
        {
            _tokens?.Give(Math.Min(reserved, _tokens.Capacity) - used);
        }
    }
}

/// <summary>The budgets of the provider instances, shared by every client of an instance in the host.</summary>
internal sealed class RateLimiterRegistry(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<(Guid Instance, InstanceRateLimits Limits), InstanceBudget> _budgets = new();

    /// <summary>The instance's budget for its limits, or none when no limit applies.</summary>
    public InstanceBudget? For(Guid instance, InstanceRateLimits limits) =>
        limits.Any ? _budgets.GetOrAdd((instance, limits), key => new InstanceBudget(key.Limits, timeProvider)) : null;
}

/// <summary>Waits for an instance's budget before a call: in the interactive lane only briefly, in the background lane as long as it takes.</summary>
internal static class BudgetWait
{
    public static async Task AcquireAsync(InstanceBudget budget, int tokens, ModelLane lane, TimeSpan interactiveMaxWait, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (budget.TryAcquire(tokens) is var wait && wait > TimeSpan.Zero)
        {
            if (lane == ModelLane.Interactive && waited + wait > interactiveMaxWait)
            {
                throw new ThrottledPortException($"The provider instance is at its rate limit. Try again in {Math.Ceiling(wait.TotalSeconds):0} seconds.", wait);
            }

            await Task.Delay(wait, timeProvider, cancellationToken).ConfigureAwait(false);
            waited += wait;
        }
    }
}

/// <summary>
/// Holds a chat call to its instance's budgets: it reserves a request and the tokens the call may use (an estimate of
/// the prompt and the most it may write), and settles the reservation with the tokens the provider reports.
/// </summary>
internal sealed class RateLimitingChatClient(IChatClient inner, InstanceBudget budget, ModelDescriptor model, ModelLane lane, TimeSpan interactiveMaxWait, TimeProvider timeProvider, ITokenCounter? counter = null) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyCollection<ChatMessage> ?? [.. messages];
        var reserved = Reservation(list, options);
        await BudgetWait.AcquireAsync(budget, reserved, lane, interactiveMaxWait, timeProvider, cancellationToken).ConfigureAwait(false);
        var used = 0;
        try
        {
            var response = await base.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
            used = (int)(response.Usage?.TotalTokenCount ?? reserved);
            return response;
        }
        finally
        {
            budget.Reconcile(reserved, used);
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyCollection<ChatMessage> ?? [.. messages];
        var reserved = Reservation(list, options);
        await BudgetWait.AcquireAsync(budget, reserved, lane, interactiveMaxWait, timeProvider, cancellationToken).ConfigureAwait(false);
        long? used = null;
        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(list, options, cancellationToken).ConfigureAwait(false))
            {
                foreach (var usage in update.Contents.OfType<UsageContent>())
                {
                    used = (used ?? 0) + (usage.Details.TotalTokenCount ?? 0);
                }

                yield return update;
            }
        }
        finally
        {
            budget.Reconcile(reserved, (int)(used ?? reserved));
        }
    }

    private int Reservation(IEnumerable<ChatMessage> messages, ChatOptions? options) =>
        TokenEstimate.Of(messages, counter) + (options?.MaxOutputTokens ?? model.MaxOutputTokens ?? 0);
}

/// <summary>Holds an embedding call to its instance's budgets, reserving the estimated tokens of its inputs.</summary>
internal sealed class RateLimitingEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, InstanceBudget budget, ModelLane lane, TimeSpan interactiveMaxWait, TimeProvider timeProvider, ITokenCounter? counter = null)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = values as IReadOnlyCollection<string> ?? [.. values];
        var reserved = list.Sum(value => TokenEstimate.Of(value, counter));
        await BudgetWait.AcquireAsync(budget, reserved, lane, interactiveMaxWait, timeProvider, cancellationToken).ConfigureAwait(false);
        var used = 0;
        try
        {
            var embeddings = await base.GenerateAsync(list, options, cancellationToken).ConfigureAwait(false);
            used = (int)(embeddings.Usage?.TotalTokenCount ?? embeddings.Usage?.InputTokenCount ?? reserved);
            return embeddings;
        }
        finally
        {
            budget.Reconcile(reserved, used);
        }
    }
}

/// <summary>Removes what must not leave from the text of every message before it is sent (design document 07, section 7.2).</summary>
internal sealed class RedactionChatClient(IChatClient inner, IRedactor redactor, WorkspaceId workspace) : DelegatingChatClient(inner)
{
    private readonly RedactionContext _context = new(RedactionPurpose.ModelCall, workspace);

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(Redacted(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(Redacted(messages), options, cancellationToken);

    private List<ChatMessage> Redacted(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var redacted = new List<ChatMessage>();
        foreach (var message in messages)
        {
            var copy = message.Clone();
            copy.Contents = [.. message.Contents.Select(content => content is TextContent text ? new TextContent(redactor.Redact(text.Text, _context)) : content)];
            redacted.Add(copy);
        }

        return redacted;
    }
}
