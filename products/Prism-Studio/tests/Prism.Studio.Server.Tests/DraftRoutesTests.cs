using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T5.6: solutions, designs and drafts. A draft is saved as it is edited, two people cannot silently overwrite each other, and the
/// server's findings for a draft are known by hash (L09, sections 2.1, 2.2 and 5).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DraftRoutesTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Agent(string instructions) => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        settings = new { },
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions, model = "default" } },
            new { id = "orders", type = "tool", config = new { tool = "orders-lookup" } },
            new { id = "pii", type = "guardrail", config = new { guardrail = "pii-mask", stage = "input" } },
        },
        edges = new object[] { new { from = "orders", to = "agent" }, new { from = "pii", to = "agent" } },
        layout = new { agent = new { x = 0, y = 0 } },
    };

    private static async Task<(Browser Builder, Guid Id)> BuilderAsync(ServerRig rig, string name = "Ada")
    {
        var (browser, id) = await SignUpAsync(rig, name);
        await MemberAsync(rig, id, "builder");
        return (browser, id);
    }

    private static async Task<string> DesignAsync(Browser builder, string solution = "support", string design = "helper", string kind = "agent")
    {
        var (made, body) = await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = solution, name = "Support" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, body.ToString());
        var (created, view) = await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/{solution}/designs", new { slug = design, name = "Helper", kind });
        created.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        return $"{Acme}/solutions/{solution}/designs/{design}";
    }

    [Fact]
    public async Task A_builder_creates_a_solution_draws_an_agent_with_a_tool_and_a_guardrail_and_finds_the_change_again()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder);

        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        draft.GetProperty("revision").GetInt64().Should().Be(1);
        draft.GetProperty("kind").GetString().Should().Be("agent");
        draft.GetProperty("document").GetProperty("nodes").GetArrayLength().Should().Be(0);
        var (saved, result) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document = Agent("Help customers.") });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, result.ToString());
        result.GetProperty("revision").GetInt64().Should().Be(2);

        // The tool is the catalogue's (T8.2): until an administrator registers it, the checklist says it does not exist (CNV-503).
        var (missing, findings) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = result.GetProperty("documentHash").GetString() });
        missing.StatusCode.Should().Be(HttpStatusCode.OK, findings.ToString());
        findings.GetProperty("findings").EnumerateArray().Should().ContainSingle(f => f.GetProperty("code").GetString() == "CNV-503");
        var (registered, tool) = await rig.SendAsync(HttpMethod.Post, "tools", ServerRig.Admin, new { slug = "orders-lookup", request = new { method = "GET", url = "https://orders.example/orders" } });
        registered.StatusCode.Should().Be(HttpStatusCode.Created, tool.ToString());

        // The checklist is empty: no finding of passes 1 to 6 for an agent with a tool and a guardrail.
        var (validated, checklist) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = result.GetProperty("documentHash").GetString() });
        validated.StatusCode.Should().Be(HttpStatusCode.OK, checklist.ToString());
        checklist.GetProperty("forHash").GetString().Should().Be(result.GetProperty("documentHash").GetString());
        checklist.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("severity").GetString() == "error").Should().BeEmpty(checklist.ToString());

        // The browser closes in mid-edit; the draft is there when it opens again, with the findings for its hash.
        var (_, again) = await (await SignInAsync(rig, await EmailAsync(rig, builder))).Browser.SendAsync(HttpMethod.Get, $"{design}/draft");
        again.GetProperty("revision").GetInt64().Should().Be(2);
        again.GetProperty("document").GetProperty("nodes").GetArrayLength().Should().Be(3);
        again.GetProperty("documentHash").GetString().Should().Be(result.GetProperty("documentHash").GetString());
        again.GetProperty("findings").GetProperty("forHash").GetString().Should().Be(result.GetProperty("documentHash").GetString());

        var (_, solutions) = await builder.SendAsync(HttpMethod.Get, $"{Acme}/solutions");
        solutions.GetProperty("items").EnumerateArray().Single().GetProperty("designs").GetInt32().Should().Be(1);
        var (_, designs) = await builder.SendAsync(HttpMethod.Get, $"{Acme}/solutions/support/designs");
        designs.GetProperty("items")[0].GetProperty("draftRevision").GetInt64().Should().Be(2);
    }

    [Fact]
    public async Task A_save_on_an_old_base_is_refused_with_the_current_draft_and_of_two_concurrent_saves_exactly_one_wins()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder);
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var baseHash = draft.GetProperty("documentHash").GetString();

        var first = builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent("One.") });
        var second = builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent("Two.") });
        var answers = await Task.WhenAll(first, second);

        answers.Select(a => a.Response.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        var conflict = answers.Single(a => a.Response.StatusCode == HttpStatusCode.Conflict).Body;
        conflict.GetProperty("code").GetString().Should().Be("studio.design.draft_changed");
        conflict.GetProperty("current").GetProperty("revision").GetInt64().Should().Be(2, "the conflict answers the draft as it is");
        var (stale, _) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent("Three.") });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var (unreadable, problem) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = new { schemaVersion = "9.0", kind = "agent", nodes = Array.Empty<object>(), edges = Array.Empty<object>() } });
        unreadable.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().Should().Be("studio.design.unreadable");
        var (wrongKind, _) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = new { schemaVersion = "2.0", kind = "flow", nodes = Array.Empty<object>(), edges = Array.Empty<object>() } });
        wrongKind.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var huge = new string('x', 2_200_000);
        var (tooLarge, _) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent(huge) });
        tooLarge.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task A_second_person_reads_and_cannot_save_while_the_lock_is_held_an_expired_lock_is_taken_and_the_events_report_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _) = await BuilderAsync(rig, "Ada");
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        await MemberAsync(rig, beaId, "admin");
        var design = await DesignAsync(ada);
        var (_, draft) = await ada.SendAsync(HttpMethod.Get, $"{design}/draft");
        var baseHash = draft.GetProperty("documentHash").GetString();

        using var stream = await rig.Client.SendAsync(Streaming(rig, ada, $"{design}/draft/events"), HttpCompletionOption.ResponseHeadersRead, Ct);
        var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(Ct));

        var (locked, lockView) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { });
        locked.StatusCode.Should().Be(HttpStatusCode.OK, lockView.ToString());
        lockView.GetProperty("mine").GetBoolean().Should().BeTrue();
        var (_, seen) = await bea.SendAsync(HttpMethod.Get, $"{design}/draft");
        seen.GetProperty("lock").GetProperty("mine").GetBoolean().Should().BeFalse("Bea reads the draft and sees Ada's lock");
        seen.GetProperty("lock").GetProperty("holder").GetProperty("name").GetString().Should().Be("Ada");
        (await bea.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent("Bea's.") })).Response.StatusCode.Should().Be((HttpStatusCode)423);
        (await bea.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be((HttpStatusCode)423);

        var (savedByAda, saved) = await ada.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash, document = Agent("Ada's.") });
        savedByAda.StatusCode.Should().Be(HttpStatusCode.OK);

        // The lock expires; the next person takes it.
        await ExecuteAsync(rig, "UPDATE prism_studio.drafts SET lock_until = now() - interval '1 minute'");
        var (taken, mine) = await bea.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { });
        taken.StatusCode.Should().Be(HttpStatusCode.OK, mine.ToString());
        (await ada.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = saved.GetProperty("documentHash").GetString(), document = Agent("Ada again.") })).Response.StatusCode.Should().Be((HttpStatusCode)423);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { takeOver = true })).Response.StatusCode.Should().Be((HttpStatusCode)423, "only an administrator takes a lock over");
        (await bea.SendAsync(HttpMethod.Post, $"{design}/draft:unlock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await bea.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { takeOver = true })).Response.StatusCode.Should().Be(HttpStatusCode.OK, "an administrator takes a live lock over");

        var events = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (events.Count(e => e.StartsWith("event: draft.locked", StringComparison.Ordinal)) < 4 && await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                events.Add(line);
            }
        }

        events.Should().ContainInOrder("event: draft.locked", "event: draft.saved", "event: draft.locked", "event: draft.unlocked", "event: draft.locked");
    }

    [Fact]
    public async Task A_stored_1_0_draft_is_answered_as_2_0_and_written_back_at_the_next_save_with_its_pending_designs()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder, design: "triage", kind: "flow");
        var old = """
            {"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin"},{"id":"crew","type":"multi-agent","name":"Crew","config":{"mode":"sequential","agents":["Drafter"]}}],"edges":[{"from":"begin","to":"crew"}]}
            """;
        await ExecuteAsync(rig, "UPDATE prism_studio.drafts SET document = @d::jsonb", ("d", old));

        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        draft.GetProperty("upgradedFrom").GetString().Should().Be("1.0");
        draft.GetProperty("document").GetProperty("schemaVersion").GetString().Should().Be("2.0");
        draft.GetProperty("document").GetProperty("kind").GetString().Should().Be("flow");

        var document = JsonNode.Parse(draft.GetProperty("document").GetRawText())!;
        var (saved, result) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document = JsonSerializer.Deserialize<JsonElement>(document.ToJsonString()) });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, result.ToString());
        var (_, after) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        after.TryGetProperty("upgradedFrom", out var from).Should().Be(from.ValueKind == JsonValueKind.String, "the draft is stored as 2.0 now");
        after.GetProperty("document").GetProperty("nodes")[1].GetProperty("type").GetString().Should().Be("team");

        // A 1.0 document saved as it is upgraded in the same save, and the designs it needs are created in the solution.
        var (savedOld, _) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = result.GetProperty("documentHash").GetString(), document = JsonSerializer.Deserialize<JsonElement>(old) });
        savedOld.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, designs) = await builder.SendAsync(HttpMethod.Get, $"{Acme}/solutions/support/designs");
        designs.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("slug").GetString()).Should().Contain(["crew-team", "drafter"]);
    }

    [Fact]
    public async Task A_save_that_was_acknowledged_is_read_back_after_the_host_is_killed()
    {
        var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var email = await EmailAsync(rig, builder);
        var design = await DesignAsync(builder);
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var (saved, result) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document = Agent("Kept.") });
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        await rig.DisposeAsync();

        await using var reopened = await rig.ReopenAsync();
        var (again, _) = await SignInAsync(reopened, email);
        var (_, read) = await again.SendAsync(HttpMethod.Get, $"{design}/draft");

        read.GetProperty("documentHash").GetString().Should().Be(result.GetProperty("documentHash").GetString());
        read.GetProperty("document").GetProperty("nodes")[0].GetProperty("config").GetProperty("instructions").GetString().Should().Be("Kept.");
    }

    [Fact]
    public async Task Solutions_and_designs_are_named_renamed_deleted_and_hidden_from_who_may_not_read_them()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _) = await BuilderAsync(rig, "Ada");
        var (cid, _) = await BuilderAsync(rig, "Cid");
        var (viewer, viewerId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, viewerId, "viewer");
        var design = await DesignAsync(ada);

        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "support", name = "Again" })).Body.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("taken");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "Bad--Slug", name = "x" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (generated, made) = await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { name = "Customer Care 2027!" });
        generated.StatusCode.Should().Be(HttpStatusCode.Created);
        made.GetProperty("slug").GetString().Should().Be("customer-care-2027");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { name = "x", kind = "robot" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await cid.SendAsync(HttpMethod.Get, $"{Acme}/solutions/support")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a private solution is its owner's");
        (await cid.SendAsync(HttpMethod.Get, $"{design}/draft")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await viewer.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { name = "Mine" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await cid.SendAsync(HttpMethod.Get, $"{Acme}/solutions")).Body.GetProperty("items").GetArrayLength().Should().Be(0);

        var (renamed, view) = await ada.SendAsync(HttpMethod.Patch, $"{Acme}/solutions/support", new { name = "Customer support" });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("name").GetString().Should().Be("Customer support");
        (await ada.SendAsync(HttpMethod.Patch, design, new { description = "Answers." })).Body.GetProperty("description").GetString().Should().Be("Answers.");
        (await ada.SendAsync(HttpMethod.Delete, design)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ada.SendAsync(HttpMethod.Get, design)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ada.SendAsync(HttpMethod.Delete, $"{Acme}/solutions/support")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ada.SendAsync(HttpMethod.Get, $"{Acme}/solutions/support")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var (history, page) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/solutions/customer-care-2027/designs");
        history.StatusCode.Should().Be(HttpStatusCode.OK);
        page.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_history_keeps_a_save_a_minute()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder);
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var hash = draft.GetProperty("documentHash").GetString();
        for (var i = 0; i < 3; i++)
        {
            var (_, saved) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = hash, document = Agent($"Version {i}.") });
            hash = saved.GetProperty("documentHash").GetString();
        }

        var (_, history) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft/history");
        history.GetProperty("items").GetArrayLength().Should().Be(1, "three saves in a minute are one row");
        history.GetProperty("items")[0].GetProperty("revision").GetInt64().Should().Be(2);
        history.GetProperty("items")[0].GetProperty("updatedBy").GetProperty("name").GetString().Should().Be("Ada");
    }

    [Fact]
    public async Task A_save_of_the_history_is_read_with_its_document_and_restored_by_saving_it_as_the_draft()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder);
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var (_, first) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document = Agent("The first.") });
        var (_, second) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = first.GetProperty("documentHash").GetString(), document = Agent("The second.") });
        var (_, history) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft/history");
        var listed = history.GetProperty("items")[0];
        var revision = listed.GetProperty("revision").GetInt64();
        revision.Should().Be(first.GetProperty("revision").GetInt64(), "the save that crossed the minute is the one kept");

        var (read, save) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft/history/{revision}");

        read.StatusCode.Should().Be(HttpStatusCode.OK, save.ToString());
        save.GetProperty("revision").GetInt64().Should().Be(revision);
        save.GetProperty("documentHash").GetString().Should().Be(first.GetProperty("documentHash").GetString());
        save.GetProperty("documentHash").GetString().Should().Be(listed.GetProperty("documentHash").GetString());
        save.GetProperty("updatedAt").GetDateTimeOffset().Should().Be(listed.GetProperty("updatedAt").GetDateTimeOffset());
        save.GetProperty("updatedBy").GetProperty("name").GetString().Should().Be("Ada");
        save.GetProperty("kind").GetString().Should().Be("agent");
        save.GetProperty("document").GetProperty("nodes")[0].GetProperty("config").GetProperty("instructions").GetString().Should().Be("The first.");
        (save.TryGetProperty("upgradedFrom", out var upgraded) && upgraded.ValueKind != JsonValueKind.Null).Should().BeFalse("a save of the current schema is answered as it was kept");

        // Restored as a version is: its document saved as the draft, against the draft's hash.
        var (restored, saved) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = second.GetProperty("documentHash").GetString(), document = save.GetProperty("document") });
        restored.StatusCode.Should().Be(HttpStatusCode.OK, saved.ToString());
        saved.GetProperty("documentHash").GetString().Should().Be(first.GetProperty("documentHash").GetString());
    }

    [Fact]
    public async Task A_save_the_history_does_not_keep_and_a_design_the_caller_may_not_read_are_not_found()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _) = await BuilderAsync(rig);
        var design = await DesignAsync(builder);
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var (_, first) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document = Agent("The first.") });
        var revision = first.GetProperty("revision").GetInt64();

        var (missing, problem) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft/history/{revision + 40}");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.not_found");
        (await builder.SendAsync(HttpMethod.Get, $"{design}/draft/history/first")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a revision is a number");

        // A private design is hidden from a member it is not shared with, its history with it.
        var (viewer, viewerId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, viewerId, "viewer");
        (await viewer.SendAsync(HttpMethod.Get, $"{design}/draft/history")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await viewer.SendAsync(HttpMethod.Get, $"{design}/draft/history/{revision}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await rig.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{design}/draft/history/{revision}"), Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static HttpRequestMessage Streaming(ServerRig rig, Browser browser, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var cookie in browser.Cookies)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return request;
    }

    private static async Task<string> EmailAsync(ServerRig rig, Browser browser)
    {
        var (_, me) = await browser.SendAsync(HttpMethod.Get, "/api/v1/me");
        return me.GetProperty("email").GetString()!;
    }
}
