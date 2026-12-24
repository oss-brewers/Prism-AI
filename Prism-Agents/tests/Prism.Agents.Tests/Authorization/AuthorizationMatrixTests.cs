using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Management;

namespace Prism.Agents.Tests.Authorization;

/// <summary>WP-3.6, <c>AuthorizationMatrixTests</c> (design 09, section 6; SEC-10, TEN-14): the matrix is a committed table
/// (<c>records/wp-3.6-authorization-matrix.md</c>) that the test reads. Every public operation of the services a caller can reach has a row, and
/// every row an operation; each operation is allowed with its permission alone and refused without it, with <c>auth.forbidden</c>, an
/// <c>authorization.refused</c> record, and an error that names nothing of the resource; and with no authorizer configured, nothing is allowed.</summary>
[Trait("Category", "Component")]
public sealed partial class AuthorizationMatrixTests
{
    private static readonly Type[] Services = [typeof(IRunReader), typeof(IRunControl), typeof(ITenantAdministration), typeof(IAuditReader)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Operations()
    {
        var data = new TheoryData<string>();
        foreach (var row in Matrix())
        {
            data.Add(row.Operation);
        }

        return data;
    }

    [Fact]
    public void Every_public_operation_has_a_row_and_every_row_an_operation()
    {
        var rows = Matrix().Select(r => r.Operation).ToList();
        var members = Services.SelectMany(s => s.GetMethods().Where(m => !m.IsSpecialName).Select(m => $"{s.Name}.{m.Name}")).ToList();

        rows.Should().OnlyHaveUniqueItems();
        members.Should().OnlyHaveUniqueItems("an operation is named by its service and member");
        members.Except(rows).Should().BeEmpty("every public operation of a service a caller reaches has a row of the committed matrix");
        rows.Except(members).Should().BeEmpty("every row names an operation that exists");
        Matrix().Select(r => r.Permission).Should().OnlyContain(p => typeof(Permissions).GetFields().Any(f => (string?)f.GetRawConstantValue() == p), "a row names a permission of the catalogue");
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task An_operation_is_allowed_with_its_permission_alone(string operation)
    {
        var row = Matrix().Single(r => r.Operation == operation);
        var authorizer = new MatrixAuthorizer(granted: (row.Permission, row.ScopeTenant));
        await using var rig = await MatrixRig.CreateAsync(authorizer);

        var thrown = await rig.InvokeAsync(row.Operation);

        (thrown as PermissionDeniedException).Should().BeNull($"{operation} is allowed with {row.Permission} alone");
        authorizer.Asked.Should().Contain(a => a.Permission == row.Permission && a.Tenant == row.ScopeTenant && a.ResourceKind == row.Resource,
            $"{operation} asks for {row.Permission} in the {row.Scope} scope, on {row.Resource ?? "the tenant"}");
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task An_operation_is_refused_without_its_permission_and_the_refusal_reveals_nothing_of_the_resource(string operation)
    {
        var row = Matrix().Single(r => r.Operation == operation);
        var authorizer = new MatrixAuthorizer(allBut: row.Permission);
        await using var rig = await MatrixRig.CreateAsync(authorizer);

        var thrown = await rig.InvokeAsync(row.Operation);

        var refusal = thrown.Should().BeOfType<PermissionDeniedException>($"{operation} needs {row.Permission}").Which;
        refusal.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        refusal.Message.Should().Contain(row.Permission).And.NotContain(rig.Run.Value).And.NotContain(rig.Session.Value).And.NotContain(rig.User.Value);
        var records = await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(row.ScopeTenant, AuditRange.All, Ct).ToListAsync(Ct);
        records.Should().Contain(r => r.Action == AuditActions.AuthorizationRefused && r.Details["permission"] == row.Permission && r.Outcome == AuditOutcomes.Denied);
    }

    [Fact]
    public async Task With_no_authorizer_configured_nothing_is_allowed()
    {
        await using var rig = await MatrixRig.CreateAsync(authorizer: null);

        foreach (var row in Matrix())
        {
            (await rig.InvokeAsync(row.Operation)).Should().BeOfType<PermissionDeniedException>($"{row.Operation} is refused when the host registered no authorizer");
        }
    }

    [Fact]
    public async Task A_run_of_another_tenant_is_not_found_before_the_permission_is_asked()
    {
        var authorizer = new MatrixAuthorizer(allBut: "none");
        await using var rig = await MatrixRig.CreateAsync(authorizer);
        var foreign = await rig.Host.CreateRunAsync(Callers.OtherTenant);

        var read = await rig.Host.Reader().GetAsync(rig.Caller, foreign.Id, Ct);
        var cancel = async () => await rig.Host.Control().CancelAsync(rig.Caller, foreign.Id, null, Ct);
        var delete = async () => await rig.Host.Services.GetRequiredService<ITenantAdministration>().DeleteRunAsync(rig.Caller, TenantId.Default, foreign.Id, Ct);

        read.Should().BeNull();
        (await cancel.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
        (await delete.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
        authorizer.Asked.Should().NotContain(a => a.ResourceKind == "run", "no permission is asked about a run the caller's tenant does not have");
    }

    /// <summary>The rows of the committed matrix.</summary>
    internal static IReadOnlyList<MatrixRow> Matrix()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "Prism-Agents", "implementation", "records", "wp-3.6-authorization-matrix.md")).ReplaceLineEndings("\n");
        return [.. Row().Matches(text).Select(m => new MatrixRow(m.Groups["op"].Value, m.Groups["perm"].Value, m.Groups["scope"].Value,
            m.Groups["res"].Value == "—" ? null : m.Groups["res"].Value))];
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository's design folder was not found above the test's directory.");
    }

    [GeneratedRegex(@"^\| `(?<op>I\w+\.\w+)` \| `(?<perm>[a-z_]+\.[a-z_]+)` \| (?<scope>tenant|system) \| (?<res>\w+|—) \|$", RegexOptions.Multiline)]
    private static partial Regex Row();
}

internal sealed record MatrixRow(string Operation, string Permission, string Scope, string? Resource)
{
    public TenantId ScopeTenant => Scope == "system" ? TenantId.System : TenantId.Default;
}

/// <summary>Grants one permission in one scope, or every permission but one; records each question.</summary>
internal sealed class MatrixAuthorizer((string Permission, TenantId Tenant)? granted = null, string? allBut = null) : IPermissionAuthorizer
{
    public List<(string Permission, TenantId Tenant, string? ResourceKind)> Asked { get; } = [];

    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        lock (Asked)
        {
            Asked.Add((permission, tenant, resource?.Kind));
        }

        return ValueTask.FromResult(granted is { } one ? one.Permission == permission && one.Tenant == tenant : permission != allBut);
    }
}

/// <summary>A host with a run of the caller's tenant, and a way to call any operation of the matrix with arguments of the right type.</summary>
internal sealed class MatrixRig : IAsyncDisposable
{
    private MatrixRig(AgentTestHost host, RunRecord run)
    {
        Host = host;
        Run = run.Id;
        Session = run.Session;
    }

    public AgentTestHost Host { get; }

    public RunId Run { get; }

    public SessionId Session { get; }

    public UserId User { get; } = new("user:bea");

    public ClaimsPrincipal Caller { get; } = Callers.Of(TenantId.Default.Value);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<MatrixRig> CreateAsync(IPermissionAuthorizer? authorizer)
    {
        var host = await AgentTestHost.Create().WithServices(s =>
        {
            if (authorizer is not null)
            {
                s.AddSingleton(authorizer);
            }

            s.Replace(ServiceDescriptor.Singleton(TenantResolvers.From(c => c.Caller?.FindFirst("tenant")?.Value is { } t ? new TenantId(t) : TenantId.Default)));
        }).BuildAsync(Ct);
        await host.Services.GetRequiredService<ITenantStore>().CreateAsync(TenantId.Default, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        return new MatrixRig(host, await host.CreateRunAsync(TenantId.Default.Value));
    }

    /// <summary>Calls the operation and returns what it threw, or null.</summary>
    public async Task<Exception?> InvokeAsync(string operation)
    {
        var (serviceName, memberName) = (operation[..operation.IndexOf('.')], operation[(operation.IndexOf('.') + 1)..]);
        var contract = new[] { typeof(IRunReader), typeof(IRunControl), typeof(ITenantAdministration), typeof(IAuditReader) }.Single(t => t.Name == serviceName);
        var service = Host.Services.GetRequiredService(contract);
        var method = contract.GetMethod(memberName)!;
        try
        {
            var result = method.Invoke(service, [.. method.GetParameters().Select(Argument)]);
            await AwaitAsync(result);
            return null;
        }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            return inner;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();

    private static async Task AwaitAsync(object? result)
    {
        switch (result)
        {
            case null:
                return;
            case ValueTask task:
                await task;
                return;
        }

        var type = result.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            await (Task)type.GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(result, null)!;
            return;
        }

        var enumerable = type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            ?? throw new InvalidOperationException($"The operation returned a {type.Name}, which the matrix cannot await.");
        var enumerator = enumerable.GetMethod(nameof(IAsyncEnumerable<int>.GetAsyncEnumerator))!.Invoke(result, [Ct])!;
        var move = typeof(IAsyncEnumerator<>).MakeGenericType(enumerable.GetGenericArguments()).GetMethod(nameof(IAsyncEnumerator<int>.MoveNextAsync))!;
        try
        {
            while (await (ValueTask<bool>)move.Invoke(enumerator, null)!)
            {
            }
        }
        finally
        {
            await ((IAsyncDisposable)enumerator).DisposeAsync();
        }
    }

    private object? Argument(ParameterInfo parameter) => parameter.ParameterType switch
    {
        var t when t == typeof(ClaimsPrincipal) => Caller,
        var t when t == typeof(TenantId) => TenantId.Default,
        var t when t == typeof(RunId) => Run,
        var t when t == typeof(SessionId) => Session,
        var t when t == typeof(UserId) => User,
        var t when t == typeof(string) => parameter.Name == "requestId" ? "request-1" : "maintenance",
        var t when t == typeof(JsonElement) => JsonElement.Parse("{}"),
        var t when t == typeof(ApprovalOutcome) => ApprovalOutcome.Approve("user:ana"),
        var t when t == typeof(Stream) => new MemoryStream(),
        var t when t == typeof(TenantSettings) => new TenantSettings(),
        var t when t == typeof(Prism.Agents.Approvals.TenantApprovalPolicy) => new Prism.Agents.Approvals.TenantApprovalPolicy(),
        var t when t == typeof(int) => 0,
        var t when t == typeof(int?) => null,
        var t when t == typeof(long) => 0L,
        var t when t == typeof(bool) => false,
        var t when t == typeof(NewTenant) => new NewTenant { CreatedAt = Host.Time.GetUtcNow() },
        var t when t == typeof(IReadOnlyList<QuotaLimit>) => new List<QuotaLimit> { new(QuotaKind.ConcurrentRuns, 5) },
        var t when t == typeof(AuditRange) => AuditRange.All,
        var t when t == typeof(RunQuery) => new RunQuery(),
        var t when t == typeof(ManagementRunQuery) => new ManagementRunQuery(),
        var t when t == typeof(TenantQuery) => new TenantQuery(),
        var t when t == typeof(OperationId) => OperationId.New(Host.Time),
        var t when t == typeof(FileId) => FileId.New(Host.Time),
        var t when t == typeof(CancellationToken) => Ct,
        var t => throw new InvalidOperationException($"The matrix has no argument of the type {t.Name} ({parameter.Name}); add one."),
    };
}
