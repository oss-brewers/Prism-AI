using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// The platform administrator's commands under <c>admin</c> (WP-9.4) against a scripted deployment: the routes and
/// bodies each sends, the names it resolves, what it writes for a person and for a program, and what it refuses.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PlatformCommandsTests
{
    private const string Users = """{"items":[{"id":"usr_1","email":"ops@example.com","displayName":"Ops","status":"active","isPlatformAdmin":true},{"id":"usr_2","email":"priya@example.com","displayName":"Priya","status":"pending","isPlatformAdmin":false}],"nextCursor":null}""";

    private const string Settings = """[{"name":"logging.level","description":"The log level.","scope":"platform","default":"Information","value":null},{"name":"chat.limit","description":"The limit.","scope":"workspace","default":"10","value":"20"}]""";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Users_list__passes_its_filters__and_marks_the_administrators()
    {
        using var deployment = new ScriptedDeployment().Json("GET /api/v1/admin/users", Users);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("admin users list --search pri --status pending");

        table.ExitCode.Should().Be(0, table.Error);
        deployment.Requests.Single().Query.Should().Be("?limit=200&search=pri&status=pending");
        table.Output.Should().Contain("priya@example.com").And.Contain("yes");
        Json(await cli.RunAsync("admin users list -o json")).GetArrayLength().Should().Be(2);
        deployment.Requests.Last().Query.Should().Be("?limit=200");
    }

    [Fact]
    public async Task Users_create__sends_the_first_password_from_standard_input__and_refuses_without_it()
    {
        using var deployment = new ScriptedDeployment().Json("POST /api/v1/admin/users", """{"id":"usr_3","email":"new@example.com"}""", HttpStatusCode.Created);
        using var cli = await deployment.SignedInAsync();

        var created = await cli.RunAsync("admin users create --email new@example.com --display-name New --password-stdin --platform-admin", "first-password-placeholder");
        var refused = await cli.RunAsync("admin users create --email new@example.com --display-name New");

        created.ExitCode.Should().Be(0, created.Error);
        created.Output.Should().Contain("Created the user new@example.com (usr_3).");
        using var body = JsonDocument.Parse(deployment.Requests.Single().Body);
        body.RootElement.GetProperty("password").GetString().Should().Be("first-password-placeholder");
        body.RootElement.GetProperty("isPlatformAdmin").GetBoolean().Should().BeTrue();
        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("--password-stdin");
        deployment.Requests.Should().ContainSingle("nothing is sent without a password");
    }

    [Theory]
    [InlineData("activate", "POST /api/v1/admin/users/usr_2/activate", "Activated priya@example.com.")]
    [InlineData("deactivate", "POST /api/v1/admin/users/usr_2/deactivate", "Deactivated priya@example.com.")]
    [InlineData("grant-admin", "PUT /api/v1/admin/users/usr_2/platform-admin", "Made a platform administrator: priya@example.com.")]
    [InlineData("revoke-admin", "DELETE /api/v1/admin/users/usr_2/platform-admin", "No longer a platform administrator: priya@example.com.")]
    public async Task A_user_action__resolves_the_address_to_the_id__and_calls_its_route(string verb, string route, string sentence)
    {
        using var deployment = new ScriptedDeployment().Json("GET /api/v1/admin/users", Users).Json(route, string.Empty);
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync($"admin users {verb} priya@example.com");
        var json = Json(await cli.RunAsync($"admin users {verb} PRIYA@example.com -o json"));

        result.Output.Should().Contain(sentence);
        deployment.Routes.Should().Contain(route);
        json.GetProperty("id").GetString().Should().Be("usr_2");
        json.GetProperty("done").GetString().Should().Be(verb);
    }

    [Fact]
    public async Task A_user_action_that_answers_a_body__writes_that_body_as_json()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/admin/users", Users)
            .Json("POST /api/v1/admin/users/usr_1/deactivate", """{"id":"usr_1","status":"deactivated"}""");
        using var cli = await deployment.SignedInAsync();

        Json(await cli.RunAsync("admin users deactivate usr_1 -o json")).GetProperty("status").GetString().Should().Be("deactivated");
    }

    [Fact]
    public async Task Users_delete__deletes_by_id_with_yes__and_an_unknown_or_shared_address_is_refused()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/admin/users", Users)
            .Json("GET /api/v1/admin/users?limit=200&search=twin%40example.com", """[{"id":"usr_8","email":"twin@example.com"},{"id":"usr_9","email":"twin@example.com"}]""")
            .Json("DELETE /api/v1/admin/users/usr_2", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var deleted = await cli.RunAsync("admin users delete priya@example.com --yes -o json");
        var unknown = await cli.RunAsync("admin users delete nobody@example.com --yes");
        var shared = await cli.RunAsync("admin users delete twin@example.com --yes");

        Json(deleted).GetProperty("deleted").GetBoolean().Should().BeTrue();
        deployment.Routes.Should().Contain("DELETE /api/v1/admin/users/usr_2");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("There is no user 'nobody@example.com'").And.Contain("prism-rag admin users list");
        shared.ExitCode.Should().Be(1);
        shared.Error.Should().Contain("More than one user is called 'twin@example.com'");
    }

    [Fact]
    public async Task Workspaces_list__shows_the_owner_and_members_of_either_shape__and_delete_needs_yes()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/admin/workspaces", """{"items":[{"id":"ws_1","name":"Team","ownerEmail":"ops@example.com","memberCount":3},{"id":"ws_2","name":"Lab","owner":"priya@example.com","members":7}]}""")
            .Json("DELETE /api/v1/admin/workspaces/ws_2", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("admin workspaces list --search a");
        var refused = await cli.RunAsync("admin workspaces delete ws_2");
        var deleted = await cli.RunAsync("admin workspaces delete ws_2 --yes");

        table.ExitCode.Should().Be(0, table.Error);
        table.Output.Should().Contain("ops@example.com").And.Contain("priya@example.com").And.Contain("3").And.Contain("7");
        deployment.Requests.First().Query.Should().Be("?limit=200&search=a");
        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("--yes");
        deleted.Output.Should().Contain("Deleted the workspace ws_2.");
        deployment.Routes.Should().ContainSingle(route => route.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Settings_list_and_get__show_the_value_or_the_default__and_an_unknown_setting_is_refused()
    {
        using var deployment = new ScriptedDeployment().Json("GET /api/v1/admin/settings", Settings);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("admin settings list");
        var byDefault = await cli.RunAsync("admin settings get LOGGING.LEVEL");
        var set = await cli.RunAsync("admin settings get chat.limit");
        var unknown = await cli.RunAsync("admin settings get nothing.here");

        table.Output.Should().Contain("Information (default)").And.Contain("20");
        byDefault.Output.Should().Contain("logging.level = Information (default)").And.Contain("The log level.");
        set.Output.Should().Contain("chat.limit = 20");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("There is no setting 'nothing.here'");
    }

    [Theory]
    [InlineData("true", "true")]
    [InlineData("42", "42")]
    [InlineData("0.5", "0.5")]
    [InlineData("Debug", "\"Debug\"")]
    public async Task Settings_set__sends_a_number_or_a_boolean_as_itself_and_anything_else_as_text(string value, string sent)
    {
        using var deployment = new ScriptedDeployment().Json("PUT /api/v1/admin/settings/logging.level", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync($"admin settings set logging.level {value}");
        var json = Json(await cli.RunAsync($"admin settings set logging.level {value} -o json"));

        result.Output.Should().Contain($"Set logging.level to {value}.");
        deployment.Requests.First().Body.Should().Be($$"""{"value":{{sent}}}""");
        json.GetProperty("value").GetString().Should().Be(value, "with nothing answered, the value given is shown");
    }

    [Fact]
    public async Task Settings_set_that_answers_the_setting__and_reset__are_shown()
    {
        using var deployment = new ScriptedDeployment()
            .Json("PUT /api/v1/admin/settings/chat.limit", """{"name":"chat.limit","value":"30"}""")
            .Json("DELETE /api/v1/admin/settings/chat.limit", string.Empty);
        using var cli = await deployment.SignedInAsync();

        Json(await cli.RunAsync("admin settings set chat.limit 30 -o json")).GetProperty("value").GetString().Should().Be("30");
        (await cli.RunAsync("admin settings reset chat.limit")).Output.Should().Contain("Reset chat.limit to its default.");
        deployment.Routes.Should().Contain("DELETE /api/v1/admin/settings/chat.limit");
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData("-7", -7L)]
    [InlineData("1e3", 1000d)]
    [InlineData("1,5", "1,5")]
    public void A_setting_value__keeps_its_type(string text, object expected) => PlatformCommands.Value(text).Should().Be(expected);

    [Fact]
    public async Task Plugins_list__shows_each_plugin_with_its_health()
    {
        using var deployment = new ScriptedDeployment().Json("GET /api/v1/admin/plugins", """[{"id":"parsing.text","version":"1.0.0","kind":"parser","status":"loaded","health":"degraded","configuration":"valid"}]""");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("admin plugins list");

        table.Output.Should().Contain("parsing.text").And.Contain("degraded").And.Contain("valid");
    }

    [Fact]
    public async Task Jobs_list__filters_by_queue__and_says_when_the_queue_keeps_no_dead_letters()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/admin/jobs/dead-letters", """{"supported":false,"items":[]}""")
            .Json("GET /api/v1/admin/jobs/dead-letters?limit=200&queue=ingestion", """{"supported":true,"items":[{"id":"dl_1","queue":"ingestion","jobType":"ingest","attempts":5,"deadAt":"2026-12-06T10:00:00Z","error":"The parser crashed."}]}""");
        using var cli = await deployment.SignedInAsync();

        var unsupported = await cli.RunAsync("admin jobs list");
        var filtered = await cli.RunAsync("admin jobs list --queue ingestion");

        unsupported.ExitCode.Should().Be(0);
        unsupported.Error.Should().Contain("keeps no dead letters");
        filtered.Output.Should().Contain("dl_1").And.Contain("The parser crashed.");
        filtered.Error.Should().BeEmpty();
    }

    [Fact]
    public async Task Jobs_discard__needs_yes__and_then_deletes_the_dead_letter()
    {
        using var deployment = new ScriptedDeployment().Json("DELETE /api/v1/admin/jobs/dead-letters/dl_1", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var refused = await cli.RunAsync("admin jobs discard dl_1");
        var discarded = await cli.RunAsync("admin jobs discard dl_1 --yes");

        refused.ExitCode.Should().Be(2);
        deployment.Routes.Should().ContainSingle().Which.Should().Be("DELETE /api/v1/admin/jobs/dead-letters/dl_1");
        discarded.Output.Should().Contain("Discarded dl_1.");
    }

    [Fact]
    public async Task Diagnostics__writes_every_part_to_the_archive__with_the_error_of_a_part_the_deployment_refused()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-diagnostics-");
        try
        {
            var configuration = Directory.CreateDirectory(Path.Combine(folder.FullName, "host"));
            await File.WriteAllTextAsync(Path.Combine(configuration.FullName, "appsettings.json"), """{"Prism":{"Rag":{"Mode":"test"}}}""", TestContext.Current.CancellationToken);
            using var deployment = new ScriptedDeployment()
                .Json("GET /api/v1/system/info", """{"product":"Prism-RAG","version":"1.0.0"}""")
                .Problem("GET /api/v1/admin/status", HttpStatusCode.Forbidden, "auth.forbidden", "Platform administrators only.")
                .Json("GET /api/v1/admin/plugins", "[]")
                .Json("GET /api/v1/admin/settings", Settings)
                .Json("GET /api/v1/admin/jobs/dead-letters", """{"supported":true,"items":[]}""");
            using var cli = await deployment.SignedInAsync(folder.FullName);
            var target = Path.Combine(folder.FullName, "bundle.zip");

            var written = Json(await cli.RunAsync($"admin diagnostics --out {target} --directory {configuration.FullName} -o json"));
            var defaulted = await cli.RunAsync($"admin diagnostics --directory {Path.Combine(folder.FullName, "missing")}");

            written.GetProperty("path").GetString().Should().Be(target);
            var entries = await EntriesAsync(target);
            entries.Keys.Should().BeEquivalentTo(["cli.json", "info.json", "status.json", "plugins.json", "settings.json", "dead-letters.json", "configuration.json"]);
            entries["status.json"].Should().Contain("Platform administrators only.");
            entries["configuration.json"].Should().Contain("Prism:Rag:Mode");

            defaulted.ExitCode.Should().Be(0, defaulted.Error);
            defaulted.Output.Should().Contain("Wrote the diagnostics bundle").And.Contain("(7 files)");
            var bundle = Directory.GetFiles(folder.FullName, "prismrag-diagnostics-*.zip").Should().ContainSingle("without --out the bundle goes to the current folder").Which;
            (await EntriesAsync(bundle))["configuration.json"].Should().Contain("There is no folder");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<Dictionary<string, string>> EntriesAsync(string path)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        var archive = await ZipFile.OpenReadAsync(path, TestContext.Current.CancellationToken);
        await using (archive)
        {
            foreach (var entry in archive.Entries)
            {
                var stream = await entry.OpenAsync(TestContext.Current.CancellationToken);
                await using (stream)
                {
                    using var reader = new StreamReader(stream);
                    entries[entry.FullName] = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
                }
            }
        }

        return entries;
    }

    [Fact]
    public async Task Diagnostics_without_a_profile__says_to_sign_in()
    {
        using var deployment = new ScriptedDeployment();
        using var cli = new CliRunner(() => deployment);

        var result = await cli.RunAsync("admin diagnostics");

        result.ExitCode.Should().Be(3);
        result.Error.Should().Contain("There is no profile 'default'");
        deployment.Requests.Should().BeEmpty();
    }
}
