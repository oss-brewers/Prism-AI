using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-8.5, <c>CliTests</c>: <c>tenants create</c>, <c>suspend</c>, <c>resume</c>, <c>delete</c> and <c>export</c> call WP-3.10's
/// operations on <see cref="ITenantAdministration"/> for the operator named, who is the caller the host's authoriser decides on and the audit
/// trail names.</summary>
[Trait("Category", "Component")]
public sealed class CliTenantsTests
{
    private readonly ITenantAdministration _admin = Substitute.For<ITenantAdministration>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_tenant_operation_is_called_for_the_operator_and_reported_as_text_and_JSON()
    {
        var acme = new TenantId("acme");
        _admin.CreateAsync(default!, default, default!, default).ReturnsForAnyArgs(new TenantRecord
        {
            Id = acme,
            Status = TenantStatus.Active,
            CreatedAt = _time.GetUtcNow(),
        });
        _admin.RequestDeletionAsync(default!, default, default).ReturnsForAnyArgs(new OperationId("op-delete"));
        _admin.ExportAsync(default!, default, default!, default).ReturnsForAnyArgs(call =>
        {
            call.Arg<Stream>().Write("{\"tenant\":\"acme\"}"u8);
            return new OperationId("op-export");
        });

        var create = await RunAsync("tenants", "create", "--tenant", "acme", "--display-name", "Acme", "--operator", "ana", "--host", "h.dll");
        var suspend = await RunAsync("tenants", "suspend", "--tenant", "acme", "--reason", "Unpaid.", "--operator", "ana", "--host", "h.dll", "--json");
        var resume = await RunAsync("tenants", "resume", "--tenant", "acme", "--operator", "ana", "--host", "h.dll");
        var delete = await RunAsync("tenants", "delete", "--tenant", "acme", "--operator", "ana", "--host", "h.dll", "--json");
        var withdraw = await RunAsync("tenants", "delete", "--tenant", "acme", "--withdraw", "--operator", "ana", "--host", "h.dll");
        var export = await RunAsync("tenants", "export", "--tenant", "acme", "--output", "-", "--operator", "ana", "--host", "h.dll");
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-tenant-{Guid.NewGuid():N}.json");
        var toFile = await RunAsync("tenants", "export", "--tenant", "acme", "--output", path, "--operator", "ana", "--host", "h.dll", "--json");

        new[] { create, suspend, resume, delete, withdraw, export, toFile }.Select(r => r.Code).Should().AllBeEquivalentTo(PrismAgentsCli.Success);
        create.Out.Should().Contain("The tenant 'acme' exists; its status is Active.");
        await _admin.Received(1).CreateAsync(Arg.Is<ClaimsPrincipal>(c => c.FindFirst("sub")!.Value == "ana"), acme,
            Arg.Is<NewTenant>(n => n.DisplayName == "Acme" && n.CreatedAt == _time.GetUtcNow()), Arg.Any<CancellationToken>());
        await _admin.Received(1).SuspendAsync(Arg.Is<ClaimsPrincipal>(c => c.FindFirst(ClaimTypes.NameIdentifier)!.Value == "ana"), acme, "Unpaid.", Arg.Any<CancellationToken>());
        ((string?)JsonNode.Parse(suspend.Out)!["operator"], (string?)JsonNode.Parse(suspend.Out)!["tenant"]).Should().Be(("ana", "acme"));
        await _admin.Received(1).ResumeAsync(Arg.Any<ClaimsPrincipal>(), acme, Arg.Any<CancellationToken>());
        ((string?)JsonNode.Parse(delete.Out)!["operation"]).Should().Be("op-delete");
        await _admin.Received(1).WithdrawDeletionAsync(Arg.Any<ClaimsPrincipal>(), acme, Arg.Any<CancellationToken>());
        withdraw.Out.Should().Contain("withdrawn");
        export.Out.Should().StartWith("{\"tenant\":\"acme\"}").And.Contain("op-export");
        (await File.ReadAllTextAsync(path, Ct)).Should().Be("{\"tenant\":\"acme\"}");
        File.Delete(path);
        ((string?)JsonNode.Parse(toFile.Out)!["operation"]).Should().Be("op-export");
    }

    [Fact]
    public async Task A_tenant_operation_needs_an_operator_and_the_stores_and_a_refusal_fails_it()
    {
        _admin.SuspendAsync(default!, default, default!, default).ReturnsForAnyArgs(ValueTask.FromException(new PermissionDeniedException("tenants.manage")));

        var (Code, Out, Err) = await RunAsync("tenants", "resume", "--tenant", "acme", "--host", "h.dll");
        var noStores = await RunAsync("tenants", "resume", "--tenant", "acme", "--operator", "ana", "--no-environment-variables");
        var noReason = await RunAsync("tenants", "suspend", "--tenant", "acme", "--operator", "ana", "--host", "h.dll");
        var refused = await RunAsync("tenants", "suspend", "--tenant", "acme", "--reason", "x", "--operator", "bob", "--host", "h.dll");

        (Code, noStores.Code, noReason.Code).Should().Be((PrismAgentsCli.InvalidUsage, PrismAgentsCli.InvalidUsage, PrismAgentsCli.InvalidUsage));
        Err.Should().Contain("--operator");
        noStores.Err.Should().Contain("acts on the stores");
        refused.Code.Should().Be(PrismAgentsCli.Failure);
    }

    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var composition = new TestComposition(b => b.Services.AddSingleton(_admin));
        var host = new CliHost(output, error, new Dictionary<string, string?>(), _time, Substitute.For<ICliDatabase>()) { Loader = new Loader(composition) };
        var code = await host.RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class Loader(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }
}
