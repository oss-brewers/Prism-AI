using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing;

/// <summary>What a cassette does with the test host's models.</summary>
public enum CassetteMode
{
    /// <summary>The models are not called: each request is answered from the cassette, and one it does not hold is a miss.</summary>
    Replay,

    /// <summary>The models are called, and every exchange is recorded in the cassette.</summary>
    Record,
}

/// <summary>The test host's model gateway with a cassette (WP-8.6): Prism Gateway's recording and replay clients behind the gateway the agents
/// ask, with the exchanges of each agent version kept apart, so that a request of a changed agent is a miss. The inner gateway still resolves
/// every request, so that its refusals are what they would be. A miss, and a recording stopped on a secret, reach the run as a model's failure
/// (<see cref="ModelResponseException"/>), as anything a provider lets through does, so that the run ends failed; the misses are kept for the test.</summary>
internal sealed class CassetteModelGateway(IModelGateway inner, AgentCassette cassette, CassetteMode mode, CassetteModelGateway.VersionOf versionOf,
    Func<IRedactor?> redactor, TenantId tenant) : IModelGateway
{
    private readonly ConcurrentDictionary<string, ReplayChatClient> _replay = new(StringComparer.Ordinal);
    private readonly List<string> _misses = [];
    private readonly Lock _gate = new();

    /// <summary>Finds the agent version a request is made for: its name and configuration hash.</summary>
    public delegate ValueTask<(string Agent, string ConfigHash)> VersionOf(ModelRequest request, CancellationToken ct);

    public IReadOnlyList<string> Misses
    {
        get
        {
            lock (_gate)
            {
                return [.. _misses];
            }
        }
    }

    public async ValueTask<IChatClient> GetChatClientAsync(ModelRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var client = await inner.GetChatClientAsync(request, ct);
        var (agent, hash) = await versionOf(request, ct);
        var model = request.Target is ModelTarget.Model target ? target.Reference : (ModelRef?)null;
        if (mode == CassetteMode.Record)
        {
            var exchanges = cassette.Record(agent, hash, model?.ToString());
            var gatewayRedactor = redactor() is { } r ? new CassetteHygiene.GatewayRedactor(r, tenant) : null;
            var answered = new Answered(client);
            return new HygieneGuard(new RecordingChatClient(answered, exchanges, gatewayRedactor), answered, cassette, model);
        }

        client.Dispose();
        if (cassette.Exchanges(agent, hash) is not { } recorded)
        {
            var held = cassette.Versions.Where(v => v.StartsWith(agent + "@", StringComparison.Ordinal)).ToList();
            var miss = $"The cassette holds no exchange of the agent '{agent}' at the version {hash}"
                + (held.Count == 0 ? "; it holds none of that agent." : $"; it holds {string.Join(", ", held)}. The agent changed since the recording: record the cassette again.");
            return new Replaying(null, this, model, miss);
        }

        return new Replaying(_replay.GetOrAdd(AgentCassette.Key(agent, hash), _ => new ReplayChatClient(recorded)), this, model, null);
    }

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRequest request, CancellationToken ct) =>
        inner.GetEmbeddingGeneratorAsync(request, ct);

    public ValueTask<IReranker> GetRerankerAsync(ModelRequest request, CancellationToken ct) => inner.GetRerankerAsync(request, ct);

    // What the run is given is a copy of what the cassette holds: the framework marks a tool call it has handled as informational, and that
    // change must reach neither the recording nor a later replay of the same exchange.
    private static ChatResponseUpdate Copy(ChatResponseUpdate update) =>
        JsonSerializer.Deserialize<ChatResponseUpdate>(JsonSerializer.Serialize(update, AIJsonUtilities.DefaultOptions), AIJsonUtilities.DefaultOptions)!;

    private static ChatResponse Copy(ChatResponse response) =>
        JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response, AIJsonUtilities.DefaultOptions), AIJsonUtilities.DefaultOptions)!;

    private ModelResponseException Miss(string miss, ModelRef? model, Exception? cause)
    {
        lock (_gate)
        {
            _misses.Add(miss);
        }

        return new ModelResponseException(miss, model, cause);
    }

    /// <summary>The real client, which says whether it answered: a failure of the recording client after an answer is the recording stopped.</summary>
    private sealed class Answered(IChatClient inner) : DelegatingChatClient(inner)
    {
        public bool Done { get; private set; }

        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            Done = true;
            return response;
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                yield return update;
            }

            Done = true;
        }
    }

    /// <summary>Marks the cassette failed, and fails the call as a model's failure, when Prism Gateway's recording client stops on a secret; and
    /// checks a streamed answer whole, since a secret split across chunks is in no single chunk that the recording client checks.</summary>
    private sealed class HygieneGuard(IChatClient recording, Answered answered, AgentCassette cassette, ModelRef? model) : DelegatingChatClient(recording)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return Copy(await base.GetResponseAsync(messages, options, cancellationToken));
            }
            catch (InvalidOperationException stopped) when (answered.Done)
            {
                throw Stopped(stopped);
            }
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var text = new StringBuilder();
            await using var updates = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (InvalidOperationException stopped) when (answered.Done)
                {
                    throw Stopped(stopped);
                }

                text.Append(updates.Current.Text);
                yield return Copy(updates.Current);
            }

            if (CassetteHygiene.HoldsSecret(text.ToString()))
            {
                throw Stopped(null);
            }
        }

        private ModelResponseException Stopped(Exception? cause)
        {
            cassette.Fail(CassetteHygiene.SecretFound);
            return new ModelResponseException("The cassette's " + CassetteHygiene.SecretFound, model, cause);
        }
    }

    /// <summary>A replay client shared by every step of one agent version, or the miss of a version the cassette does not hold; each miss is
    /// kept, and fails the call as a model's failure. Disposing it leaves the shared client.</summary>
    private sealed class Replaying(ReplayChatClient? replay, CassetteModelGateway gateway, ModelRef? model, string? missing) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return Copy(await (replay ?? throw new CassetteMissException(missing!)).GetResponseAsync(messages, options, cancellationToken));
            }
            catch (CassetteMissException miss)
            {
                throw gateway.Miss(miss.Message, model, miss);
            }
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (replay is null)
            {
                throw gateway.Miss(missing!, model, null);
            }

            await using var updates = replay.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync())
                    {
                        break;
                    }
                }
                catch (CassetteMissException miss)
                {
                    throw gateway.Miss(miss.Message, model, miss);
                }

                yield return Copy(updates.Current);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
