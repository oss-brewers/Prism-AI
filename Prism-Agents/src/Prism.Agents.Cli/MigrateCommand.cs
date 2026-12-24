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
    public static CliCommand Eval { get; } = new("eval", "Runs an agent over an evaluation set and compares it with a baseline. Not available yet: it runs WP-8.7's evaluation harness.",
    [
        new("set", "The evaluation set."),
        new("fail-under", "The score under which the command fails."),
    ], (_, _, _) => Task.FromResult(NotYet("eval",
        "it runs the evaluation harness of PrismAI.Agents.Evaluation, which arrives with WP-8.7 (design 13, section 7). Until then an evaluation is a test of the testing package.")));

    private static CliResult NotYet(string command, string why) =>
        new(PrismAgentsCli.Failure, new JsonObject { ["available"] = false, ["reason"] = why }, [$"prism-agents {command} is not available yet: {why}"]);
}
