using System.Globalization;
using System.Text.Json.Nodes;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents migrate [--dry-run] [--to &lt;script&gt;]</c> (STO-6; design 02, section 8): runs the migration runner with the
/// owner's connection; with <c>--dry-run</c> it prints the scripts that are pending and changes nothing.</summary>
internal static class MigrateCommand
{
    public static CliCommand Command { get; } = new("migrate", "Creates or upgrades the schema prism_agents under the owner's connection, and keeps the audit partitions ahead.",
    [
        new("connection", "The owner's connection string: a superuser, or a login that is a member of prism_agents_owner."),
        new("dry-run", "Prints the pending scripts and changes nothing.", TakesValue: false),
        new("to", "The number of the last script to apply, such as 2; every pending script when not given."),
    ], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var connection = host.Connection(arguments, "the owner's connection, which alone may change the schema");
        var upTo = (int?)arguments.Number("to");
        if (arguments.Has("dry-run"))
        {
            var pending = (await host.Database.PendingAsync(connection, ct)).Where(s => upTo is not { } last || s.Number <= last).ToList();
            var names = new JsonArray([.. pending.Select(s => JsonValue.Create(s.Name))]);
            return new CliResult(PrismAgentsCli.Success, new JsonObject { ["dryRun"] = true, ["pending"] = names },
                pending.Count == 0
                    ? ["The database is current: no script is pending."]
                    : [$"{pending.Count} script(s) pending; nothing was applied:", .. pending.Select(s => $"  {s.Name}  (checksum {s.Checksum[..12]})")]);
        }

        var result = await host.Database.MigrateAsync(connection, host.Time.GetUtcNow(), upTo, ct);
        var applied = new JsonArray([.. result.Applied.Select(a => JsonValue.Create(a))]);
        var text = new List<string>
        {
            result.Applied.Count == 0 ? "The database was current: no script applied." : $"Applied {result.Applied.Count} script(s):",
        };
        text.AddRange(result.Applied.Select(a => "  " + a));
        text.Add(string.Create(CultureInfo.InvariantCulture, $"Schema version {result.Version}; {result.PartitionsCreated} audit partition(s) created."));
        return new CliResult(PrismAgentsCli.Success, new JsonObject
        {
            ["dryRun"] = false,
            ["applied"] = applied,
            ["partitionsCreated"] = result.PartitionsCreated,
            ["version"] = result.Version,
        }, text);
    }
}

/// <summary>The commands whose work package has not arrived: each says so, names what it waits for, and fails.</summary>
internal static class NotYetCommands
{
    public static CliCommand RetentionPurge { get; } = new("retention purge", "Deletes content past its retention, once. Not available yet: it runs WP-3.10's retention service.",
        [new("connection", "The application role's connection string.")],
        (_, _, _) => Task.FromResult(NotYet("retention purge",
            "it runs RetentionService, which arrives with WP-3.10 (a tenant's life: retention, deletion and export). Audit records have their own retention: use prism-agents audit purge.")));

    public static CliCommand ContentRekey { get; } = new("content rekey", "Re-encrypts a tenant's content under its current key. Not available yet: the tool cannot load the host's key provider.",
    [
        new("connection", "The application role's connection string."),
        new("tenant", "The tenant whose content is re-encrypted."),
    ], (_, _, _) => Task.FromResult(NotYet("content rekey",
        "it needs the host's IKeyProvider, which the tool has no way to load until the tool can run a host's composition (WP-8.5). Until then a host runs PostgreSqlStores.Rekey itself.")));

    private static CliResult NotYet(string command, string why) =>
        new(PrismAgentsCli.Failure, new JsonObject { ["available"] = false, ["reason"] = why }, [$"prism-agents {command} is not available yet: {why}"]);
}
