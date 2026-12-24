using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Lifecycle;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Authorization;
using Prism.Agents.Tests.Management;

namespace Prism.Agents.Tests.Tenants;

/// <summary>What the tests of a tenant's life share (WP-3.10): a host whose callers carry their tenant as a claim, an authorizer that grants every
/// permission unless the test gives its own, and runs, sessions and files written straight to the stores, as finished runs would leave them.</summary>
internal sealed class LifecycleRig : IAsyncDisposable
{
    private LifecycleRig(AgentTestHost host) => Host = host;

    public AgentTestHost Host { get; }

    public ITenantAdministration Admin => Host.Services.GetRequiredService<ITenantAdministration>();

    public ITenantDataStore Data => Host.Services.GetRequiredService<ITenantDataStore>();

    public IRunStore Runs => Host.Services.GetRequiredService<IRunStore>();

    public ISessionStore Sessions => Host.Services.GetRequiredService<ISessionStore>();

    public IFileStore Files => Host.Services.GetRequiredService<IFileStore>();

    public IAuditStore Audit => Host.Services.GetRequiredService<IAuditStore>();

    public ITenantStore Tenants => Host.Services.GetRequiredService<ITenantStore>();

    public RetentionService Retention => RetentionService.Create(Host.Services);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<LifecycleRig> CreateAsync(Action<AgentTestHost.Builder>? configure = null, IPermissionAuthorizer? authorizer = null)
    {
        var builder = AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("Your order shipped."))
            .WithAgent("support", a => a.WithVersion("1").WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .WithServices(s =>
            {
                s.AddSingleton(authorizer ?? GrantAllAuthorizer.Instance);
                s.Replace(ServiceDescriptor.Singleton(TenantResolvers.From(c => c.Caller?.FindFirst("tenant")?.Value is { } t ? new TenantId(t) : TenantId.Default)));
            });
        configure?.Invoke(builder);
        return new LifecycleRig(await builder.BuildAsync(Ct));
    }

    public static ClaimsPrincipal Caller(TenantId tenant) => Callers.Of(tenant.Value);

    public async Task<TenantId> TenantAsync(string name)
    {
        var tenant = new TenantId(name);
        await Tenants.CreateAsync(tenant, new NewTenant { DisplayName = name, CreatedAt = Host.Time.GetUtcNow() }, Ct);
        return tenant;
    }

    /// <summary>A run in a session of its own unless one is given, with an input that names the text, ended now unless told otherwise.</summary>
    public async Task<RunRecord> RunAsync(TenantId tenant, string text, SessionId? session = null, UserId? user = null, bool ended = true, DateTimeOffset? sessionExpires = null,
        RunRecord? parent = null)
    {
        var id = RunId.New(Host.Time);
        var at = Host.Time.GetUtcNow();
        var admission = await Runs.CreateAsync(tenant, new NewRun
        {
            Id = id,
            RootRun = parent?.RootRun,
            ParentRun = parent?.Id,
            Depth = parent is null ? 0 : parent.Depth + 1,
            Session = session ?? SessionId.New(Host.Time),
            SessionDefaults = new NewSession { User = user, EntryAgent = "support", CreatedAt = at, ExpiresAt = sessionExpires },
            User = user,
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            Input = [NewMessage.From(new ChatMessage(ChatRole.User, text), at, id)],
            CreatedAt = at,
        }, Ct);
        var run = admission.Run!;
        if (ended)
        {
            await Runs.ProjectAsync(tenant, id, new RunProjection
            {
                Status = RunStatus.Completed,
                Sequence = 1,
                At = at,
                End = new RunEnd { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = $"answer to {text}" },
            }, Ct);
        }

        return (await Runs.GetAsync(tenant, id, Ct))!;
    }

    public async Task<FileRecord> FileAsync(TenantId tenant, RunId? run = null, SessionId? session = null, string content = "file content", DateTimeOffset? expires = null) =>
        await Files.WriteAsync(tenant, new NewFile { Name = "note.txt", MediaType = "text/plain", Run = run, Session = session, CreatedAt = Host.Time.GetUtcNow(), ExpiresAt = expires },
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), Ct);

    public async Task<List<AuditRecord>> AuditOfAsync(TenantId tenant) => await Audit.ReadAsync(tenant, AuditRange.All, Ct).ToListAsync(Ct);

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();
}
