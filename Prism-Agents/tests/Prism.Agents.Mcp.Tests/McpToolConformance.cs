using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Security;
using Prism.Agents.Tools;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7: <c>TCK-TOOL</c> on <see cref="McpToolProvider"/> against the in-process MCP server (plan 03, exit criterion 3 for MCP). The
/// guarded factory of the fixture marks each client it makes, so that the server can tell that every request it received came through the
/// guard. The tools that answer slowly, return the credential, ask for sampling or echo the request's metadata are left out of the valid
/// calls; <c>fail</c> and <c>refuse</c> are the wrong ones.</summary>
public sealed class McpToolFixture : ToolProviderFixture, IAsyncLifetime
{
    private McpRig? _rig;
    private McpToolProvider? _provider;

    public override IToolProvider Provider => _provider ?? throw new InvalidOperationException("Not started.");

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new("test__echo", new Dictionary<string, object?> { ["text"] = "hello" }),
        new("test__add", new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 }),
        new("test__count", new Dictionary<string, object?>()),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } =
    [
        new("test__fail", new Dictionary<string, object?>()),
        new("test__refuse", new Dictionary<string, object?>()),
        new("test__add", new Dictionary<string, object?> { ["a"] = "one" }),
    ];

    public override IReadOnlyList<string> Credentials => [.. Rig.Secrets.Values];

    public override IServiceProvider Services => Rig.Services;

    public override bool CallsOut => true;

    public override IReadOnlyList<ToolKitRequest> Requests => [.. Rig.Server.Requests.Select(r => new ToolKitRequest(r.Uri, r.Marked))];

    private McpRig Rig => _rig ?? throw new InvalidOperationException("Not started.");

    public async ValueTask InitializeAsync()
    {
        _rig = await McpRig.StartAsync(markGuard: true);
        _rig.Secrets.Set("tck-tool", "mcp-token", "Bearer tck-token-0b7e");
        _provider = await McpToolProvider.CreateAsync(_rig.Registration() with { AllowedTools = ["echo", "add", "count", "fail", "refuse"] }, _rig.Pool, Tenancy.TenantId.Default,
            TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_rig is not null)
        {
            await _rig.DisposeAsync();
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class McpToolConformance(McpToolFixture fixture) : ToolProviderConformanceTests<McpToolFixture>(fixture), IClassFixture<McpToolFixture>;

/// <summary>A guarded factory that marks each client it makes with <see cref="McpTestServer.GuardMarker"/>, so that the test server can tell a
/// request made through the guard.</summary>
internal sealed class MarkingGuardFactory(IGuardedHttpClientFactory inner) : IGuardedHttpClientFactory
{
    public OutboundHttpOptions Options => inner.Options;

    public HttpClient CreateClient(string purpose)
    {
        var client = inner.CreateClient(purpose);
        client.DefaultRequestHeaders.Add(McpTestServer.GuardMarker, purpose);
        return client;
    }

    public static void Decorate(IServiceCollection services)
    {
        var original = services.Last(d => d.ServiceType == typeof(IGuardedHttpClientFactory));
        services.Remove(original);
        services.AddSingleton<IGuardedHttpClientFactory>(sp => new MarkingGuardFactory((IGuardedHttpClientFactory)(original.ImplementationInstance
            ?? original.ImplementationFactory?.Invoke(sp)
            ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))));
    }
}
