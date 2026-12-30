using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Sandbox;
using Prism.Gateway;
using Prism.Studio.Effects;
using Prism.Studio.Nodes.Execution;
using NodesLedger = Prism.Studio.Nodes.Execution.IRunEffectLedger;
using StudioLedger = Prism.Studio.Effects.IRunEffectLedger;

namespace Prism.Studio.Runtime.Flows;

/// <summary>A flow's model calls through Prism Gateway (T7.5; L05, section 6): the run's workspace as the tenant, the feature
/// <c>studio.flow.model</c>, the run, the node and the step as the call's tags; a route stays a route.</summary>
public sealed class GatewayNodeModels(IModelGateway gateway) : INodeModels
{
    /// <summary>The code of a model call the gateway refused.</summary>
    public const string RefusedCode = "model.refused";

    /// <summary>A model target as a node names it: <c>connection/model</c>, <c>route:name</c>, <c>default:kind</c>, or <c>default</c> (and none)
    /// for the default chat model.</summary>
    public static ModelTarget Target(string? model) => model switch
    {
        null or "" or "default" => new ModelTarget.Default(ModelKind.Chat),
        _ when model.StartsWith("route:", StringComparison.Ordinal) => new ModelTarget.Route(model[6..]),
        _ when model.StartsWith("default:", StringComparison.Ordinal) => new ModelTarget.Default(Enum.Parse<ModelKind>(model[8..], ignoreCase: true)),
        _ => ModelTarget.FromModelRef(ModelRef.Parse(model)),
    };

    /// <inheritdoc />
    public async ValueTask<ModelAnswer> CompleteAsync(NodeCall call, ModelPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(prompt);
        var request = new ModelRequest
        {
            Tenant = call.Workspace.Value,
            Target = Target(prompt.Model),
            Use = new ModelUse(prompt.Feature)
            {
                Tags = new ModelCallTags
                {
                    RunId = call.Run?.Run.Value,
                    Step = call.Step,
                    ResourceId = call.NodeId,
                    Extra = new Dictionary<string, string> { ["node"] = call.NodeId, ["call"] = call.IdempotencyKey.Length <= ModelCallTags.MaxValueLength ? call.IdempotencyKey : call.IdempotencyKey[..ModelCallTags.MaxValueLength] },
                },
            },
        };
        List<ChatMessage> messages = prompt.Instructions is { Length: > 0 } instructions
            ? [new(ChatRole.System, instructions), new(ChatRole.User, prompt.Prompt)]
            : [new(ChatRole.User, prompt.Prompt)];
        var options = prompt.OutputSchema is { } schema ? new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "output") } : null;
        ChatResponse response;
        try
        {
            var client = await gateway.GetChatClientAsync(request, cancellationToken);
            response = await client.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (ModelException exception)
        {
            throw new NodeFailedException(RefusedCode, exception.Message);
        }

        var text = response.Text ?? string.Empty;
        JsonElement? structured = null;
        if (prompt.OutputSchema is not null)
        {
            try
            {
                structured = JsonElement.Parse(text);
            }
            catch (JsonException exception)
            {
                throw new NodeFailedException(RunLimits.NodeFailedCode, $"The model's answer was to be JSON and is not: {exception.Message}");
            }
        }

        return new ModelAnswer(text, structured, new NodeUsage(response.Usage?.InputTokenCount ?? 0, response.Usage?.OutputTokenCount ?? 0));
    }
}

/// <summary>Whether a workspace's policy allows a host at run time (T7.5; L08, section 4.4): asked by a flow's HTTP node
/// (<see cref="GuardedNodeHttp"/>) and by the <c>http</c> tool source for an agent's tool and a flow's tool node. The runtime pack references no
/// module, so the host that composes it with Studio's policy fills it: Studio's host does wherever it runs the runtime role, over the
/// workspace's policy in force. Without one, every host the guarded client reaches is allowed, and only the publication's validation
/// (<c>CNV-608</c>) has checked it.</summary>
public interface IFlowHostPolicy
{
    /// <summary>Whether the workspace allows the host.</summary>
    ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct);
}

/// <summary>Allows every host: the policy of a host that registered none, which is one of another product that loads the runtime pack without
/// Studio's policy to read. Studio's own host never keeps it where it runs flows.</summary>
public sealed class AnyHostPolicy : IFlowHostPolicy
{
    /// <inheritdoc />
    public ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>A flow's HTTP requests through the guarded client (T7.5; L05, section 7): a host the workspace's policy allows, the credential read
/// by name at the call as a bearer token, an <c>Idempotency-Key</c> for a method that is not safe, and at most a mebibyte of the answer.</summary>
public sealed class GuardedNodeHttp(Infrastructure.Http.GuardedHttpClientFactory clients, IFlowHostPolicy hosts, Secrets.ISecretReader secrets) : INodeHttp
{
    /// <summary>The code of a request to a host the workspace does not allow.</summary>
    public const string HostRefusedCode = "http.host_refused";

    /// <summary>The most characters of an answer the node keeps.</summary>
    public const int MaximumBody = 1024 * 1024;

    private static readonly HashSet<string> Safe = new(StringComparer.Ordinal) { "GET", "HEAD", "OPTIONS" };

    /// <summary>A text with a secret's value replaced.</summary>
    public static string Redact(string text, string? secret) =>
        secret is { Length: >= 4 } && text.Contains(secret, StringComparison.Ordinal) ? text.Replace(secret, "[redacted]", StringComparison.Ordinal) : text;

    /// <inheritdoc />
    public async ValueTask<HttpAnswer> SendAsync(NodeCall call, HttpCall request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
        {
            throw new NodeFailedException(RunLimits.InputFailedCode, $"'{request.Url}' is not an http or https address.");
        }

        if (!await hosts.AllowsAsync(call.Workspace, url.Host, cancellationToken))
        {
            throw new NodeFailedException(HostRefusedCode, $"The workspace's policy does not allow requests to {url.Host}.");
        }

        using var message = new HttpRequestMessage(new HttpMethod(request.Method), url);
        if (request.Body is { } body && !Safe.Contains(request.Method))
        {
            message.Content = new StringContent(body, Encoding.UTF8, request.Headers.TryGetValue("Content-Type", out var type) ? MediaTypeHeaderValue.Parse(type).MediaType : "application/json");
        }

        foreach (var (name, value) in request.Headers.Where(h => !string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            message.Headers.TryAddWithoutValidation(name, value);
        }

        if (!Safe.Contains(request.Method))
        {
            message.Headers.Remove("Idempotency-Key");
            message.Headers.TryAddWithoutValidation("Idempotency-Key", call.IdempotencyKey);
        }

        string? secret = null;
        if (request.Credential is { Length: > 0 } credential)
        {
            secret = await secrets.ReadAsync(call.Workspace, credential, cancellationToken);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        try
        {
            using var client = clients.CreateClient();
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            var headers = response.Headers.Concat(response.Content.Headers).GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(h => h.Value)), StringComparer.OrdinalIgnoreCase);
            // A target that echoes the credential does not put it in the run's state, its summaries or its checkpoints.
            text = Redact(text.Length <= MaximumBody ? text : text[..MaximumBody], secret);
            foreach (var name in headers.Keys.ToList())
            {
                headers[name] = Redact(headers[name], secret);
            }

            return new HttpAnswer((int)response.StatusCode, text, response.Content.Headers.ContentType?.MediaType, headers);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The request to {url.Host} failed: {exception.Message}", exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException($"The request to {url.Host} took longer than {request.Timeout}.");
        }
    }
}

/// <summary>A flow's code in Prism-Agents' sandbox (T7.5; L05, section 6): a sandbox of its own for the execution, at the isolation the inlined
/// sandbox plan asks for, without a network, under the node's time limit; a program that fails is the node's failure.</summary>
public sealed class AgentsNodeSandbox(IServiceProvider services, TimeProvider time) : INodeSandbox
{
    /// <summary>The code of a program that failed in the sandbox.</summary>
    public const string FailedCode = "code.failed";

    /// <inheritdoc />
    public async ValueTask<CodeAnswer> RunAsync(NodeCall call, CodeCall code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(code);
        var provider = services.GetService<ISandboxProvider>() ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host has no sandbox to run code in.");
        var isolation = code.Sandbox is { ValueKind: JsonValueKind.Object } plan && plan.TryGetProperty("isolation", out var level) && level.ValueKind == JsonValueKind.String
                        && Enum.TryParse<SandboxIsolation>(level.GetString(), ignoreCase: true, out var parsed)
            ? parsed
            : SandboxIsolation.SharedKernel;
        var spec = new SandboxSpec(new Prism.Agents.Tenancy.TenantId(call.Workspace.Value), Prism.Agents.SessionId.New(time), code.Language, isolation,
            SandboxLimits.Default with { WallClock = code.Timeout }, SandboxNetwork.None, TimeSpan.FromMinutes(1));
        await using var sandbox = await provider.AcquireAsync(spec, cancellationToken);
        var inputs = code.Inputs.ValueKind == JsonValueKind.Object ? code.Inputs.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal) : [];
        var run = await sandbox.ExecuteAsync(new SandboxRequest(code.Language, code.Source) { Inputs = inputs, TimeLimit = code.Timeout }, cancellationToken);
        if (run.ExitCode != 0 || run.TimedOut)
        {
            throw new NodeFailedException(FailedCode, run.TimedOut ? $"The code ran longer than {code.Timeout}." : $"The code ended with {run.ExitCode}: {run.StandardError}");
        }

        return new CodeAnswer(run.Result ?? JsonSerializer.SerializeToElement(run.StandardOutput), run.StandardOutput);
    }
}

/// <summary>The node pack's effect ledger over Studio's (<c>run_effects</c>): a node outside a run records nothing.</summary>
public sealed class RunEffectLedgerAdapter(StudioLedger ledger) : NodesLedger
{
    /// <inheritdoc />
    public ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        return ledger.BeginAsync(run.Workspace, run.Run, key, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        return ledger.CompleteAsync(run.Workspace, run.Run, key, cancellationToken);
    }
}

/// <summary>Studio's effect ledger in memory, for a host without PostgreSQL: it does not outlive the process.</summary>
public sealed class InMemoryRunEffectLedger : StudioLedger
{
    private readonly ConcurrentDictionary<(WorkspaceId, RunId, string), EffectState> _effects = new();

    /// <inheritdoc />
    public ValueTask<bool> BeginAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct) =>
        ValueTask.FromResult(_effects.TryAdd((workspace, run, key), EffectState.Begun));

    /// <inheritdoc />
    public ValueTask CompleteAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct)
    {
        _effects[(workspace, run, key)] = EffectState.Completed;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<EffectState?> FindAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct) =>
        ValueTask.FromResult(_effects.TryGetValue((workspace, run, key), out var state) ? state : (EffectState?)null);
}

/// <summary>The files of runs (a large value of the state, a generated document) in memory, by workspace and key (T7.5): they do not outlive the
/// process. For tests, and for a runtime composed without Studio's database; with it (<c>UsePostgreSqlArtefacts</c>) the files are kept by
/// <see cref="PostgreSqlRunBlobStore"/>.</summary>
public sealed class InMemoryRunBlobStore : IRunBlobStore
{
    private readonly ConcurrentDictionary<(WorkspaceId, string), (byte[] Content, string MediaType)> _blobs = new();

    /// <summary>How many files it holds.</summary>
    public int Count => _blobs.Count;

    /// <inheritdoc />
    public ValueTask PutAsync(WorkspaceId workspace, string key, ReadOnlyMemory<byte> content, string mediaType, CancellationToken cancellationToken)
    {
        _blobs[(workspace, key)] = (content.ToArray(), mediaType);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<byte[]?> ReadAsync(WorkspaceId workspace, string key, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_blobs.TryGetValue((workspace, key), out var blob) ? blob.Content : null);
}
