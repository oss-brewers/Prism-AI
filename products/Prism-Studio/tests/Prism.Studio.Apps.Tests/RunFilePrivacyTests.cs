using Npgsql;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Kernel;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>The files of runs (<c>run_blobs</c>: large values of a flow's state, generated documents) in a person's erasure (T11.6): the files of
/// the runs the person started, and of the runs those started, are deleted with the runs' links; nobody else's are.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunFilePrivacyTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_persons_erasure_deletes_the_files_of_the_runs_they_started()
    {
        await using var rig = await ChatRig.CreateAsync(postgres);
        var subject = $"user:{ChatRig.Ana}";
        await SystemAsync(rig.Owner, $"""
            INSERT INTO prism_studio.run_links (run_id, workspace_id, component, component_ref, design_id, artefact_kind, artefact_name, artefact_version, mode, trigger, started_by_kind, started_by, started_at, final_status)
            VALUES ('run_ana', 'acme', 'agents', 'r1', gen_random_uuid(), 'agent', 'a', 'v1', 'live', 'api', 'user', '{subject}', now(), 'completed'),
                   ('run_bo', 'acme', 'agents', 'r2', gen_random_uuid(), 'agent', 'a', 'v1', 'live', 'api', 'user', 'user:{ChatRig.Bo}', now(), 'completed');
            INSERT INTO prism_studio.run_children (workspace_id, child_run_id, run_id, created_at) VALUES ('acme', 'run_ana_child', 'run_ana', now()), ('acme', 'run_bo_child', 'run_bo', now());
            INSERT INTO prism_studio.run_blobs (workspace_id, run_id, key, media_type, size_bytes, content, created_at)
            VALUES ('acme', 'run_ana', 'runs/run_ana/variables/a.json', 'application/json', 1, '\x01', now()),
                   ('acme', 'run_ana', 'files/run_ana/report/3/0/report.md', 'text/markdown', 1, '\x02', now()),
                   ('acme', 'run_ana_child', 'runs/run_ana_child/variables/a.json', 'application/json', 1, '\x03', now()),
                   ('acme', 'run_bo', 'runs/run_bo/variables/a.json', 'application/json', 1, '\x04', now()),
                   ('acme', 'run_bo_child', 'runs/run_bo_child/variables/a.json', 'application/json', 1, '\x05', now()),
                   ('globex', 'run_ana', 'runs/run_ana/variables/a.json', 'application/json', 1, '\x06', now());
            """);
        var privacy = new AppsPrivacy(rig.Source, rig.Sessions, rig.Chat, rig.Attachments, rig.Runs);

        var part = await privacy.DeleteAsync(new Principal(Make.Acme, "user:ada", PrincipalKind.User), subject, Ct);
        var again = await privacy.DeleteAsync(new Principal(Make.Acme, "user:ada", PrincipalKind.User), subject, Ct);

        part.Count.Should().Be(4, "three files and the link of the run");
        again.Count.Should().Be(0, "deleting again finds nothing");
        (await KeysAsync(rig.Owner)).Should().Equal(
            "acme:runs/run_bo/variables/a.json", "acme:runs/run_bo_child/variables/a.json", "globex:runs/run_ana/variables/a.json");
    }

    private static async Task<List<string>> KeysAsync(string owner)
    {
        var keys = new List<string>();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var read = new NpgsqlCommand("SELECT workspace_id || ':' || key FROM prism_studio.run_blobs ORDER BY 1", connection, tx);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private static async Task SystemAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using (var command = new NpgsqlCommand(sql, connection, tx))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }
}
