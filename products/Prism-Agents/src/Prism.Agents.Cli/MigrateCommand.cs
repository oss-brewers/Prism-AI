using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents migrate [--dry-run] [--to &lt;script&gt;]</c> (STO-6; design 02, section 8): runs the migration runner with the
/// owner's connection; with <c>--dry-run</c> it prints the scripts that are pending and changes nothing.</summary>
internal static class MigrateCommand
{
    public static CliCommand Command { get; } = new("migrate",
        "Creates or upgrades the schema prism_agents under the owner's connection, keeps the audit partitions ahead, and then migrates the schemas that the host's composition adds, such as prism_workflow.",
    [
        new("connection", "The owner's connection string: a superuser, or a login that is a member of prism_agents_owner."),
        new("dry-run", "Prints the pending scripts and changes nothing.", TakesValue: false),
        new("to", "The number of the last script to apply, such as 2; every pending script when not given."),
        new("allow-insecure-transport", "Connects without TLS, for a database on the same host only.", TakesValue: false),
        .. ComposedServices.Options.Where(o => o.Name is "host" or "host-type" or "config" or "environment" or "no-environment-variables"),
    ], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var connection = host.Connection(arguments, "the owner's connection, which alone may change the schema");
        var upTo = (int?)arguments.Number("to");
        if (arguments.Has("dry-run"))
        {
            var pending = (await host.Database.PendingAsync(connection, arguments.Has("allow-insecure-transport"), ct)).Where(s => upTo is not { } last || s.Number <= last).ToList();
            var names = new JsonArray([.. pending.Select(s => JsonValue.Create(s.Name))]);
            return new CliResult(PrismAgentsCli.Success, new JsonObject { ["dryRun"] = true, ["pending"] = names },
                pending.Count == 0
                    ? ["The database is current: no script is pending."]
                    : [$"{pending.Count} script(s) pending; nothing was applied:", .. pending.Select(s => $"  {s.Name}  (checksum {s.Checksum[..12]})")]);
        }

        var result = await host.Database.MigrateAsync(connection, host.Time.GetUtcNow(), upTo, arguments.Has("allow-insecure-transport"), ct);
        var applied = new JsonArray([.. result.Applied.Select(a => JsonValue.Create(a))]);
        var text = new List<string>
        {
            result.Applied.Count == 0 ? "The database was current: no script applied." : $"Applied {result.Applied.Count} script(s):",
        };
        text.AddRange(result.Applied.Select(a => "  " + a));
        text.Add(string.Create(CultureInfo.InvariantCulture, $"Schema version {result.Version}; {result.PartitionsCreated} audit partition(s) created."));

        // The schemas of the host's composition, after Prism-Agents' own (design 02, section 8; WP-4.12): the run host's prism_workflow.
        var components = new JsonArray();
        if (upTo is null && HostNamed(host, arguments))
        {
            await using var composed = ComposedServices.Create(host, arguments);
            foreach (var migration in composed.Services.GetServices<ISchemaMigration>())
            {
                var scripts = await migration.MigrateAsync(connection, ct);
                components.Add(new JsonObject { ["component"] = migration.Component, ["applied"] = new JsonArray([.. scripts.Select(a => JsonValue.Create(a))]) });
                text.Add(scripts.Count == 0
                    ? $"The schema {migration.Component} was current: no script applied."
                    : $"Applied {scripts.Count} script(s) of the schema {migration.Component}: {string.Join(", ", scripts)}");
            }
        }

        return new CliResult(PrismAgentsCli.Success, new JsonObject
        {
            ["dryRun"] = false,
            ["applied"] = applied,
            ["partitionsCreated"] = result.PartitionsCreated,
            ["version"] = result.Version,
            ["components"] = components,
        }, text);
    }

    private static bool HostNamed(CliHost host, CliArguments arguments) =>
        arguments.Value("host") is not null || (host.Environment.TryGetValue(ComposedServices.HostVariable, out var path) && !string.IsNullOrWhiteSpace(path));
}
