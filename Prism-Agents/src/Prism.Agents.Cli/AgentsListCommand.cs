using System.Globalization;
using System.Text.Json.Nodes;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents agents list</c> and <c>runs versions</c> (STA-16; design 11, section 10; WP-8.5): the agent versions the stores have
/// seen, each with its configuration hash and the number of runs of every tenant that have not ended on it, so that an operator knows which
/// versions a new build must keep. <c>runs versions</c> is the list of design 11's table: the versions that still have runs to resume.</summary>
internal static class AgentsListCommand
{
    private static readonly CliOption ConnectionOption = new("connection", "The owner's connection string, which reads across tenants: a superuser, or a login that is a member of prism_agents_owner.");

    private static readonly CliOption InsecureOption = new("allow-insecure-transport", "Connects without TLS, for a database on the same host only.", TakesValue: false);

    public static CliCommand List { get; } = new("agents list", "Lists the agent versions the stores have seen, with their hashes and the runs in flight on each.",
        [ConnectionOption, new("in-flight", "Lists only the versions that have runs in flight.", TakesValue: false), InsecureOption], (h, a, ct) => RunAsync(h, a, a.Has("in-flight"), ct));

    public static CliCommand RunsVersions { get; } = new("runs versions", "Lists the agent versions that still have runs to resume.",
        [ConnectionOption, InsecureOption], (h, a, ct) => RunAsync(h, a, inFlightOnly: true, ct));

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, bool inFlightOnly, CancellationToken ct)
    {
        var connection = host.Connection(arguments, "the owner's connection, which reads the runs of every tenant");
        var versions = (await host.Database.AgentVersionsAsync(connection, arguments.Has("allow-insecure-transport"), ct)).Where(v => !inFlightOnly || v.RunsInFlight > 0).ToList();
        var json = new JsonObject
        {
            ["inFlightOnly"] = inFlightOnly,
            ["versions"] = new JsonArray([.. versions.Select(v => (JsonNode)new JsonObject
            {
                ["agent"] = v.Agent,
                ["version"] = v.Version,
                ["configHash"] = v.ConfigHash,
                ["firstSeenAt"] = v.FirstSeenAt,
                ["lastSeenAt"] = v.LastSeenAt,
                ["runsInFlight"] = v.RunsInFlight,
            })]),
        };
        if (versions.Count == 0)
        {
            return new CliResult(PrismAgentsCli.Success, json, [inFlightOnly ? "No agent version has a run in flight." : "The stores have seen no agent version."]);
        }

        var width = versions.Max(v => v.Agent.Length + v.Version.Length + 1);
        var text = new List<string> { $"{"agent@version".PadRight(width)}  hash          runs in flight  last seen" };
        text.AddRange(versions.Select(v => string.Create(CultureInfo.InvariantCulture,
            $"{(v.Agent + "@" + v.Version).PadRight(width)}  {v.ConfigHash[..Math.Min(12, v.ConfigHash.Length)],-12}  {v.RunsInFlight,14}  {v.LastSeenAt:yyyy-MM-dd HH:mm}")));
        return new CliResult(PrismAgentsCli.Success, json, text);
    }
}
