using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Npgsql;
using Prism.Studio.Catalogue.Reading;
using Prism.Studio.Catalogue.Skills;
using Prism.Studio.Kernel;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Tests;

/// <summary>The folders and archives of the skill tests.</summary>
internal static class SkillFolders
{
    public const string Document = "---\nname: refund-rules\ndescription: Works out a refund from the rules of the shop.\nlicense: MIT\ncompatibility: Python 3.12\nmetadata:\n  owner: support\n---\n# Refunds\nRead rates.md.\n";

    public static List<SkillUploadFile> Folder(string document = Document, string rates = "Ten per cent.", bool script = true)
    {
        var files = new List<SkillUploadFile> { File("SKILL.md", document), File("references/rates.md", rates) };
        if (script)
        {
            files.Add(File("scripts/total.py", "print(42)"));
        }

        return files;
    }

    public static SkillUploadFile File(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    public static MemoryStream Zip(IEnumerable<SkillUploadFile> files, string? root = null)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry((root ?? string.Empty) + file.Path.Replace('/', '\\')).Open();
                entry.Write(file.Content.Span);
            }
        }

        stream.Position = 0;
        return stream;
    }

    public static MemoryStream TarGz(IEnumerable<SkillUploadFile> files)
    {
        var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, leaveOpen: true))
        {
            foreach (var file in files)
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./" + file.Path) { DataStream = new MemoryStream(file.Content.ToArray()) });
            }
        }

        stream.Position = 0;
        return stream;
    }
}

/// <summary>T8.4: importing a skill: the version is stable across imports, file orders and archives; a path that climbs is refused; front matter
/// that breaks the Agent Skills form is refused with the field.</summary>
public sealed class SkillImportFormTests
{
    [Fact]
    public void The_version_does_not_depend_on_the_order_of_the_files_or_the_archive_they_came_in()
    {
        var folder = SkillFolders.Folder();
        var forward = SkillImporter.Read(folder).Value;
        var backward = SkillImporter.Read([.. Enumerable.Reverse(folder)]).Value;
        var zipped = SkillImporter.Read(SkillImporter.ReadArchive("refund-rules.zip", SkillFolders.Zip(folder, root: "refund-rules\\")).Value).Value;
        var tarred = SkillImporter.Read(SkillImporter.ReadArchive("refund-rules.tar.gz", SkillFolders.TarGz(folder)).Value).Value;

        backward.Version.Should().Be(forward.Version);
        zipped.Version.Should().Be(forward.Version, "a Windows archive of the folder has backslashes and the folder at its top");
        tarred.Version.Should().Be(forward.Version);
        forward.Version.Should().Be(SkillFormat.VersionOf(forward.List.Span)).And.HaveLength(64);
        forward.Files.Select(f => (f.Path, f.Role)).Should().Equal(("SKILL.md", "skill"), ("references/rates.md", "resource"), ("scripts/total.py", "script"));
        forward.HasScripts.Should().BeTrue();
        SkillImporter.Read(SkillFolders.Folder(rates: "Twenty per cent.")).Value.Version.Should().NotBe(forward.Version);
    }

    [Theory]
    [InlineData("../evil.md", "path_climbs")]
    [InlineData("references/../../evil.md", "path_climbs")]
    [InlineData("..\\evil.md", "path_climbs")]
    [InlineData("/etc/passwd", "path_absolute")]
    [InlineData("C:/evil.md", "path_absolute")]
    [InlineData("a//b.md", "path_invalid")]
    public void A_path_that_climbs_or_starts_at_a_root_is_refused(string path, string code)
    {
        var read = SkillImporter.Read([.. SkillFolders.Folder(), SkillFolders.File(path, "x")]);

        read.Error!.Fields.Should().ContainSingle().Which.Should().Match<FieldError>(f => f.Field == "files" && f.Code == code);
    }

    [Fact]
    public void A_path_longer_than_400_characters_is_refused() =>
        SkillImporter.Read([.. SkillFolders.Folder(), SkillFolders.File(new string('a', 401), "x")]).Error!.Fields.Single().Code.Should().Be("path_too_long");

    [Theory]
    [InlineData("---\nname: Refund_Rules\ndescription: d\n---\n", "frontMatter.name")]
    [InlineData("---\nname: -refund\ndescription: d\n---\n", "frontMatter.name")]
    [InlineData("---\nname: refund--rules\ndescription: d\n---\n", "frontMatter.name")]
    [InlineData("---\ndescription: d\n---\n", "frontMatter.name")]
    [InlineData("---\nname: refund-rules\n---\n", "frontMatter.description")]
    [InlineData("---\nname: refund-rules\ndescription: d\ncolour: blue\n---\n", "frontMatter.colour")]
    [InlineData("# No front matter\n", "frontMatter")]
    [InlineData("---\nname: refund-rules\ndescription: d\n", "frontMatter")]
    public void Front_matter_that_breaks_the_form_is_refused_with_the_field(string document, string field) =>
        SkillImporter.Read(SkillFolders.Folder(document)).Error!.Fields.Should().ContainSingle().Which.Field.Should().Be(field);

    [Fact]
    public void The_front_matter_is_read_with_its_licence_compatibility_and_metadata()
    {
        var front = SkillImporter.Read(SkillFolders.Folder()).Value.FrontMatter;

        front.Should().BeEquivalentTo(new SkillFrontMatter("refund-rules", "Works out a refund from the rules of the shop.")
        {
            License = "MIT",
            Compatibility = "Python 3.12",
            Metadata = new Dictionary<string, string> { ["owner"] = "support" },
        });
        SkillImporter.ReadFrontMatter("---\nname: x\ndescription: >\n  Folded onto\n  two lines.\n---\n").Value.Description.Should().Be("Folded onto two lines.");
    }

    [Fact]
    public void A_skill_needs_its_document_and_stays_within_its_limits()
    {
        SkillImporter.Read([SkillFolders.File("notes.md", "x")]).Error!.Fields.Single().Code.Should().Be("skill_missing");
        var big = new SkillUploadFile("big.bin", new byte[SkillImporter.MaxFileBytes + 1]);
        SkillImporter.Read([.. SkillFolders.Folder(), big]).Error!.Kind.Should().Be(ErrorKind.TooLarge);
        SkillImporter.ReadArchive("skill.rar", new MemoryStream([1, 2, 3])).Error!.Fields.Single().Code.Should().Be("unsupported");
    }
}

/// <summary>T8.4, on a migrated database: an import stores one version for the same folder; the reader answers the latest or a numbered version
/// with its description and whether it has scripts; an editor's save is an import; only an administrator imports.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SkillImportTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static SkillService Service(CatalogueRig rig) => new(rig.Source, rig.Context, rig.Audit, TimeProvider.System);

    [Fact]
    public async Task Importing_the_same_folder_twice_gives_one_version()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var skills = Service(rig);

        var first = await skills.ImportAsync(SkillFolders.Folder(), Ct);
        var again = await skills.ImportAsync([.. Enumerable.Reverse(SkillFolders.Folder())], Ct);
        var second = await skills.ImportAsync(SkillFolders.Folder(rates: "Twenty per cent."), Ct);

        first.Value.Created.Should().BeTrue();
        again.Value.Created.Should().BeFalse();
        again.Value.Version.Number.Should().Be(1);
        second.Value.Version.Number.Should().Be(2);
        second.Value.Skill.Should().Match<SkillView>(s => s.Slug == "refund-rules" && s.LatestVersion == 2 && s.HasScripts && s.Version == second.Value.Version.Version);
        var versions = (await skills.VersionsAsync("refund-rules", Ct)).Value.Items;
        versions.Select(v => v.Number).Should().Equal(2, 1);
        versions[0].Changes!.Changed.Should().Equal("references/rates.md");
        versions[0].Changes!.Added.Should().BeEmpty();
        (await skills.DiffAsync("refund-rules", 1, 2, Ct)).Value.Changed.Should().Equal("references/rates.md");
        var (Content, MediaType) = (await skills.ReadFileAsync("refund-rules", 2, "references/rates.md", Ct)).Value;
        Encoding.UTF8.GetString(Content).Should().Be("Twenty per cent.");
        MediaType.Should().Be("text/markdown");
        (await skills.ReadFileAsync("refund-rules", 2, "../SKILL.md", Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);
        rig.Audit.Entries.Where(e => e.Action == "studio.catalogue.changed" && e.TargetKind == "skill").Should().HaveCount(2, "an import that changes nothing records nothing");
    }

    [Fact]
    public async Task The_reader_answers_a_skill_at_its_latest_or_numbered_version()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var skills = Service(rig);
        var first = (await skills.ImportAsync(SkillFolders.Folder(script: false), Ct)).Value.Version;
        var second = (await skills.ImportAsync(SkillFolders.Folder(), Ct)).Value.Version;
        var reader = new CatalogueReader(rig.Source, rig.Context, new Prism.Studio.Catalogue.Tools.ToolStore(rig.Source, [], TimeProvider.System));

        var latest = await reader.FindSkillAsync("refund-rules", null, Ct);
        var older = await reader.FindSkillAsync("refund-rules", 1, Ct);

        latest.Value!.Plan.Should().Be(new SkillPlan("refund-rules", second.Version) { Description = "Works out a refund from the rules of the shop." });
        latest.Value.HasScripts.Should().BeTrue();
        latest.Value.Files.Should().NotBeEmpty("a context layer sends a skill's files to Prism-RAG with it (T10.3)");
        latest.Value.Files.Select(f => f.Path).Should().BeInAscendingOrder(StringComparer.Ordinal);
        latest.Value.Files.Should().AllSatisfy(f => f.Hash.Should().HaveLength(64));
        latest.Value.Files.Should().Contain(f => f.Role == "script");
        older.Value!.Plan.Version.Should().Be(first.Version);
        older.Value.Files.Should().NotContain(f => f.Role == "script");
        older.Value.HasScripts.Should().BeFalse();
        (await reader.FindSkillAsync("nothing", null, Ct)).State.Should().Be(LookupState.Missing);
        using (CatalogueRig.As(WorkspaceRole.Viewer))
        {
            (await reader.FindSkillAsync("refund-rules", null, Ct)).State.Should().Be(LookupState.Found, "any member may use a skill of the workspace");
        }
    }

    [Fact]
    public async Task An_editors_save_is_an_import_of_the_edited_files()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var skills = Service(rig);
        await skills.ImportAsync(SkillFolders.Folder(), Ct);

        var saved = await skills.SaveAsync("refund-rules", new SkillVersionBody
        {
            BasedOn = 1,
            Files = [new SkillFileBody { Path = "references/rates.md", Text = "Twenty per cent." }, new SkillFileBody { Path = "scripts/total.py", Remove = true }],
        }, Ct);
        var same = await skills.ImportAsync(SkillFolders.Folder(rates: "Twenty per cent.", script: false), Ct);

        saved.Value.Version.Number.Should().Be(2);
        saved.Value.Version.HasScripts.Should().BeFalse();
        same.Value.Created.Should().BeFalse();
        same.Value.Version.Version.Should().Be(saved.Value.Version.Version);
        (await skills.SaveAsync("refund-rules", new SkillVersionBody
        {
            BasedOn = 1,
            Files = [new SkillFileBody { Path = "SKILL.md", Text = SkillFolders.Document.Replace("name: refund-rules", "name: other", StringComparison.Ordinal) }],
        }, Ct)).Error!.Fields.Single().Field.Should().Be("frontMatter.name");
    }

    [Fact]
    public async Task A_grant_of_editor_lets_a_builder_save_a_version_and_a_grant_of_owner_delete_the_skill_with_its_grants()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        var permissions = new Workspaces.Permissions.PermissionService(rig.Source, rig.Context,
            new Workspaces.Members.MembershipReader(rig.Source, new Workspaces.Members.WorkspaceSettings(), TimeProvider.System));
        var skills = new SkillService(rig.Source, rig.Context, rig.Audit, TimeProvider.System, permissions);
        var bea = Guid.NewGuid();
        var save = new SkillVersionBody { BasedOn = 1, Files = [new SkillFileBody { Path = "references/rates.md", Text = "Twelve per cent." }] };
        Guid skill;
        using (CatalogueRig.As(WorkspaceRole.Admin))
        {
            skill = (await skills.ImportAsync(SkillFolders.Folder(), Ct)).Value.Skill.Id;
        }

        using (WorkspaceContext.Begin(new Principal(CatalogueRig.Acme, $"user:{bea:D}", PrincipalKind.User), WorkspaceRole.Builder))
        {
            (await skills.SaveAsync("refund-rules", save, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "a builder holds no grant on it");
            (await skills.SaveAsync("no-such-skill", save, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "nor is told whether a skill is there");
        }

        await GrantAsync(rig, skill, bea, "editor");
        using (WorkspaceContext.Begin(new Principal(CatalogueRig.Acme, $"user:{bea:D}", PrincipalKind.User), WorkspaceRole.Builder))
        {
            (await skills.SaveAsync("refund-rules", save, Ct)).Value.Version.Number.Should().Be(2);
            (await skills.DeleteVersionAsync("refund-rules", 1, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "an editor does not delete");
            (await skills.DeleteAsync("refund-rules", Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
            (await skills.ImportAsync(SkillFolders.Folder(rates: "Nine per cent."), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "importing is an administrator's");
        }

        await GrantAsync(rig, skill, bea, "owner");
        using (WorkspaceContext.Begin(new Principal(CatalogueRig.Acme, $"user:{bea:D}", PrincipalKind.User), WorkspaceRole.Builder))
        {
            (await skills.DeleteAsync("refund-rules", Ct)).IsSuccess.Should().BeTrue();
        }

        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', false); SELECT count(*) FROM prism_studio.resource_grants WHERE resource_kind = 'skill'", connection);
        await using var reader = await count.ExecuteReaderAsync(Ct);
        await reader.NextResultAsync(Ct);
        await reader.ReadAsync(Ct);
        reader.GetInt64(0).Should().Be(0, "a deleted skill's grants go with it");
    }

    private static async Task GrantAsync(CatalogueRig rig, Guid skill, Guid user, string role)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var grant = new NpgsqlCommand("""
            SELECT set_config('prism.system_scope', 'on', false);
            INSERT INTO prism_studio.resource_grants (id, workspace_id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at)
            VALUES (gen_random_uuid(), 'acme', 'skill', @skill, 'user', @user, @role, 'user:admin', now())
            ON CONFLICT (workspace_id, resource_kind, resource_id, principal_kind, principal_id) DO UPDATE SET role = EXCLUDED.role
            """, connection);
        grant.Parameters.AddWithValue("skill", skill.ToString("D"));
        grant.Parameters.AddWithValue("user", user);
        grant.Parameters.AddWithValue("role", role);
        await grant.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Only_an_administrator_imports_and_a_member_reads()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        var skills = Service(rig);
        using (CatalogueRig.As(WorkspaceRole.Builder))
        {
            (await skills.ImportAsync(SkillFolders.Folder(), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }

        using (CatalogueRig.As(WorkspaceRole.Admin))
        {
            (await skills.ImportAsync(SkillFolders.Folder(), Ct)).IsSuccess.Should().BeTrue();
        }

        using (CatalogueRig.As(WorkspaceRole.Viewer))
        {
            (await skills.ListAsync(Ct)).Value.Items.Should().ContainSingle().Which.Files.Should().Equal("SKILL.md", "references/rates.md", "scripts/total.py");
            (await skills.DeleteAsync("refund-rules", Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }
    }
}

/// <summary>T8.4: blobs: two skills that share a file store it once; a deleted version releases its blobs when nothing else refers to them; a version
/// a live design version pins is not deleted.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class BlobTests(PostgreSqlFixture postgres)
{
    private const string Shared = "The rates every skill of the shop reads.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static List<SkillUploadFile> Other() =>
        [SkillFolders.File("SKILL.md", "---\nname: returns\ndescription: Handles returns.\n---\nBody.\n"), SkillFolders.File("rates.md", Shared)];

    [Fact]
    public async Task Two_skills_that_share_a_file_store_it_once_and_a_deleted_version_releases_what_nothing_else_refers_to()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var skills = SkillImportTests.Service(rig);
        var refunds = (await skills.ImportAsync(SkillFolders.Folder(rates: Shared), Ct)).Value.Version;
        var refundsAgain = (await skills.ImportAsync(SkillFolders.Folder(rates: Shared, script: false), Ct)).Value.Version;
        await skills.ImportAsync(Other(), Ct);

        (await BlobAsync(rig, Hash(Shared))).Should().Be(3, "one row, referred to by two versions of one skill and one of another");
        (await BlobAsync(rig, Hash("print(42)"))).Should().Be(1);
        (await BlobAsync(rig, refunds.Version)).Should().Be(1, "a version's list is a blob too, whose hash is the version");

        (await skills.DeleteVersionAsync("refund-rules", 1, Ct)).IsSuccess.Should().BeTrue();

        (await BlobAsync(rig, Hash(Shared))).Should().Be(2);
        (await BlobAsync(rig, Hash("print(42)"))).Should().BeNull("only the deleted version had the script");
        (await BlobAsync(rig, refunds.Version)).Should().BeNull();
        (await skills.GetAsync("refund-rules", Ct)).Value.Should().Match<SkillView>(s => s.LatestVersion == 2 && s.Version == refundsAgain.Version);

        (await skills.DeleteAsync("refund-rules", Ct)).IsSuccess.Should().BeTrue();
        (await BlobAsync(rig, Hash(Shared))).Should().Be(1, "the other skill still refers to it");
        (await skills.DeleteVersionAsync("returns", 1, Ct)).IsSuccess.Should().BeTrue();
        (await BlobAsync(rig, Hash(Shared))).Should().BeNull();
        (await skills.ListAsync(Ct)).Value.Items.Should().BeEmpty("deleting a skill's last version deletes the skill");
    }

    [Fact]
    public async Task A_version_that_a_live_design_version_pins_is_not_deleted()
    {
        await using var rig = await CatalogueRig.CreateAsync(postgres);
        using var _ = CatalogueRig.As(WorkspaceRole.Admin);
        var skills = SkillImportTests.Service(rig);
        var pinned = (await skills.ImportAsync(SkillFolders.Folder(), Ct)).Value.Version;
        await skills.ImportAsync(SkillFolders.Folder(rates: "Other."), Ct);
        await PinAsync(rig, "refund-rules", pinned.Version);

        var version = await skills.DeleteVersionAsync("refund-rules", 1, Ct);
        var skill = await skills.DeleteAsync("refund-rules", Ct);

        version.Error!.Code.Should().Be(StudioErrors.CatalogueInUse);
        version.Error.Details["versions"].Should().Be("support/triage@1");
        skill.Error!.Code.Should().Be(StudioErrors.CatalogueInUse);
        (await skills.DeleteVersionAsync("refund-rules", 2, Ct)).IsSuccess.Should().BeTrue("no live version pins the second");
    }

    private static async Task<int?> BlobAsync(CatalogueRig rig, string hash)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync();
        await using var read = new NpgsqlCommand("SELECT reference_count FROM prism_studio.blobs WHERE workspace_id = 'acme' AND hash = @h", connection);
        read.Parameters.AddWithValue("h", hash);
        return await read.ExecuteScalarAsync() as int?;
    }

    private static async Task PinAsync(CatalogueRig rig, string skill, string version)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by)
            VALUES ('00000000-0000-7000-8000-000000000001', 'acme', 'support', 'Support', gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, latest_version, owner_user_id, created_at, updated_at, updated_by)
            VALUES ('00000000-0000-7000-8000-000000000002', 'acme', '00000000-0000-7000-8000-000000000001', 'agent', 'triage', 'Triage', 1, gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
            VALUES (gen_random_uuid(), 'acme', '00000000-0000-7000-8000-000000000002', 1, '{}', 'h', jsonb_build_object('skills', jsonb_build_object(@skill, @version)), '[]', 1, 'test', gen_random_uuid(), now());
            """, connection);
        insert.Parameters.AddWithValue("skill", skill);
        insert.Parameters.AddWithValue("version", version);
        await insert.ExecuteNonQueryAsync();
    }
}
