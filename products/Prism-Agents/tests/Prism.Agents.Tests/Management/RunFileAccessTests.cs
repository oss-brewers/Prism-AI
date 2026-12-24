using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.Tests.Management;

/// <summary>WP-8.4: <c>IRunControl.OpenFileAsync</c> (design 04, section 11; ART-4) and <c>IPermissionGate</c> (design 09, section 6). The file store
/// isolates tenants, not users, so a file is opened only for a caller with <c>runs.read_content</c> on its run, and a file of another run is not
/// that run's; the gate an adapter calls is the library's own, refusals audited.</summary>
[Trait("Category", "Component")]
public sealed class RunFileAccessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_of_the_run_opens_with_the_content_permission_and_its_checksum_is_verified_as_it_is_read()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var run = await host.CreateRunAsync(TenantId.Default.Value);
        var stored = await WriteAsync(host, run.Id, "report.txt", "the report");

        await using var file = await host.Control().OpenFileAsync(Callers.With(Permissions.RunsReadContent), run.Id, stored.Id, Ct);

        file.Should().NotBeNull();
        file!.Record.Should().BeEquivalentTo(stored);
        using var reader = new StreamReader(file.Content, Encoding.UTF8);
        (await reader.ReadToEndAsync(Ct)).Should().Be("the report");
    }

    [Fact]
    public async Task A_file_of_another_run_or_none_is_not_the_runs()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var run = await host.CreateRunAsync(TenantId.Default.Value);
        var other = await host.CreateRunAsync(TenantId.Default.Value);
        var theirs = await WriteAsync(host, other.Id, "other.txt", "not yours");
        var caller = Callers.With(Permissions.RunsReadContent);

        (await host.Control().OpenFileAsync(caller, run.Id, theirs.Id, Ct)).Should().BeNull("the file belongs to another run of the tenant");
        (await host.Control().OpenFileAsync(caller, run.Id, FileId.New(host.Time), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Opening_a_file_needs_the_content_permission_and_a_run_of_the_callers_tenant()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var run = await host.CreateRunAsync(TenantId.Default.Value);
        var foreign = await host.CreateRunAsync(Callers.OtherTenant);
        var stored = await WriteAsync(host, run.Id, "report.txt", "the report");

        var reader = async () => await host.Control().OpenFileAsync(Callers.With(Permissions.RunsRead), run.Id, stored.Id, Ct);
        var other = async () => await host.Control().OpenFileAsync(Callers.Operator, foreign.Id, stored.Id, Ct);

        (await reader.Should().ThrowAsync<PermissionDeniedException>()).Which.Permission.Should().Be(Permissions.RunsReadContent);
        (await other.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
    }

    [Fact]
    public async Task The_gate_an_adapter_calls_asks_the_hosts_authorizer_and_audits_a_refusal()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var gate = host.Services.GetRequiredService<IPermissionGate>();

        (await gate.IsGrantedAsync(Callers.With(Permissions.RunsStart), TenantId.Default, Permissions.RunsStart, null, Ct)).Should().BeTrue();
        await gate.DemandAsync(Callers.With(Permissions.RunsStart), TenantId.Default, Permissions.RunsStart, null, Ct);
        var refused = async () => await gate.DemandAsync(Callers.With(Permissions.RunsRead), TenantId.Default, Permissions.RunsStart, null, Ct);

        (await refused.Should().ThrowAsync<PermissionDeniedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        (await host.AuditAsync()).Should().Contain(r => r.Action == "authorization.refused" && r.Details["permission"] == Permissions.RunsStart);
    }

    private static async Task<FileRecord> WriteAsync(AgentTestHost host, RunId run, string name, string text) =>
        await host.Services.GetRequiredService<IFileStore>().WriteAsync(TenantId.Default, new NewFile
        {
            Name = name,
            MediaType = "text/plain",
            Run = run,
            CreatedAt = host.Time.GetUtcNow(),
        }, new MemoryStream(Encoding.UTF8.GetBytes(text)), Ct);
}
