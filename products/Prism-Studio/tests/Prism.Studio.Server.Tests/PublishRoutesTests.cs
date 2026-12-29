using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Kernel;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.5: the publication (L04, sections 7 and 11; L09, section 2.3). A draft becomes a version and its artefacts in one transaction or not
/// at all; an unchanged draft answers the latest version; a repeated key answers as it did; the version panel lists, reads, compares and restores.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PublishRoutesTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static object Agent(string instructions, object? model = null) => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions, model = model ?? "default" } } },
        edges = Array.Empty<object>(),
    };

    internal static async Task<(Browser Builder, Guid Id, string Design)> DesignAsync(ServerRig rig, string name = "Ada", string design = "helper", string kind = "agent")
    {
        var (builder, id) = await SignUpAsync(rig, name);
        await MemberAsync(rig, id, "builder");
        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "support", name = "Support" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = design, name = design, kind })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (builder, id, $"{Acme}/solutions/support/designs/{design}");
    }

    internal static async Task<string> SaveAsync(Browser builder, string design, object document)
    {
        var (_, draft) = await builder.SendAsync(HttpMethod.Get, $"{design}/draft");
        var (saved, result) = await builder.SendAsync(HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, result.ToString());
        return result.GetProperty("documentHash").GetString()!;
    }

    private static async Task<long> CountAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string?> TextAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(Ct))?.ToString();
    }

    [Fact]
    public async Task A_draft_is_published_as_a_version_with_its_artefact_and_an_unchanged_draft_answers_that_version()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, design) = await DesignAsync(rig);
        var hash = await SaveAsync(ada, design, Agent("Help customers."));

        var (published, view) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "The first." });

        published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        view.GetProperty("unchanged").GetBoolean().Should().BeFalse();
        view.GetProperty("version").GetProperty("number").GetInt32().Should().Be(1);
        view.GetProperty("version").GetProperty("documentHash").GetString().Should().Be(hash);
        view.GetProperty("version").GetProperty("publishedBy").GetProperty("name").GetString().Should().Be("Ada");
        view.GetProperty("version").GetProperty("notes").GetString().Should().Be("The first.");
        view.GetProperty("entry").GetProperty("kind").GetString().Should().Be("agent");
        view.GetProperty("entry").GetProperty("name").GetString().Should().Be("support--helper");
        view.GetProperty("artefacts").GetArrayLength().Should().Be(1);
        view.GetProperty("pins").GetProperty("models")[0].GetString().Should().Be("default:chat");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts WHERE name = 'support--helper' AND design_version_id IS NOT NULL")).Should().Be(1);
        (await CountAsync(rig, "SELECT latest_version FROM prism_studio.designs WHERE slug = 'helper'")).Should().Be(1);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.design.published'")).Should().Be(1);

        // The audit record says who, the version, the pins and the policy's version.
        var entry = JsonElement.Parse((await TextAsync(rig, "SELECT entry FROM prism_studio.audit_outbox WHERE entry->>'action' = 'studio.design.published'"))!);
        entry.GetProperty("actorId").GetString().Should().Be("user:" + adaId.ToString("D"));
        entry.GetProperty("details").GetProperty("number").GetString().Should().Be("1");
        entry.GetProperty("details").GetProperty("version").GetString().Should().Be(view.GetProperty("version").GetProperty("id").GetString());
        entry.GetProperty("details").GetProperty("pins").GetString().Should().HaveLength(64);
        entry.GetProperty("details").GetProperty("policyVersion").GetString().Should().Be("0");

        var (again, same) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        again.StatusCode.Should().Be(HttpStatusCode.OK, "an unchanged draft answers the latest version");
        same.GetProperty("unchanged").GetBoolean().Should().BeTrue();
        same.GetProperty("version").GetProperty("id").GetString().Should().Be(view.GetProperty("version").GetProperty("id").GetString());
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(1);
    }

    [Fact]
    public async Task Each_step_refuses_with_its_code()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        var (viewer, viewerId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, viewerId, "viewer");
        var hash = await SaveAsync(ada, design, Agent("Help."));

        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await viewer.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a private design is hidden");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs/nobody:publish", new { draftHash = hash })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (stale, changed) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = new string('0', 64) });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        changed.GetProperty("code").GetString().Should().Be("studio.design.draft_changed");
        changed.GetProperty("details").GetProperty("currentHash").GetString().Should().Be(hash);

        var incomplete = await SaveAsync(ada, design, Agent(""));
        var (invalid, findings) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = incomplete });
        invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        findings.GetProperty("code").GetString().Should().Be("studio.design.invalid");
        findings.GetProperty("errors").EnumerateArray().Should().Contain(e => e.GetProperty("field").GetString()!.StartsWith("/nodes/0", StringComparison.Ordinal));

        // A delegate to a design without a version is the validator's (CNV-501); a prompt the catalogue does not have is the resolver's.
        var prompted = await SaveAsync(ada, design, new
        {
            schemaVersion = "2.0",
            kind = "agent",
            nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions = "Help.", model = "default", prompt = "greeting" } } },
            edges = Array.Empty<object>(),
        });
        var (unresolved, reference) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = prompted });
        unresolved.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, reference.ToString());
        reference.GetProperty("code").GetString().Should().Be("studio.publish.unresolved");
        reference.GetProperty("details").GetProperty("kind").GetString().Should().Be("catalogue:prompt");
        reference.GetProperty("details").GetProperty("reason").GetString().Should().Be("missing");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0, "no refusal writes anything");
    }

    [Fact]
    public async Task A_draft_that_breaks_the_policy_is_refused_with_the_rule_and_published_once_the_policy_allows_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { models = new { permittedModels = new[] { "openai/gpt-x" } } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var hash = await SaveAsync(ada, design, Agent("Help.", new { target = "openai/gpt-y" }));

        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("code").GetString()).Should().Contain("CNV-601");

        var (relaxed, _) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { models = new { permittedModels = new[] { "openai/gpt-x", "openai/gpt-y" } } });
        relaxed.StatusCode.Should().Be(HttpStatusCode.OK);
        var (published, view) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        (await CountAsync(rig, "SELECT policy_version FROM prism_studio.design_versions")).Should().Be(2, "the version records the policy it was judged against");
    }

    [Fact]
    public async Task A_repeated_key_answers_as_it_did_and_a_key_used_for_another_request_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        var hash = await SaveAsync(ada, design, Agent("Help."));
        var key = new Dictionary<string, string> { ["Idempotency-Key"] = "publish-1" };

        var (first, view) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "One." }, key);
        var (second, repeated) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "One." }, key);
        var (other, mismatch) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash, notes = "Two." }, key);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created, "the stored answer, as it was");
        repeated.GetProperty("version").GetProperty("id").GetString().Should().Be(view.GetProperty("version").GetProperty("id").GetString());
        repeated.GetProperty("unchanged").GetBoolean().Should().BeFalse();
        other.StatusCode.Should().Be(HttpStatusCode.Conflict);
        mismatch.GetProperty("code").GetString().Should().Be("studio.idempotency.mismatch");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(1);
    }

    [Fact]
    public async Task Two_publications_at_once_give_one_version_and_never_a_gap_or_a_duplicate()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        for (var round = 1; round <= 3; round++)
        {
            var hash = await SaveAsync(ada, design, Agent($"Round {round}."));
            var answers = await Task.WhenAll(
                ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash }),
                ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash }));
            answers.Count(a => a.Response.StatusCode == HttpStatusCode.Created).Should().Be(1, string.Join(" | ", answers.Select(a => a.Body.ToString())));
            answers.Select(a => a.Response.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.OK || s == HttpStatusCode.Conflict);
        }

        (await TextAsync(rig, "SELECT string_agg(number::text, ',' ORDER BY number) FROM prism_studio.design_versions")).Should().Be("1,2,3");
    }

    [Theory]
    [InlineData("before")]
    [InlineData("inside")]
    public async Task A_failure_before_or_inside_the_transaction_leaves_nothing(string step)
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, design) = await DesignAsync(rig);
        var hash = await SaveAsync(ada, design, Agent("Help."));

        var act = () => PublishWithFaultAsync(rig, adaId, hash, step);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Injected*");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts WHERE design_version_id IS NOT NULL OR name = 'support--helper'")).Should().Be(0, "no artefact without its version");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.design.published'")).Should().Be(0);
        (await CountAsync(rig, "SELECT coalesce(latest_version, 0) FROM prism_studio.designs WHERE slug = 'helper'")).Should().Be(0);
    }

    [Fact]
    public async Task A_failure_after_the_commit_leaves_a_whole_version_and_a_save_during_publication_is_a_changed_draft()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId, design) = await DesignAsync(rig);
        var hash = await SaveAsync(ada, design, Agent("Help."));

        await FluentActions.Awaiting(() => PublishWithFaultAsync(rig, adaId, hash, "after")).Should().ThrowAsync<InvalidOperationException>();
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(1);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts WHERE design_version_id IS NOT NULL")).Should().Be(1);

        var next = await SaveAsync(ada, design, Agent("Help more."));
        var result = await PublishWithFaultAsync(rig, adaId, next, "before", async () => await SaveAsync(ada, design, Agent("Changed meanwhile.")));
        result.Error!.Code.Should().Be("studio.design.draft_changed");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(1);
    }

    [Fact]
    public async Task The_version_panel_lists_reads_compares_and_restores_versions()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await DesignAsync(rig);
        var one = await SaveAsync(ada, design, Agent("One."));
        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = one })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var two = await SaveAsync(ada, design, Agent("Two."));
        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = two, notes = "Second." })).Response.StatusCode.Should().Be(HttpStatusCode.Created);

        var (_, list) = await ada.SendAsync(HttpMethod.Get, $"{design}/versions?limit=1");
        list.GetProperty("items")[0].GetProperty("number").GetInt32().Should().Be(2);
        list.GetProperty("items")[0].GetProperty("notes").GetString().Should().Be("Second.");
        var (_, rest) = await ada.SendAsync(HttpMethod.Get, $"{design}/versions?limit=1&cursor={list.GetProperty("nextCursor").GetString()}");
        rest.GetProperty("items")[0].GetProperty("number").GetInt32().Should().Be(1);

        var (_, first) = await ada.SendAsync(HttpMethod.Get, $"{design}/versions/1");
        first.GetProperty("document").GetProperty("nodes")[0].GetProperty("config").GetProperty("instructions").GetString().Should().Be("One.");
        (await ada.SendAsync(HttpMethod.Get, $"{design}/versions/9")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (_, diff) = await ada.SendAsync(HttpMethod.Get, $"{design}/versions/1/diff?against=2");
        diff.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()).Should().Equal("agent");
        var (_, toDraft) = await ada.SendAsync(HttpMethod.Get, $"{design}/versions/2/diff?against=draft");
        toDraft.GetProperty("nodes").GetArrayLength().Should().Be(0, "the draft is what version 2 was built from");
        (await ada.SendAsync(HttpMethod.Get, $"{design}/versions/2/diff?against=latest")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (restored, saved) = await ada.SendAsync(HttpMethod.Post, $"{design}/versions/1:restore", new { draftHash = two });
        restored.StatusCode.Should().Be(HttpStatusCode.OK, saved.ToString());
        saved.GetProperty("documentHash").GetString().Should().Be(one);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/versions/2:restore", new { draftHash = two })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict, "the draft moved on");
    }

    private static async Task<Result<PublicationView>> PublishWithFaultAsync(ServerRig rig, Guid user, string hash, string step, Func<Task>? instead = null)
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            var publisher = scope.ServiceProvider.GetRequiredService<Publisher>();
            publisher.Fault = async at =>
            {
                if (at == step)
                {
                    if (instead is not null)
                    {
                        await instead();
                        return;
                    }

                    throw new InvalidOperationException($"Injected at {at}.");
                }
            };
            return await publisher.PublishAsync("support", "helper", new PublishBody { DraftHash = hash }, null, Ct);
        }
    }
}
