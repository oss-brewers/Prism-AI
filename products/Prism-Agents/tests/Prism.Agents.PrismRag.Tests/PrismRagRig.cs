using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Definition;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Hosting;
using Prism.Gateway.Testing;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>A secret provider of the test's: the tenants' Prism-RAG keys, by tenant.</summary>
internal sealed class RagSecrets : ISecretProvider
{
    private readonly ConcurrentDictionary<(string? Tenant, string Name), string> _values = new();

    public void Set(string? tenant, string name, string value) => _values[(tenant, name)] = value;

    public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken cancellationToken) =>
        _values.TryGetValue((tenant, reference.Name), out var value)
            ? ValueTask.FromResult(new SecretValue(value, "1"))
            : throw new KeyNotFoundException($"No secret '{reference.Name}' for '{tenant}'.");
}

/// <summary>A user-token provider of the test's, which records who asked.</summary>
internal sealed class RagTokens : IUserTokenProvider
{
    public ConcurrentDictionary<string, string> ByUser { get; } = new(StringComparer.Ordinal);

    public ConcurrentQueue<(TenantId Tenant, string User, string Audience)> Asked { get; } = new();

    public ValueTask<string?> GetTokenAsync(TenantId tenant, RunPrincipal user, string audience, CancellationToken ct)
    {
        Asked.Enqueue((tenant, user.Id.Value, audience));
        return ValueTask.FromResult(ByUser.TryGetValue(user.Id.Value, out var token) ? token : null);
    }
}

/// <summary>How a test's host differs: a token provider, more services, the real outbound guard in place of the fake, the engine's settings.</summary>
internal sealed record RigOptions(RagTokens? Tokens = null, Action<IServiceCollection>? Services = null, bool RealGuard = false, Action<PrismAgentsOptions>? Options = null);

/// <summary>What the Prism-RAG tests share: a host with the connection, the fake behind the outbound guard, the tenant's settings, and runs as a
/// user with a token.</summary>
internal static class PrismRagRig
{
    public const string Tenant = "acme";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static readonly Uri Endpoint = new("https://rag.acme.example");

    /// <summary>The tenant's settings: connected to the fake, with its key as the service identity.</summary>
    public static PrismRagSettings Connected(bool allowServiceIdentity = false, IReadOnlyList<string>? datasets = null) => new()
    {
        Endpoint = Endpoint,
        Workspace = "ws-acme",
        Credential = "prism-rag-key",
        AllowServiceIdentity = allowServiceIdentity,
        Datasets = datasets,
    };

    /// <summary>A host whose agent <c>support</c> is configured by <paramref name="agent"/> and answers from the scripted model <c>helper</c>.</summary>
    public static Task<AgentTestHost> HostAsync(FakePrismRag fake, Action<AgentBuilder> agent, PrismRagSettings? settings, params ScriptedResponse[] script) =>
        HostAsync(fake, agent, settings, new RigOptions(), script);

    public static async Task<AgentTestHost> HostAsync(FakePrismRag fake, Action<AgentBuilder> agent, PrismRagSettings? settings, RigOptions options, params ScriptedResponse[] script)
    {
        var secrets = new RagSecrets();
        secrets.Set(Tenant, "prism-rag-key", "tenant-key-acme");
        secrets.Set("globex", "prism-rag-key", "tenant-key-globex");
        var builder = AgentTestHost.Create()
            .WithTenant(Tenant)
            .WithModel("helper", script)
            .WithServices(s =>
            {
                if (!options.RealGuard)
                {
                    s.AddSingleton<IGuardedHttpClientFactory>(fake);
                }

                s.AddSingleton<ISecretProvider>(secrets);
                if (options.Tokens is not null)
                {
                    s.AddSingleton<IUserTokenProvider>(options.Tokens);
                }

                options.Services?.Invoke(s);
            })
            .WithComposition(b => b.AddPrismRag(configure: o => o.MaxRetries = 0))
            .WithAgent("support", a => agent(a.WithInstructions("You answer from the company's documents.").UseModel("scripted/helper")));
        if (options.Options is { } configure)
        {
            builder = builder.WithOptions(configure);
        }

        var host = await builder.BuildAsync(Ct);
        if (settings is not null)
        {
            await SetAsync(host, settings);
        }

        return host;
    }

    /// <summary>Writes the tenant's Prism-RAG settings.</summary>
    public static async Task SetAsync(AgentTestHost host, PrismRagSettings settings, string tenant = Tenant)
    {
        var store = host.Services.GetRequiredService<ITenantStore>();
        if (await store.GetAsync(new TenantId(tenant), Ct) is null)
        {
            await store.CreateAsync(new TenantId(tenant), new NewTenant { DisplayName = tenant, CreatedAt = host.Time.GetUtcNow() }, Ct);
        }

        var current = await store.ReadSettingsAsync(new TenantId(tenant), null, Ct);
        await store.WriteSettingsAsync(new TenantId(tenant), (current?.Settings ?? new TenantSettings()) with { PrismRag = settings }, current?.Version ?? 0, "test", Ct);
    }

    /// <summary>A request of the user <c>ann</c>, with her Prism-RAG token unless told otherwise.</summary>
    public static RunRequest AsAnn(string input, string? token = "user-token-ann") => new()
    {
        Agent = "support",
        Input = [new ChatMessage(ChatRole.User, input)],
        User = new RunPrincipal(new UserId("ann")),
        UserTokens = token is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [PrismRagConnection.Audience] = token },
    };

    /// <summary>A request with no user and no token.</summary>
    public static RunRequest Anonymous(string input) => new() { Agent = "support", Input = [new ChatMessage(ChatRole.User, input)] };

    /// <summary>Retrieval of the policies and the contracts.</summary>
    public static PrismRagRetrievalOptions Policies(PrismRagRetrievalOptions o) => o with { Datasets = ["policies", "contracts"], TopN = 8 };

    /// <summary>What the model read as the result of a tool call, in the last request that holds it.</summary>
    public static string ToolResult(AgentTestHost host, string callId) =>
        host.Model("helper").Requests.SelectMany(r => r.Messages).SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last(c => c.CallId == callId).Result?.ToString() ?? string.Empty;

    /// <summary>The text of the context block the model was sent, from the first request; null when there was none.</summary>
    public static string? KnowledgeBlock(AgentTestHost host) =>
        host.Model("helper").Requests[0].Messages.Select(m => m.Text).FirstOrDefault(t => t.StartsWith("<context source=\"prism-rag\">", StringComparison.Ordinal));
}
