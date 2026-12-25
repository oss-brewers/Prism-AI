using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Studio.Host;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

[assembly: AssemblyFixture(typeof(Prism.Studio.Contract.Tests.InProcessBinding))]

namespace Prism.Studio.Contract.Tests;

/// <summary>The in-process bindings over the real components: one Studio host of the runtime role on a migrated PostgreSQL database, shared by
/// the contract tier, with a scripted model behind the gateway and the contract's agent registered in code.</summary>
public sealed class InProcessBinding : IPlaneBinding, IAsyncLifetime
{
    private readonly PostgreSqlFixture _postgres = new();
    private WebApplication? _host;

    public IModelPlane Models => Service<IModelPlane>();

    public IAgentPlane Agents => Service<IAgentPlane>();

    public IRunPlane Runs => Service<IRunPlane>();

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("The binding has not started.");

    private T Service<T>()
        where T : notnull => Services.GetRequiredService<T>();

    public async ValueTask InitializeAsync()
    {
        // The contract tier is the only one that needs this host: a unit run of the assembly does not start Docker.
        if (!ContractTier.Selected)
        {
            return;
        }

        await _postgres.InitializeAsync();
        var (_, app) = await _postgres.CreateMigratedDatabaseAsync();
        var provider = new ScriptedModelProvider();
        provider.AddChatModel("chat");
        provider.SetChatClient("chat", new ToolThenAnswer());

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Prism:Studio:Host:Roles"] = "runtime";
        builder.Configuration["Prism:Studio:Stores:PostgreSql:ConnectionString"] = app;
        builder.Configuration["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "true";
        builder.Configuration["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true";
        builder.AddPrismStudioHost();
        new PrismGatewayBuilder(builder.Services).AddModelProvider(provider).AddDefaultConnection(new DefaultConnectionRegistration("scripted", provider.Id));
        builder.Services.AddSingleton<IAgentDefinitionSource>(new OneAgent(new AgentBuilder(Contract.Agent)
            .WithVersion(Contract.AgentVersion)
            .WithInstructions("Delete what the user names.")
            .UseModel("scripted/chat")
            .AddTool(AIFunctionFactory.Create((string name) => "deleted " + name, "delete_thing"), ToolRisk.Destructive)
            .RequireApproval(rule => rule.ForTool("delete_thing").AssignTo("group:" + Contract.ApproverGroup))
            .Build()));
        _host = builder.Build();
        _host.MapPrismStudioHost();
        await _host.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    private sealed class OneAgent(AgentDefinition definition) : IAgentDefinitionSource
    {
        public ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult(name == definition.Name && (version is null || version == definition.Version) ? definition : null);
    }

    /// <summary>A model that calls the tool first and answers once the tool's result is in the conversation, for any number of runs.</summary>
    private sealed class ToolThenAnswer : IChatClient
    {
        private static ChatResponse Respond(IEnumerable<ChatMessage> messages) =>
            messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any()
                ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "Deleted.")) { FinishReason = ChatFinishReason.Stop }
                : new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("call-" + Guid.NewGuid().ToString("N")[..8], "delete_thing", new Dictionary<string, object?> { ["name"] = "report" })]))
                {
                    FinishReason = ChatFinishReason.ToolCalls,
                };

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Respond(messages));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (var update in Respond(messages).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>Whether this run is of the contract tier: the build's targets name it with <c>--filter-trait Category=Contract</c>, which the
/// fixture cannot see, so the target also sets <c>PRISM_STUDIO_TIER</c>; a run of the whole assembly without a filter starts the host too.</summary>
public static class ContractTier
{
    public static bool Selected => Environment.GetEnvironmentVariable("PRISM_STUDIO_TIER") is null or "contract";
}
