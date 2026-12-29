using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Templates.Tests;

/// <summary>An API host on its own database, shared by the template store's tests; each test acts in tenants of its own.</summary>
public sealed class TemplatesHost : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();

    public ApiTestHost Host { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();

        // The parser, chunkers, compilers and functions that the built-in templates a profile extends name.
        Host = await ApiTestHost.StartAsync(_server, new ApiTestHostOptions
        {
            Plugins = [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly, typeof(PrismRag.Plugins.Compilation.CompilationPlugin).Assembly, typeof(PrismRag.Plugins.Functions.FunctionsPlugin).Assembly],
            Settings = new Dictionary<string, string?>
            {
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:3"] = "compilation.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:4"] = "functions.builtin",
            },
        }, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _server.DisposeAsync();
    }

    /// <summary>A client acting as a new user, the owner of a tenant of their own.</summary>
    public PrismRagClient NewTenant(out string tenant)
    {
        var user = Host.Identities.Register($"author-{IdFactory.System.NewGuid():N}@example.com");
        tenant = user.PersonalTenant;
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(user, Host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = tenant;
        return client;
    }
}

/// <summary>Helpers for the template routes.</summary>
internal static class Templates
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static object Retrieval(string strategy = "hybrid", string? extends = null, int topK = 8)
    {
        var document = new Dictionary<string, object?> { ["template"] = "prism.rag/1.0", ["kind"] = "retrieval", ["strategy"] = strategy, ["settings"] = new { topK } };
        if (extends is not null)
        {
            document["extends"] = extends;
        }

        return document;
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text));
    }

    /// <summary>Saves a draft from the stored one's hash, and answers the new hash.</summary>
    public static async Task<string> DraftAsync(PrismRagClient client, string name, object document, string kind = "retrieval")
    {
        var (_, current) = await SendAsync(client, HttpMethod.Get, $"api/v1/templates/{kind}/{name}");
        var baseHash = current.ValueKind == JsonValueKind.Object && current.TryGetProperty("draftHash", out var hash) && hash.ValueKind == JsonValueKind.String ? hash.GetString() : null;
        var (status, saved) = await SendAsync(client, HttpMethod.Put, $"api/v1/templates/{kind}/{name}/draft", new { baseHash, document });
        status.Should().Be(HttpStatusCode.OK, saved.ToString());
        return saved.GetProperty("draftHash").GetString()!;
    }

    public static async Task<JsonElement> PublishAsync(PrismRagClient client, string name, object document, string kind = "retrieval")
    {
        var hash = await DraftAsync(client, name, document, kind);
        var (status, published) = await SendAsync(client, HttpMethod.Post, $"api/v1/templates/{kind}/{name}:publish", new { draftHash = hash, notes = "test" });
        status.Should().Be(HttpStatusCode.OK, published.ToString());
        return published;
    }

    public static string Name(string stem) => $"{stem}-{IdFactory.System.NewGuid():N}"[..Math.Min(stem.Length + 13, 64)];
}

[Trait("Category", "Component")]
public sealed class TemplateStoreTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    [Fact]
    public async Task A_draft_saved_from_a_stale_hash__is_refused_with_the_current_draft()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("stale");
        var first = await Templates.DraftAsync(author, name, Templates.Retrieval(topK: 5));
        var second = await Templates.DraftAsync(author, name, Templates.Retrieval(topK: 6));

        var (status, problem) = await Templates.SendAsync(author, HttpMethod.Put, $"api/v1/templates/retrieval/{name}/draft", new { baseHash = first, document = Templates.Retrieval(topK: 7) });

        status.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be("template.draft_changed");
        problem.GetProperty("draftHash").GetString().Should().Be(second);
        problem.GetProperty("draft").GetProperty("settings").GetProperty("topK").GetInt32().Should().Be(6);
    }

    [Fact]
    public async Task Publishing_an_unchanged_draft__returns_the_same_version()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("same");
        var first = await Templates.PublishAsync(author, name, Templates.Retrieval());

        // The same behaviour under another description is the same identity: only name, description and labels differ.
        var again = await Templates.PublishAsync(author, name, new Dictionary<string, object?> { ["template"] = "prism.rag/1.0", ["kind"] = "retrieval", ["description"] = "Reworded.", ["strategy"] = "hybrid", ["settings"] = new { topK = 8 } });
        var changed = await Templates.PublishAsync(author, name, Templates.Retrieval(topK: 9));

        first.GetProperty("version").GetInt32().Should().Be(1);
        first.GetProperty("unchanged").GetBoolean().Should().BeFalse();
        first.GetProperty("identity").GetString().Should().StartWith("sha256:").And.HaveLength(71);
        again.GetProperty("version").GetInt32().Should().Be(1);
        again.GetProperty("unchanged").GetBoolean().Should().BeTrue();
        changed.GetProperty("version").GetInt32().Should().Be(2);
        changed.GetProperty("identity").GetString().Should().NotBe(first.GetProperty("identity").GetString());
    }

    [Fact]
    public async Task A_version_row__cannot_be_updated()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("frozen");
        await Templates.PublishAsync(author, name, Templates.Retrieval());

        await using var connection = new NpgsqlConnection(fixture.Host.Database);
        await connection.OpenAsync(Templates.Cancellation);
        await using var change = new NpgsqlCommand("UPDATE template_versions SET document = '{}'::jsonb WHERE template_id = (SELECT id FROM templates WHERE name = @name)", connection);
        change.Parameters.AddWithValue("name", name);
        var act = () => change.ExecuteNonQueryAsync(Templates.Cancellation);

        (await act.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("immutable");

        await using var state = new NpgsqlCommand("UPDATE template_versions SET state = 'retired', retired_at = now() WHERE template_id = (SELECT id FROM templates WHERE name = @name)", connection);
        state.Parameters.AddWithValue("name", name);
        (await state.ExecuteNonQueryAsync(Templates.Cancellation)).Should().Be(1, "a version's state may change");
    }

    [Fact]
    public async Task Two_tenants__never_see_each_others_templates__and_both_read_the_built_in_ones()
    {
        using var one = fixture.NewTenant(out _);
        using var other = fixture.NewTenant(out _);
        var name = Templates.Name("private");
        await Templates.PublishAsync(one, name, Templates.Retrieval());

        var (seen, _) = await Templates.SendAsync(other, HttpMethod.Get, $"api/v1/templates/retrieval/{name}");
        var (_, list) = await Templates.SendAsync(other, HttpMethod.Get, "api/v1/templates?kind=retrieval");
        var (builtIn, hybrid) = await Templates.SendAsync(other, HttpMethod.Get, "api/v1/templates/retrieval/builtin/hybrid");
        var (version, resolved) = await Templates.SendAsync(other, HttpMethod.Get, "api/v1/templates/retrieval/builtin/hybrid/versions/1");

        seen.Should().Be(HttpStatusCode.NotFound);
        list.EnumerateArray().Select(entry => entry.GetProperty("name").GetString()).Should().NotContain(name).And.Contain("builtin/hybrid");
        builtIn.Should().Be(HttpStatusCode.OK);
        hybrid.GetProperty("latestVersion").GetInt32().Should().Be(1);
        version.Should().Be(HttpStatusCode.OK);
        resolved.GetProperty("document").GetProperty("strategy").GetString().Should().Be("hybrid");
    }
}

[Trait("Category", "Component")]
public sealed class TemplateLifecycleTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    [Fact]
    public async Task A_child__pins_its_parent__and_a_retired_parent_is_refused_for_a_new_child_until_it_is_restored()
    {
        using var author = fixture.NewTenant(out _);
        var parent = Templates.Name("parent");
        var parentVersion = await Templates.PublishAsync(author, parent, Templates.Retrieval(topK: 4));
        var child = Templates.Name("child");
        var published = await Templates.PublishAsync(author, child, Templates.Retrieval(extends: $"{parent}@1", topK: 12));

        published.GetProperty("refs").GetProperty("templates")[0].GetString().Should().Be($"{parent}@{parentVersion.GetProperty("identity").GetString()}");
        var (_, version) = await Templates.SendAsync(author, HttpMethod.Get, $"api/v1/templates/retrieval/{child}/versions/1");
        version.GetProperty("document").TryGetProperty("extends", out _).Should().BeFalse("a published version is stored resolved");
        version.GetProperty("document").GetProperty("settings").GetProperty("topK").GetInt32().Should().Be(12);

        var (retired, _) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{parent}:retire", new { version = 1 });
        var other = Templates.Name("late");
        var hash = await Templates.DraftAsync(author, other, Templates.Retrieval(extends: $"{parent}@1"));
        var (refused, problem) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{other}:publish", new { draftHash = hash });
        var (stillThere, existing) = await Templates.SendAsync(author, HttpMethod.Get, $"api/v1/templates/retrieval/{child}/versions/1");
        await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{parent}:restore", new { version = 1 });
        var (accepted, _) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{other}:publish", new { draftHash = hash });

        retired.Should().Be(HttpStatusCode.OK);
        refused.Should().Be(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().Should().Be("template.invalid");
        problem.GetProperty("findings").EnumerateArray().Should().Contain(finding => finding.GetProperty("code").GetString() == "TPL-201" && finding.GetProperty("pointer").GetString() == "/extends");
        stillThere.Should().Be(HttpStatusCode.OK, "a version that pins a retired one keeps it");
        existing.GetProperty("version").GetInt32().Should().Be(1);
        accepted.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Setting_the_current_version__changes_what_a_reference_without_a_version_resolves_to()
    {
        using var author = fixture.NewTenant(out _);
        var parent = Templates.Name("rolled");
        var first = await Templates.PublishAsync(author, parent, Templates.Retrieval(topK: 4));
        await Templates.PublishAsync(author, parent, Templates.Retrieval(topK: 5));

        var (status, template) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{parent}:set-current", new { version = 1 });
        var child = await Templates.PublishAsync(author, Templates.Name("follows"), Templates.Retrieval(extends: parent));

        status.Should().Be(HttpStatusCode.OK);
        template.GetProperty("currentVersion").GetInt32().Should().Be(1);
        template.GetProperty("latestVersion").GetInt32().Should().Be(2);
        child.GetProperty("refs").GetProperty("templates")[0].GetString().Should().Be($"{parent}@{first.GetProperty("identity").GetString()}");
    }

    [Fact]
    public async Task A_retired_version__cannot_become_the_current_one()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("old");
        await Templates.PublishAsync(author, name, Templates.Retrieval(topK: 4));
        await Templates.PublishAsync(author, name, Templates.Retrieval(topK: 5));
        await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{name}:retire", new { version = 1 });

        var (status, problem) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{name}:set-current", new { version = 1 });

        status.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be("template.retired");
    }
}

[Trait("Category", "Component")]
public sealed class TemplateRoutesTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    [Fact]
    public async Task A_draft_sent_as_yaml__is_saved__and_a_version_is_fetched_as_yaml()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("yaml");
        using var content = new StringContent("template: prism.rag/1.0\nkind: retrieval\nstrategy: hybrid\nsettings: { topK: 3 }\n", Encoding.UTF8, "application/yaml");
        using var saved = await author.Http.PutAsync(new Uri($"api/v1/templates/retrieval/{name}/draft", UriKind.Relative), content, Templates.Cancellation);
        var draft = JsonElement.Parse(await saved.Content.ReadAsStringAsync(Templates.Cancellation));
        var (_, published) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/templates/retrieval/{name}/versions/1", UriKind.Relative));
        request.Headers.Accept.ParseAdd("application/yaml");
        using var fetched = await author.Http.SendAsync(request, Templates.Cancellation);
        var yaml = await fetched.Content.ReadAsStringAsync(Templates.Cancellation);

        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        published.GetProperty("version").GetInt32().Should().Be(1);
        fetched.Content.Headers.ContentType!.MediaType.Should().Be("application/yaml");
        yaml.Should().Contain("kind: \"retrieval\"").And.Contain("topK: 3");
    }

    [Fact]
    public async Task Faults__answer_with_their_problem_codes_and_findings()
    {
        using var author = fixture.NewTenant(out _);
        var name = Templates.Name("faulty");

        var (unknownKind, _) = await Templates.SendAsync(author, HttpMethod.Get, $"api/v1/templates/recipes/{name}");
        var (missing, notFound) = await Templates.SendAsync(author, HttpMethod.Get, $"api/v1/templates/retrieval/{name}");
        var (wrongKind, invalid) = await Templates.SendAsync(author, HttpMethod.Put, $"api/v1/templates/retrieval/{name}/draft",
            new { baseHash = (string?)null, document = new { template = "prism.rag/1.0", kind = "extraction", output = new { target = "metadata" } } });
        var hash = invalid.GetProperty("draftHash").GetString();
        var (unpublishable, problem) = await Templates.SendAsync(author, HttpMethod.Post, $"api/v1/templates/retrieval/{name}:publish", new { draftHash = hash });
        var (badName, nameProblem) = await Templates.SendAsync(author, HttpMethod.Put, "api/v1/templates/retrieval/Not_A_Name/draft", new { baseHash = (string?)null, document = Templates.Retrieval() });

        unknownKind.Should().Be(HttpStatusCode.NotFound);
        missing.Should().Be(HttpStatusCode.NotFound);
        notFound.GetProperty("code").GetString().Should().Be("template.not_found");
        wrongKind.Should().Be(HttpStatusCode.OK, "a draft is stored whatever is found");
        invalid.GetProperty("findings").EnumerateArray().Should().Contain(finding => finding.GetProperty("code").GetString() == "TPL-101" && finding.GetProperty("pointer").GetString() == "/kind" && finding.GetProperty("severity").GetString() == "error");
        unpublishable.Should().Be(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().Should().Be("template.invalid");
        badName.Should().Be(HttpStatusCode.UnprocessableEntity);
        nameProblem.GetProperty("findings").EnumerateArray().Should().Contain(finding => finding.GetProperty("code").GetString() == "TPL-104");
    }
}
