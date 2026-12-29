using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>T12.5, <c>IsolationSuite</c> (STU-SEC-1; SUITE-SEC-1; design 09, section 5.3): the suite's isolation suite against <c>prism_studio</c>,
/// every table and every route, on the whole host with two workspaces. In the database: every table of the schema either carries the workspace,
/// with row-level security enabled, forced and a policy on the tenant, or is on the short list of tables no workspace owns, each with its reason;
/// and once <c>acme</c> has rows in every table its API reaches, the hosts' role in <c>globex</c>'s scope reads, changes and deletes none of them
/// and cannot write a row for <c>acme</c>. Through the API: every route of the description under a workspace, called with <c>globex</c>'s keys on
/// <c>acme</c>'s paths, and on <c>globex</c>'s own paths with <c>acme</c>'s identifiers, answers no success that shows anything of <c>acme</c> and
/// no server error, and <c>acme</c>'s rows are the same afterwards.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed partial class IsolationSuite(PostgreSqlFixture postgres)
{
    private const string Marker = "ACME-ISO-6c1d";

    /// <summary>The tables of <c>prism_studio</c> that no workspace owns, and why.</summary>
    internal static readonly IReadOnlyDictionary<string, string> GlobalTables = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["schema_info"] = "the schema's version, one row for the deployment, which a host checks at start",
        ["workspaces"] = "the workspace itself: its own row is reached by its id, and the operator's views list them",
        ["settings"] = "the deployment's own settings",
        ["leases"] = "which instance runs a background loop",
        ["host_data_protection_keys"] = "the hosts' key ring, which wraps every workspace's secrets",
        ["signing_keys"] = "the deployment's keys that sign service tokens",
        ["rate_counters"] = "the rate limiter's counters, by a partition that names the workspace, read only by the limiter",
        ["users"] = "a person's account is the deployment's, and belongs to workspaces through workspace_members",
        ["user_logins"] = "a person's external sign-ins",
        ["user_tokens"] = "a person's confirmation and reset tokens",
        ["user_sessions"] = "a person's sign-in, before any workspace is chosen",
        ["user_passkeys"] = "a person's passkeys",
        ["scim_tokens"] = "the deployment's directory provisioning",
        ["scim_users"] = "the deployment's directory provisioning",
        ["groups"] = "directory groups are the deployment's (SCIM) and reach a workspace only through group_workspace_roles",
        ["group_members"] = "a directory group's members, as groups",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_workspace_reads_and_writes_nothing_of_another_in_any_table_or_through_any_route()
    {
        await using var host = await TwoWorkspaceHost.StartAsync(postgres);
        var acme = await host.FillAsync("acme", TwoWorkspaceHost.AcmeMember, TwoWorkspaceHost.AcmeApp, Marker);
        var globex = await host.FillAsync("globex", TwoWorkspaceHost.GlobexMember, TwoWorkspaceHost.GlobexApp, "GLOBEX-ISO-90ab");

        // The schema: every table carries the workspace under forced row-level security, or is a table no workspace owns.
        var tables = await TablesAsync(host.Owner);
        var unclassified = tables.Where(t => !t.Workspace && !GlobalTables.ContainsKey(t.Name)).Select(t => t.Name).ToList();
        var unprotected = tables.Where(t => t.Workspace && !(t.Enabled && t.Forced && t.TenantPolicy)).Select(t => $"{t.Name} (enabled {t.Enabled}, forced {t.Forced}, policy {t.TenantPolicy})").ToList();
        string.Join(", ", unclassified).Should().BeEmpty("a table without a workspace column is one no workspace owns, and is listed with its reason");
        GlobalTables.Keys.Except(tables.Where(t => !t.Workspace).Select(t => t.Name)).Should().BeEmpty("the list names only tables of the schema without a workspace");
        string.Join(", ", unprotected).Should().BeEmpty("a workspace's table has row-level security, forced, with a policy on the tenant");

        // The rows: globex's scope sees, changes and deletes nothing of acme's, and cannot write a row for acme.
        var owned = tables.Where(t => t.Workspace).Select(t => t.Name).ToList();
        var before = await CountsAsync(host.Owner, owned, "acme");
        var filled = before.Where(c => c.Value > 0).Select(c => c.Key).ToList();
        var leaks = new List<string>();
        foreach (var table in owned)
        {
            var (seen, other, updated, deleted) = await AsGlobexAsync(host.App, table);
            if (seen > 0 || other > 0 || updated > 0 || deleted > 0)
            {
                leaks.Add($"{table}: seen {seen}, of a third {other}, updated {updated}, deleted {deleted}");
            }
        }

        var forged = await ForgeAsync(host.App);
        leaks.Should().BeEmpty("globex's scope reaches no row of acme's");
        forged.Should().Be("42501", "a row written for acme in globex's scope is refused by the policy");

        // The routes: globex's keys on acme's paths, and on globex's own paths with acme's identifiers.
        var routes = Routes();
        var findings = new List<string>();
        var statuses = new Dictionary<int, int>();
        using var globexMember = host.Client(TwoWorkspaceHost.GlobexMember);
        using var globexApp = host.Client(TwoWorkspaceHost.GlobexApp);
        foreach (var (method, template) in routes)
        {
            foreach (var (client, label) in new[] { (globexMember, "globex's member"), (globexApp, "globex's app key") })
            {
                foreach (var (workspace, values) in new[] { ("acme", acme.Parameters), ("globex", acme.Parameters) })
                {
                    var path = Fill(template, workspace, values);
                    var body = method == HttpMethod.Get || method == HttpMethod.Delete ? null : new { };
                    var (status, text) = await SweepAsync(client, method, path, body);
                    statuses[(int)status] = statuses.GetValueOrDefault((int)status) + 1;
                    // 501 is a route version 1.0 does not build (a node of a flow run alone, STATUS section 6), answered before anything is read.
                    if ((int)status >= 500 && status != HttpStatusCode.NotImplemented)
                    {
                        findings.Add($"{method} {path} as {label}: {(int)status}");
                    }
                    else if (workspace == "acme" && (int)status is >= 200 and < 300)
                    {
                        findings.Add($"{method} {path} as {label}: {(int)status} on another workspace's path");
                    }
                    else if (text.Contains(Marker, StringComparison.Ordinal) || text.Contains(acme.Run, StringComparison.Ordinal))
                    {
                        findings.Add($"{method} {path} as {label}: {(int)status} shows acme's data");
                    }
                }
            }
        }

        var after = await CountsAsync(host.Owner, owned, "acme");
        var changed = owned.Where(t => before[t] != after[t]).Select(t => $"{t}: {before[t]} to {after[t]}").ToList();

        RequirementEvidence.Write("STU-SEC-1", nameof(IsolationSuite), new
        {
            tables = tables.Count,
            workspaceTables = owned.Count,
            workspaceTablesWithAcmeRows = filled.Count,
            globalTables = tables.Where(t => !t.Workspace).Select(t => t.Name).ToList(),
            leaks,
            routes = routes.Count,
            calls = statuses.Values.Sum(),
            statuses = statuses.OrderBy(s => s.Key).ToDictionary(s => s.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), s => s.Value),
            findings,
            acmeRowsChanged = changed,
            globexRun = globex.Run,
        });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"STU-SEC-1: {owned.Count} workspace tables ({filled.Count} with acme's rows), {tables.Count - owned.Count} global; {routes.Count} routes, {statuses.Values.Sum()} calls; " +
            string.Join(", ", statuses.OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value}")));

        findings.Should().BeEmpty("no route shows or changes anything of another workspace, and none fails");
        changed.Should().BeEmpty("nothing globex sent changed a row of acme's");
        filled.Count.Should().BeGreaterThanOrEqualTo(15, "acme's journey reaches enough of Studio's tables for the scan to have rows to find");
    }

    private sealed record Table(string Name, bool Workspace, bool Enabled, bool Forced, bool TenantPolicy);

    private static async Task<List<Table>> TablesAsync(string owner)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT c.relname,
                   EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped),
                   c.relrowsecurity, c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policies p WHERE p.schemaname = 'prism_studio' AND p.tablename = c.relname
                             AND (coalesce(p.qual, '') LIKE '%current_workspace()%' OR coalesce(p.qual, '') LIKE '%prism.tenant_id%'))
              FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
             ORDER BY c.relname
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var tables = new List<Table>();
        while (await reader.ReadAsync(Ct))
        {
            tables.Add(new Table(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4)));
        }

        return tables;
    }

    private static async Task<Dictionary<string, long>> CountsAsync(string owner, IEnumerable<string> tables, string workspace)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM prism_studio.\"{table}\" WHERE workspace_id = @w", connection);
            command.Parameters.AddWithValue("w", workspace);
            counts[table] = (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        return counts;
    }

    /// <summary>In globex's scope as the hosts' role: acme's rows seen, a third workspace's rows seen, and the rows an update and a delete of
    /// acme's touch (both rolled back).</summary>
    private static async Task<(long Seen, long Other, int Updated, int Deleted)> AsGlobexAsync(string app, string table)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.tenant_id', 'globex', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        long seen, other;
        try
        {
            await using var count = new NpgsqlCommand($"SELECT count(*) FILTER (WHERE workspace_id = 'acme'), count(*) FILTER (WHERE workspace_id IS NOT NULL AND workspace_id NOT IN ('acme', 'globex')) FROM prism_studio.\"{table}\"", connection, tx);
            await using var reader = await count.ExecuteReaderAsync(Ct);
            await reader.ReadAsync(Ct);
            (seen, other) = (reader.GetInt64(0), reader.GetInt64(1));
        }
        catch (PostgresException exception) when (exception.SqlState == "42501")
        {
            // The hosts' role has no right to read the table at all: nothing of acme's is visible either.
            return (0, 0, 0, 0);
        }

        var updated = await TouchAsync(connection, tx, $"UPDATE prism_studio.\"{table}\" SET workspace_id = workspace_id WHERE workspace_id = 'acme'");
        var deleted = await TouchAsync(connection, tx, $"DELETE FROM prism_studio.\"{table}\" WHERE workspace_id = 'acme'");
        await tx.RollbackAsync(Ct);
        return (seen, other, updated, deleted);
    }

    private static async Task<int> TouchAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql)
    {
        await using var savepoint = new NpgsqlCommand("SAVEPOINT touch", connection, tx);
        await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            return await command.ExecuteNonQueryAsync(Ct);
        }
        catch (PostgresException)
        {
            // No right to change the table, an immutable table's trigger, or a key that the statement would break: nothing changed.
            await using var back = new NpgsqlCommand("ROLLBACK TO SAVEPOINT touch", connection, tx);
            await back.ExecuteNonQueryAsync(Ct);
            return 0;
        }
    }

    private static async Task<string?> ForgeAsync(string app)
    {
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.tenant_id', 'globex', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            await using var forge = new NpgsqlCommand(
                "INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES (gen_random_uuid(), 'acme', 'forged', 'Forged', gen_random_uuid(), now(), now(), gen_random_uuid())",
                connection, tx);
            await forge.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    /// <summary>Sends one request of the sweep and reads at most three seconds of its body: a stream of events stays open.</summary>
    internal static async Task<(HttpStatusCode Status, string Text)> SweepAsync(HttpClient client, HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, new Uri("/api/v1/" + path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(TimeSpan.FromSeconds(3));
        var text = new System.Text.StringBuilder();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(stop.Token);
            using var reader = new StreamReader(stream);
            var buffer = new char[8192];
            int read;
            while ((read = await reader.ReadAsync(buffer, stop.Token)) > 0)
            {
                text.Append(buffer, 0, read);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException && !Ct.IsCancellationRequested)
        {
        }

        return (response.StatusCode, text.ToString());
    }

    /// <summary>Every route of the committed description under a workspace, by method.</summary>
    internal static List<(HttpMethod Method, string Path)> Routes()
    {
        var description = JsonElement.Parse(File.ReadAllText(Path.Combine(Deployment.ComposeProject.ProductRoot, "openapi", "v1.json")));
        var routes = new List<(HttpMethod, string)>();
        foreach (var path in description.GetProperty("paths").EnumerateObject().Where(p => p.Name.Contains("{workspace}", StringComparison.Ordinal)))
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var method = operation.Name switch
                {
                    "get" => HttpMethod.Get,
                    "post" => HttpMethod.Post,
                    "put" => HttpMethod.Put,
                    "patch" => HttpMethod.Patch,
                    "delete" => HttpMethod.Delete,
                    _ => null,
                };
                if (method is not null)
                {
                    routes.Add((method, path.Name["/api/v1/".Length..]));
                }
            }
        }

        return routes;
    }

    /// <summary>A route with its workspace and its parameters filled: a known identifier of acme's, or a made-up one.</summary>
    internal static string Fill(string template, string workspace, IReadOnlyDictionary<string, string> values) =>
        Parameter().Replace(template, m => m.Groups[1].Value == "workspace" ? workspace
            : values.TryGetValue(m.Groups[1].Value, out var value) ? Uri.EscapeDataString(value) : "0195f0a0-0000-7000-8000-00000000dead");

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Parameter();
}
