using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>Skill spaces as the tests make them: files uploaded to a folder of the file manager, then a space over it.</summary>
internal static class SkillSeeds
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static string Skill(string name, string description, string body = "Follow these steps.") =>
        $"---\nname: {name}\ndescription: {description}\n---\n{body}\n";

    /// <summary>A new folder with the files given, by their paths under it; its id.</summary>
    public static async Task<string> FolderAsync(PrismRagClient client, IEnumerable<(string Path, string Text)> files)
    {
        var (status, folder, _) = await AgentsHost.SendAsync(client, HttpMethod.Post, "api/v1/folders", new { name = $"skills-{IdFactory.System.NewGuid():N}" });
        status.Should().Be(HttpStatusCode.Created, folder.ToString());
        var id = folder.GetProperty("id").GetString()!;
        await UploadAsync(client, id, files);
        return id;
    }

    public static async Task UploadAsync(PrismRagClient client, string folder, IEnumerable<(string Path, string Text)> files)
    {
        using var body = new MultipartFormDataContent();
        foreach (var (path, text) in files)
        {
            body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "files", path);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/files?folderId={folder}", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
    }

    public static async Task<JsonElement> SpaceAsync(PrismRagClient client, string folder, string? name = null)
    {
        var (status, space, _) = await AgentsHost.SendAsync(client, HttpMethod.Post, "api/v1/skill-spaces", new { name = name ?? $"Space {IdFactory.System.NewGuid():N}", folderId = folder, description = "Skills of the team." });
        status.Should().Be(HttpStatusCode.Created, space.ToString());
        return space;
    }
}

/// <summary>
/// The indexing of a skill space (FR-TOOL-030): every <c>SKILL.md</c> under the folder is a skill, with the files beside
/// it as its resources and scripts; what cannot be taken is reported file by file; indexing again follows the folder.
/// </summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class SkillIndexerTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_space__indexes_each_skill_folder__with_its_resources_and_scripts__and_reports_what_it_cannot_take()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner,
        [
            ("pdf-forms/SKILL.md", SkillSeeds.Skill("pdf-forms", "Fills PDF forms. Use it for any form to fill.", "# Forms\nRead the form first.")),
            ("pdf-forms/reference.md", "Field names are case-sensitive."),
            ("pdf-forms/fields/schema.json", "{}"),
            ("pdf-forms/scripts/fill.py", "print('filled')"),
            ("pdf-forms/logo.png", "not really a picture"),
            ("pdf-forms/signing/SKILL.md", SkillSeeds.Skill("pdf-signing", "Signs PDF documents.")),
            ("pdf-forms/signing/sign.js", "console.log('signed')"),
            ("broken/SKILL.md", "No front matter at all."),
            ("Upper/SKILL.md", SkillSeeds.Skill("Upper", "A name in capitals.")),
            ("zz-again/SKILL.md", SkillSeeds.Skill("pdf-forms", "The same name again: the first in path order keeps it.")),
            ("notes.txt", "Not in any skill."),
        ]);

        var space = await SkillSeeds.SpaceAsync(owner, folder);
        var id = space.GetProperty("id").GetString();
        var (_, skills, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{id}/skills");
        var (status, detail, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{id}/skills/pdf-forms");

        space.GetProperty("skillCount").GetInt32().Should().Be(2);
        space.GetProperty("indexedAt").GetString().Should().NotBeNullOrEmpty();
        skills.EnumerateArray().Select(skill => skill.GetProperty("name").GetString()).Should().Equal("pdf-forms", "pdf-signing");
        var forms = skills[0];
        forms.GetProperty("folder").GetString().Should().Be("pdf-forms", skills.ToString());
        forms.GetProperty("resources").EnumerateArray().Select(item => item.GetString()).Should().BeEquivalentTo("reference.md", "fields/schema.json");
        forms.GetProperty("scripts").EnumerateArray().Select(item => item.GetString()).Should().Equal("scripts/fill.py");
        skills[1].GetProperty("scripts").EnumerateArray().Select(item => item.GetString()).Should().Equal("sign.js");
        status.Should().Be(HttpStatusCode.OK);
        detail.GetProperty("instructions").GetString().Should().Be("# Forms\nRead the form first.");
        var issues = space.GetProperty("issues").EnumerateArray().Select(issue => issue.GetProperty("path").GetString()).ToList();
        issues.Should().BeEquivalentTo("pdf-forms/logo.png", "broken/SKILL.md", "Upper/SKILL.md", "zz-again/SKILL.md");
    }

    [Fact]
    public async Task What_the_index_cannot_take__is_reported_with_why__and_a_skill_at_the_root_keeps_its_license_and_compatibility()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner,
        [
            ("SKILL.md", "---\nname: root-skill\ndescription: Lives at the root of the folder.\nlicense: MIT\ncompatibility: python3\n---\nDo it.\n"),
            ("notes.md", "Read me."),
            ("picture.png", "not really a picture"),
            ("huge.txt", new string('h', (1024 * 1024) + 1)),
            ("large/SKILL.md", SkillSeeds.Skill("large-skill", "Too long to read.", new string('l', 256 * 1024))),
            ("nameless/SKILL.md", SkillSeeds.Skill("Not A Name", "Its name breaks the rules.")),
            ("silent/SKILL.md", "---\nname: silent-skill\n---\nNo description.\n"),
            ("twin/SKILL.md", SkillSeeds.Skill("root-skill", "The root's name again.")),
            ("plain/SKILL.md", "---\nname: plain-skill\ndescription: Gives its license and compatibility empty.\nlicense:\ncompatibility:\n---\nFollow these steps.\n"),
        ]);

        var space = await SkillSeeds.SpaceAsync(owner, folder);
        var id = space.GetProperty("id").GetString();
        var (_, root, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{id}/skills/root-skill");
        var (_, plain, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{id}/skills/plain-skill");

        var issues = space.GetProperty("issues").EnumerateArray().ToDictionary(issue => issue.GetProperty("path").GetString()!, issue => issue.GetProperty("message").GetString()!);
        issues.Keys.Should().BeEquivalentTo("picture.png", "huge.txt", "large/SKILL.md", "nameless/SKILL.md", "silent/SKILL.md", "twin/SKILL.md");
        issues["picture.png"].Should().Be("The file is neither a text resource nor a Python or JavaScript script, so an agent cannot use it.");
        issues["huge.txt"].Should().Be("A file of a skill has at most 1 MiB.");
        issues["large/SKILL.md"].Should().Be("A SKILL.md has at most 256 KiB.");
        issues["nameless/SKILL.md"].Should().StartWith("The front matter's name is not valid: ");
        issues["silent/SKILL.md"].Should().StartWith("The front matter's description is not valid: ");
        issues["twin/SKILL.md"].Should().Be("Another skill of the space is named 'root-skill'.");
        space.GetProperty("skillCount").GetInt32().Should().Be(2);
        root.GetProperty("folder").GetString().Should().BeEmpty();
        root.GetProperty("resources").EnumerateArray().Select(item => item.GetString()).Should().Equal("notes.md");
        root.GetProperty("license").GetString().Should().Be("MIT");
        root.GetProperty("compatibility").GetString().Should().Be("python3");
        root.GetProperty("instructions").GetString().Should().Be("Do it.");
        plain.GetProperty("resources").GetArrayLength().Should().Be(0);
        plain.GetProperty("license").ValueKind.Should().Be(JsonValueKind.Null);
        plain.GetProperty("compatibility").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Indexing_again__follows_the_folder__and_a_space_is_renamed_described_and_deleted()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner, [("tidy/SKILL.md", SkillSeeds.Skill("csv-tidy", "Tidies CSV files."))]);
        var space = await SkillSeeds.SpaceAsync(owner, folder);
        var id = space.GetProperty("id").GetString();

        await SkillSeeds.UploadAsync(owner, folder, [("chart/SKILL.md", SkillSeeds.Skill("csv-chart", "Charts CSV files."))]);
        var (reindexed, again, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/skill-spaces/{id}:reindex");
        var (renamed, changed, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/skill-spaces/{id}", new { name = $"Renamed {IdFactory.System.NewGuid():N}", description = string.Empty });
        var (_, listed, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/skill-spaces");
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/skill-spaces/{id}");
        var (gone, goneBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{id}/skills");

        reindexed.Should().Be(HttpStatusCode.OK);
        again.GetProperty("skillCount").GetInt32().Should().Be(2);
        renamed.Should().Be(HttpStatusCode.OK);
        changed.GetProperty("name").GetString().Should().StartWith("Renamed");
        changed.TryGetProperty("description", out var description).Should().BeTrue();
        description.ValueKind.Should().Be(JsonValueKind.Null);
        listed.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(id);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
        goneBody.GetProperty("code").GetString().Should().Be("skill_space.not_found");
    }

    [Fact]
    public async Task A_space__needs_a_folder_of_the_workspace__a_name_of_its_own__and_an_editor()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner, [("a/SKILL.md", SkillSeeds.Skill("alpha", "Does alpha."))]);
        var name = $"Taken {IdFactory.System.NewGuid():N}";
        await SkillSeeds.SpaceAsync(owner, folder, name);
        using var viewer = await fixture.MemberAsync("viewer");

        var (missing, missingBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/skill-spaces", new { name = "No folder", folderId = IdFactory.System.NewGuid() });
        var (taken, takenBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/skill-spaces", new { name, folderId = folder });
        var (blank, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/skill-spaces", new { name = " ", folderId = folder });
        var (byViewer, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Post, "api/v1/skill-spaces", new { name = "Viewer's", folderId = folder });
        var (unknownSkill, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skill-spaces/{IdFactory.System.NewGuid()}/skills/alpha");
        var (readable, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/skill-spaces");

        missing.Should().Be(HttpStatusCode.BadRequest);
        missingBody.GetProperty("code").GetString().Should().Be("skill_space.invalid");
        taken.Should().Be(HttpStatusCode.Conflict);
        takenBody.GetProperty("code").GetString().Should().Be("skill_space.name_taken");
        blank.Should().Be(HttpStatusCode.BadRequest);
        byViewer.Should().Be(HttpStatusCode.Forbidden);
        unknownSkill.Should().Be(HttpStatusCode.NotFound);
        readable.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_space_s_name_and_description__may_be_as_long_as_their_limits__and_it_may_keep_its_name__but_not_take_another_s()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner, [("a/SKILL.md", SkillSeeds.Skill("alpha", "Does alpha."))]);
        var marker = IdFactory.System.NewGuid().ToString("N");
        var longest = marker + new string('n', 100 - marker.Length);
        var other = (await SkillSeeds.SpaceAsync(owner, folder)).GetProperty("name").GetString();

        var (created, space, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/skill-spaces", new { name = longest, folderId = folder, description = new string('d', 1000) });
        var (tooLong, tooLongBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/skill-spaces", new { name = longest + "n", folderId = folder, description = new string('d', 1001) });
        var id = space.GetProperty("id").GetString();
        var (kept, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/skill-spaces/{id}", new { name = longest, description = "Described again." });
        var (taken, takenBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/skill-spaces/{id}", new { name = other });
        var (blank, blankBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/skill-spaces/{id}", new { name = " ", description = new string('d', 1001) });
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/skill-spaces/{IdFactory.System.NewGuid()}", new { name = "Anything" });
        var (_, after, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/skill-spaces");

        created.Should().Be(HttpStatusCode.Created);
        tooLong.Should().Be(HttpStatusCode.BadRequest);
        tooLongBody.GetProperty("errors").GetProperty("name")[0].GetString().Should().Be("A name has 1 to 100 characters.");
        tooLongBody.GetProperty("errors").GetProperty("description")[0].GetString().Should().Be("A description has at most 1000 characters.");
        kept.Should().Be(HttpStatusCode.OK);
        taken.Should().Be(HttpStatusCode.Conflict);
        takenBody.GetProperty("code").GetString().Should().Be("skill_space.name_taken");
        blank.Should().Be(HttpStatusCode.BadRequest);
        blankBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo("name", "description");
        missing.Should().Be(HttpStatusCode.NotFound);
        after.EnumerateArray().Single(item => item.GetProperty("id").GetString() == id).GetProperty("description").GetString().Should().Be("Described again.");
    }

    [Fact]
    public async Task A_canvas_naming_a_skill_space_that_is_not_the_workspace_s__fails_its_checklist()
    {
        using var owner = await fixture.OwnerAsync();
        var folder = await SkillSeeds.FolderAsync(owner, [("a/SKILL.md", SkillSeeds.Skill("alpha", "Does alpha."))]);
        var space = (await SkillSeeds.SpaceAsync(owner, folder)).GetProperty("id").GetString();
        var unknown = IdFactory.System.NewGuid().ToString();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        var canvas = RunCanvases.Of([RunCanvases.Begin(), RunCanvases.Node("agent", StubAgentNodeFactory.TypeId, new { skillSpaces = new[] { space, unknown } })], [RunCanvases.Edge("begin", "agent")]);
        await AgentsHost.SaveDraftAsync(owner, agent, canvas);

        var (_, checklist, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:validate");

        var codes = checklist.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("code").GetString(), item.GetProperty("message").GetString())).ToList();
        codes.Where(item => item.Item1 == "canvas.skill_space_missing").Should().ContainSingle().Which.Item2.Should().Contain(unknown);
    }
}

/// <summary>The search of skills (FR-TOOL-030): by the words of their names, descriptions and folders, in all spaces or some.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class SkillSearchTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_search__ranks_the_skills_whose_names_hold_the_words_first__and_keeps_to_the_spaces_named()
    {
        using var owner = await fixture.OwnerAsync();
        var marker = IdFactory.System.NewGuid().ToString("N")[..8];
        var documents = await SkillSeeds.FolderAsync(owner,
        [
            ("forms/SKILL.md", SkillSeeds.Skill($"pdf-forms-{marker}", "Fills forms in PDF documents.")),
            ("sign/SKILL.md", SkillSeeds.Skill($"signing-{marker}", "Signs documents, PDF ones among them.")),
        ]);
        var data = await SkillSeeds.FolderAsync(owner, [("csv/SKILL.md", SkillSeeds.Skill($"csv-tidy-{marker}", "Tidies CSV tables."))]);
        var first = (await SkillSeeds.SpaceAsync(owner, documents)).GetProperty("id").GetString();
        var second = (await SkillSeeds.SpaceAsync(owner, data)).GetProperty("id").GetString();

        var (status, hits, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q=pdf%20{marker}");
        var (_, tables, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q=tables%20{marker}&spaceId={second}");
        var (_, scoped, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q=tables%20{marker}&spaceId={first}");
        var (_, one, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q={marker}&top=1");

        status.Should().Be(HttpStatusCode.OK);
        var names = hits.EnumerateArray().Select(hit => hit.GetProperty("name").GetString()).ToList();
        names.Should().StartWith($"pdf-forms-{marker}").And.Contain($"signing-{marker}");
        hits[0].GetProperty("spaceId").GetString().Should().Be(first);
        hits[0].GetProperty("score").GetDouble().Should().BeGreaterThan(hits[1].GetProperty("score").GetDouble());
        tables.EnumerateArray().Select(hit => hit.GetProperty("name").GetString()).Should().Equal($"csv-tidy-{marker}");
        scoped.EnumerateArray().Select(hit => hit.GetProperty("name").GetString()).Should().NotContain($"csv-tidy-{marker}");
        one.GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_search_without_words__or_asking_for_too_many_hits__is_refused()
    {
        using var owner = await fixture.OwnerAsync();

        var (empty, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/skills/search?q=%20%21");
        var (tooMany, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/skills/search?q=pdf&top=51");

        empty.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("code").GetString().Should().Be("skill_space.invalid");
        body.GetProperty("errors").GetProperty("q")[0].GetString().Should().Be("Give the words to search for.");
        tooMany.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_search__asks_for_1_to_50_hits__ties_go_by_name__and_a_skill_without_the_words_is_no_hit()
    {
        using var owner = await fixture.OwnerAsync();
        var marker = IdFactory.System.NewGuid().ToString("N")[..8];
        var folder = await SkillSeeds.FolderAsync(owner,
        [
            ("b/SKILL.md", SkillSeeds.Skill($"bravo-{marker}", "Second by name.")),
            ("a/SKILL.md", SkillSeeds.Skill($"alpha-{marker}", "First by name.")),
            ("c/SKILL.md", SkillSeeds.Skill("unrelated", "Holds none of the words.")),
        ]);
        var space = (await SkillSeeds.SpaceAsync(owner, folder)).GetProperty("id").GetString();

        var (most, hits, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q={marker}&spaceId={space}&top=50");
        var (none, noneBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/skills/search?q={marker}&top=0");

        most.Should().Be(HttpStatusCode.OK);
        hits.EnumerateArray().Select(hit => hit.GetProperty("name").GetString()).Should().Equal($"alpha-{marker}", $"bravo-{marker}");
        none.Should().Be(HttpStatusCode.BadRequest);
        noneBody.GetProperty("errors").GetProperty("top")[0].GetString().Should().Be("Ask for 1 to 50 hits.");
    }
}
