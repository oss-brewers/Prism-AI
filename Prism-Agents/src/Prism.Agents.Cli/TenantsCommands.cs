using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents tenants create</c>, <c>suspend</c>, <c>resume</c>, <c>delete</c> and <c>export</c> (TEN-*, design 09, section 5;
/// design 11, section 10; WP-8.5): a tenant's life from a terminal. Each command calls WP-3.10's operation on <see cref="ITenantAdministration"/>
/// in a container composed as the host composes its own, for the operator named by <c>--operator</c>: the host's authoriser decides whether the
/// operator may, and the operation audits it with the operator's identity, as for any caller.</summary>
internal static class TenantsCommands
{
    private static readonly CliOption TenantOption = new("tenant", "The tenant.");

    public static CliCommand Create { get; } = new("tenants create", "Creates a tenant.",
        [TenantOption, new("display-name", "The tenant's name for people."), CliOperator.Option, .. ComposedServices.Options],
        (host, arguments, ct) => RunAsync(host, arguments, "create", async (admin, caller, tenant) =>
        {
            var record = await admin.CreateAsync(caller, tenant, new NewTenant { DisplayName = arguments.Value("display-name"), CreatedAt = host.Time.GetUtcNow() }, ct);
            return (new JsonObject { ["status"] = record.Status.ToString() }, $"The tenant '{tenant}' exists; its status is {record.Status}.");
        }, ct));

    public static CliCommand Suspend { get; } = new("tenants suspend", "Suspends a tenant: its runs are refused until it is resumed.",
        [TenantOption, new("reason", "Why, as the audit trail records it."), CliOperator.Option, .. ComposedServices.Options],
        (host, arguments, ct) => RunAsync(host, arguments, "suspend", async (admin, caller, tenant) =>
        {
            await admin.SuspendAsync(caller, tenant, arguments.Required("reason", "the reason the audit trail records"), ct);
            return (new JsonObject(), $"The tenant '{tenant}' is suspended.");
        }, ct));

    public static CliCommand Resume { get; } = new("tenants resume", "Resumes a suspended tenant.",
        [TenantOption, CliOperator.Option, .. ComposedServices.Options],
        (host, arguments, ct) => RunAsync(host, arguments, "resume", async (admin, caller, tenant) =>
        {
            await admin.ResumeAsync(caller, tenant, ct);
            return (new JsonObject(), $"The tenant '{tenant}' is resumed.");
        }, ct));

    public static CliCommand Delete { get; } = new("tenants delete", "Requests a tenant's deletion, done after the grace period by a host; --withdraw withdraws the request.",
        [TenantOption, new("withdraw", "Withdraws a deletion that has been requested and not yet begun.", TakesValue: false), CliOperator.Option, .. ComposedServices.Options],
        (host, arguments, ct) => RunAsync(host, arguments, "delete", async (admin, caller, tenant) =>
        {
            if (arguments.Has("withdraw"))
            {
                await admin.WithdrawDeletionAsync(caller, tenant, ct);
                return (new JsonObject { ["withdrawn"] = true }, $"The deletion of the tenant '{tenant}' is withdrawn.");
            }

            var operation = await admin.RequestDeletionAsync(caller, tenant, ct);
            return (new JsonObject { ["operation"] = operation.Value },
                $"The deletion of the tenant '{tenant}' is requested as the operation {operation}; a host deletes it after the grace period.");
        }, ct));

    public static CliCommand Export { get; } = new("tenants export", "Exports everything a tenant holds, as one file.",
        [TenantOption, new("output", "The file to write; - for the standard output."), CliOperator.Option, .. ComposedServices.Options],
        (host, arguments, ct) => RunAsync(host, arguments, "export", async (admin, caller, tenant) =>
        {
            var output = arguments.Required("output", "the file to write the export to, or - for the standard output");
            if (output == "-")
            {
                using var buffer = new MemoryStream();
                var exported = await admin.ExportAsync(caller, tenant, buffer, ct);
                await host.Output.WriteAsync(Encoding.UTF8.GetString(buffer.ToArray()).AsMemory(), ct);
                return (new JsonObject { ["operation"] = exported.Value }, $"The export of the tenant '{tenant}' was written as the operation {exported}.");
            }

            await using var file = File.Create(output);
            var operation = await admin.ExportAsync(caller, tenant, file, ct);
            return (new JsonObject { ["operation"] = operation.Value, ["file"] = Path.GetFileName(output) },
                $"The export of the tenant '{tenant}' was written to {output} as the operation {operation}.");
        }, ct));

    public static IReadOnlyList<CliCommand> All { get; } = [Create, Suspend, Resume, Delete, Export];

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, string operation,
        Func<ITenantAdministration, ClaimsPrincipal, TenantId, Task<(JsonObject Json, string Text)>> act, CancellationToken ct)
    {
        var tenant = ContentRekeyCommand.TenantOf(arguments);
        var caller = CliOperator.Principal(host, arguments, "the operation is authorised for the operator and audited with the operator's identity");
        await using var composed = ComposedServices.Create(host, arguments);
        if (composed.HostName is null && composed.Services.GetService<PostgreSqlStores>() is null)
        {
            throw new CliUsageException($"tenants {operation} acts on the stores: give --connection, a configuration with {PostgreSqlStoreOptions.SectionName}, or the host's assembly with --host.");
        }

        var (json, text) = await act(composed.Services.GetRequiredService<ITenantAdministration>(), caller, tenant);
        json["tenant"] = tenant.Value;
        json["operator"] = caller.FindFirst("sub")!.Value;
        return new CliResult(PrismAgentsCli.Success, json, [text]);
    }
}
