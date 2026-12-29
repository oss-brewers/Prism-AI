using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T12.7 (from T12.4): a database migrated from the baseline equals one migrated script by script: the same schema, as <c>pg_dump</c> writes
/// it, and the same rows in <c>schema_info</c>, so that every later migration meets the same database either way. With
/// <c>PRISM_STUDIO_UPDATE_BASELINE=1</c> the test writes the baseline from the database migrated script by script (<see cref="BaselineWriter"/>);
/// build again and run it once more to check what it wrote.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed partial class BaselineEqualsIncrementalTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_database_migrated_from_the_baseline_equals_one_migrated_step_by_step()
    {
        var ct = TestContext.Current.CancellationToken;
        var scripts = StudioMigrator.Scripts();
        var incremental = await postgres.CreateDatabaseAsync();
        (await StudioMigrator.MigrateAsync(incremental, useBaseline: false, ct)).Should().HaveCount(scripts.Count);
        var expected = await postgres.DumpSchemaAsync(incremental, StudioMigrator.Schema, ct);

        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_BASELINE") == "1")
        {
            var path = BaselineWriter.Write(expected, scripts);
            TestContext.Current.TestOutputHelper?.WriteLine($"Wrote {path}: build again and run this test once more.");
            return;
        }

        var baseline = StudioMigrator.Baseline();
        baseline.Should().NotBeNull("Migrations/Baseline holds the release's baseline; write it with PRISM_STUDIO_UPDATE_BASELINE=1");
        StudioMigrator.Covers(baseline!, scripts).Should().BeTrue("the baseline names the digest of the scripts it equals; write it again with PRISM_STUDIO_UPDATE_BASELINE=1");

        var fromBaseline = await postgres.CreateDatabaseAsync();
        (await StudioMigrator.MigrateAsync(fromBaseline, ct)).Should().Equal(scripts.Select(s => $"{s.Number:D4}_{s.Name}"),
            "the baseline records each script it equals, and the scripts after it apply one by one");
        (await StudioMigrator.MigrateAsync(fromBaseline, ct)).Should().BeEmpty("a database from the baseline is complete");

        var actual = await postgres.DumpSchemaAsync(fromBaseline, StudioMigrator.Schema, ct);
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_BASELINE_DUMPS") is { Length: > 0 } dumps)
        {
            Directory.CreateDirectory(dumps);
            await File.WriteAllTextAsync(Path.Combine(dumps, "incremental.sql"), Normalise(expected), ct);
            await File.WriteAllTextAsync(Path.Combine(dumps, "baseline.sql"), Normalise(actual), ct);
        }

        Differences(Normalise(expected), Normalise(actual)).Should().BeEmpty("the schema from the baseline is the schema the scripts make");
        (await SchemaInfoAsync(fromBaseline, ct)).Should().Equal(await SchemaInfoAsync(incremental, ct));
    }

    [Fact]
    public void The_baseline_equals_the_scripts_it_names_and_keeps_their_numbering()
    {
        var baseline = StudioMigrator.Baseline();
        baseline.Should().NotBeNull();
        StudioMigrator.Covers(baseline!, StudioMigrator.Scripts()).Should().BeTrue();
        // An applied script is never changed, so a later script is a new one after the baseline: the baseline covers a prefix of the scripts.
        baseline!.Number.Should().BeLessThanOrEqualTo(StudioMigrator.Scripts().Count);
    }

    [Fact]
    public void Only_the_form_of_a_check_expression_may_differ()
    {
        Differences("    CONSTRAINT c CHECK ((((length(p) >= 1) AND (length(p) <= 400)) AND (p !~ '^/'::text)))",
            "    CONSTRAINT c CHECK (((length(p) >= 1) AND (length(p) <= 400) AND (p !~ '^/'::text)))").Should().BeEmpty();
        Differences("    CONSTRAINT s CHECK (((status)::text = ANY ((ARRAY['A'::character varying, 'B'::character varying])::text[])))",
            "    CONSTRAINT s CHECK (((status)::text = ANY (ARRAY[('A'::character varying)::text, ('B'::character varying)::text])))").Should().BeEmpty();
        Differences("    CONSTRAINT c CHECK ((length(p) >= 1))", "    CONSTRAINT c CHECK ((length(p) >= 2))").Should().ContainSingle();
        Differences("    id uuid DEFAULT (gen_random_uuid())", "    id uuid DEFAULT gen_random_uuid()").Should().ContainSingle();
        Differences("a\nb", "a").Should().ContainSingle();
    }

    // What differs between two dumps of one schema without being the schema: the comments pg_dump writes (its version among them) and its
    // \restrict lines, whose key is new on every run.
    private static string Normalise(string dump) =>
        string.Join("\n", dump.Split('\n').Where(l => !l.StartsWith("--", StringComparison.Ordinal) && !l.StartsWith('\\') && l.Trim().Length > 0));

    // The lines of two dumps that differ. A CHECK constraint's expression is the one exception that may differ in form alone: PostgreSQL keeps the
    // tree it parsed, and the text pg_dump writes from one script's tree parses into a flatter one ("(a AND b) AND c" as "a AND b AND c", a cast
    // of an array as casts of its items). Such a pair is the same constraint when the two agree without their parentheses and casts.
    internal static List<string> Differences(string expected, string actual)
    {
        var left = expected.Split('\n');
        var right = actual.Split('\n');
        if (left.Length != right.Length)
        {
            return [$"{left.Length} lines from the scripts, {right.Length} from the baseline"];
        }

        return [.. left.Zip(right).Where(p => p.First != p.Second
                                              && !(p.First.Contains(" CHECK (", StringComparison.Ordinal) && Canonical(p.First) == Canonical(p.Second)))
                                  .Select(p => $"scripts: {p.First.Trim()}  baseline: {p.Second.Trim()}")];
    }

    private static string Canonical(string line) => CheckForm().Replace(line, "");

    [GeneratedRegex(@"[()]|::(?:character varying|text)(?:\[\])?")]
    private static partial Regex CheckForm();

    private static async Task<List<string>> SchemaInfoAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand($"SELECT version, name, checksum FROM {StudioMigrator.Schema}.schema_info ORDER BY version", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add($"{reader.GetInt32(0)} {reader.GetString(1)} {reader.GetString(2)}");
        }

        return rows;
    }
}

/// <summary>Writes <c>Migrations/Baseline/NNNN_baseline.sql</c> from <c>pg_dump</c> of a database migrated script by script: the dump's objects,
/// without the schema and <c>schema_info</c> (the migrator makes both before any script), without the month partitions (the baseline makes the
/// current month's and the next two when it runs, as 0006 does), with default privileges for whichever role runs it; after the application role
/// and the extension the scripts create outside the schema.</summary>
internal static partial class BaselineWriter
{
    public static string Write(string dump, IReadOnlyList<StudioMigrationScript> scripts)
    {
        var last = scripts[^1];
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        var folder = Path.Combine(directory!.FullName, "src", "Stores", "Prism.Studio.Stores.PostgreSql", "Migrations", "Baseline");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "*_baseline.sql"))
        {
            File.Delete(old);
        }

        var path = Path.Combine(folder, $"{last.Number:D4}_baseline.sql");
        File.WriteAllText(path, Text(dump, scripts), new UTF8Encoding(false));
        return path;
    }

    internal static string Text(string dump, IReadOnlyList<StudioMigrationScript> scripts)
    {
        var last = scripts[^1];
        var text = new StringBuilder();
        text.Append($"""
            -- {last.Number:D4}_baseline (T12.7; L02; L11, section 6): the schema prism_studio as the scripts 0001 to {last.Number:D4} make it, for a database with no
            -- script applied. The migrator applies it in one transaction and records each of those scripts in schema_info with its own name and checksum,
            -- so that the database is the one the scripts would have made; a database with any script applied never meets it. Written from pg_dump of a
            -- database migrated script by script, by BaselineEqualsIncrementalTests with PRISM_STUDIO_UPDATE_BASELINE=1, which also holds the two equal.
            -- Never edit it by hand: change the schema with a new script, and write the baseline again for the next release.
            -- equals: {StudioMigrator.Digest(scripts, last.Number)}

            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'prism_studio_app') THEN
                    CREATE ROLE prism_studio_app NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                END IF;
            END $$;

            CREATE EXTENSION IF NOT EXISTS citext;

            SET LOCAL check_function_bodies = false;
            SELECT pg_catalog.set_config('search_path', '', true);


            """.ReplaceLineEndings("\n"));
        foreach (var block in Blocks(dump))
        {
            if (block.Type == "SCHEMA" || block.Name.StartsWith("schema_info", StringComparison.Ordinal) || Partition().IsMatch(block.Name))
            {
                continue;
            }

            var body = string.Join("\n", block.Lines.Where(l => !l.StartsWith('\\') && !l.StartsWith("SET ", StringComparison.Ordinal)
                                                               && !l.StartsWith("SELECT pg_catalog.set_config", StringComparison.Ordinal)
                                                               && l != "--" && !l.StartsWith("-- PostgreSQL database dump", StringComparison.Ordinal))).Trim('\n');
            body = ForRole().Replace(body, "ALTER DEFAULT PRIVILEGES IN SCHEMA");
            if (body.Length > 0)
            {
                text.Append($"-- {block.Type}: {block.Name}\n{body}\n\n");
            }
        }

        text.Append("""
            -- The month partitions of messages and run_links: the current month and the next two, as 0006 makes them when it runs.
            SELECT prism_studio.create_month_partitions('messages', current_date, 3);
            SELECT prism_studio.create_month_partitions('run_links', current_date, 3);

            """.ReplaceLineEndings("\n"));
        return text.ToString();
    }

    // pg_dump's objects: each begins with a comment of three lines, "--", "-- Name: …; Type: …; Schema: …; Owner: …", "--".
    private static IEnumerable<(string Name, string Type, List<string> Lines)> Blocks(string dump)
    {
        var lines = dump.Split('\n');
        (string Name, string Type, List<string> Lines)? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var header = Header().Match(lines[i]);
            if (header.Success && i > 0 && lines[i - 1] == "--" && i + 1 < lines.Length && lines[i + 1] == "--")
            {
                if (current is { } done)
                {
                    yield return done;
                }

                current = (header.Groups["name"].Value, header.Groups["type"].Value, []);
                i++;
                continue;
            }

            if (current is { } open && !(lines[i] == "--" && i + 1 < lines.Length && Header().IsMatch(lines[i + 1])))
            {
                open.Lines.Add(lines[i]);
            }
        }

        if (current is { } final)
        {
            yield return final;
        }
    }

    [GeneratedRegex(@"^-- (?:Data for )?Name: (?<name>.*?); Type: (?<type>[^;]+); Schema: [^;]*; Owner: .*$")]
    private static partial Regex Header();

    [GeneratedRegex(@"\b(?:messages|run_links)_\d{6}(?!\d)")]
    private static partial Regex Partition();

    [GeneratedRegex(@"ALTER DEFAULT PRIVILEGES FOR ROLE \S+ IN SCHEMA")]
    private static partial Regex ForRole();
}
