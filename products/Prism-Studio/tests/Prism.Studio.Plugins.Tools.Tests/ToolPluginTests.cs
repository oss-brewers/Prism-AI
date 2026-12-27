using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Plans;
using Prism.Studio.Plugins.Tools.Email;
using Prism.Studio.Plugins.Tools.Scholar;
using Prism.Studio.Plugins.Tools.Sql;
using Prism.Studio.Plugins.Tools.Web;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Plugins.Tools.Tests;

/// <summary>A stub of the services the web and reference tools call.</summary>
public sealed class ToolStub : IAsyncLifetime
{
    private WebApplication? _app;

    public Uri Address { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.MapGet("/search", (HttpContext http) => Results.Json(new
        {
            authorization = http.Request.Headers.Authorization.ToString(),
            results = Enumerable.Range(1, 12).Select(i => new { title = $"{http.Request.Query["q"]} {i}", url = $"https://r.example/{i}", content = $"snippet {i}" }),
        }));
        _app.MapGet("/page", () => Results.Content("<html><head><style>x{}</style><script>alert(1)</script></head><body><nav>menu</nav><h1>Title</h1><p>First &amp; second.</p><footer>foot</footer></body></html>", "text/html"));
        _app.MapGet("/plain", () => Results.Text("just text"));
        _app.MapGet("/missing", () => Results.NotFound());
        _app.MapGet("/w/api.php", () => Results.Json(new { query = new { pages = new Dictionary<string, object> { ["2"] = new { index = 2, title = "Second", extract = "b" }, ["1"] = new { index = 1, title = "First Page", extract = "a" } } } }));
        _app.MapGet("/api/query", () => Results.Content("""<feed xmlns="http://www.w3.org/2005/Atom"><entry><title> A  paper </title><author><name>Ada</name></author><summary>Sum</summary><published>2026</published><id>http://arxiv.org/abs/1</id></entry></feed>""", "application/atom+xml"));
        _app.MapGet("/entrez/eutils/esearch.fcgi", () => Results.Json(new { esearchresult = new { idlist = new[] { "11" } } }));
        _app.MapGet("/entrez/eutils/esummary.fcgi", () => Results.Json(new { result = new Dictionary<string, object> { ["11"] = new { uid = "11", title = "An article", source = "J", pubdate = "2026" } } }));
        _app.MapGet("/search/repositories", (HttpContext http) => Results.Json(new { items = new[] { new { full_name = "a/b", description = http.Request.Headers.Authorization.ToString(), stargazers_count = 5, html_url = "https://github.com/a/b" } } }));
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>What the tool tests share.</summary>
internal static class Tools
{
    public static readonly GuardedHttpClientFactory Clients = Guarded();

    public static GuardedHttpClientFactory Guarded()
    {
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("127.0.0.1");
        return new GuardedHttpClientFactory(options);
    }

    public static ToolPlan Plan(string kind, object? settings = null, string? credential = null, string name = "tool") => new("t", "h")
    {
        Source = new ToolSourcePlan(kind) { Settings = JsonSerializer.SerializeToElement(settings ?? new { }) },
        Descriptor = new ToolDescriptorPlan { Name = name, Description = "A tool.", Risk = "ReadOnly", ParameterSchema = JsonElement.Parse("""{"type":"object"}""") },
        Credential = credential,
    };

    public static ToolActivation Activation(string? secret = null) => new(new WorkspaceId("acme"), new ServiceCollection().BuildServiceProvider())
    {
        Run = new RunId("run_t"),
        ReadCredential = secret is null ? null : (_, _) => ValueTask.FromResult(secret),
    };

    public static async Task<string> CallAsync(IToolSource source, ToolPlan plan, object arguments, ToolActivation? activation = null)
    {
        var function = await source.CreateAsync(plan, activation ?? Activation(), CancellationToken.None);
        var result = await function.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), CancellationToken.None);
        return result is JsonElement json && json.ValueKind == JsonValueKind.String ? json.GetString()! : result?.ToString() ?? string.Empty;
    }
}

/// <summary>T7.5: each moved tool plugin registers its tool sources, by kind.</summary>
public sealed class ToolPluginRegistrationTests
{
    [Fact]
    public void Each_plugin_adds_its_tool_sources()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Tools.Clients);
        var builder = new StudioPluginBuilder(services);
        IStudioPlugin[] plugins = [new WebToolsPlugin(), new EmailToolPlugin(), new ScholarToolsPlugin(), new SqlToolPlugin()];
        foreach (var plugin in plugins)
        {
            plugin.Register(builder);
        }

        plugins.Select(p => p.Id).Should().Equal("tools.web", "tools.email", "tools.scholar", "tools.sql");
        using var provider = services.BuildServiceProvider();
        var sources = provider.GetServices<IToolSource>().ToList();
        sources.Select(s => s.Kind).Should().BeEquivalentTo(["web_search", "web_page", "send_email", "scholar_search", "execute_sql"]);
        sources.Should().OnlyContain(s => s.SettingsSchema.ValueKind == JsonValueKind.Object);
    }
}

/// <summary>T7.5: web_search and web_page through the guarded client.</summary>
public sealed class WebToolTests(ToolStub stub) : IClassFixture<ToolStub>
{
    [Fact]
    public async Task A_search_answers_the_best_results_with_the_key_as_a_bearer_token()
    {
        var answer = await Tools.CallAsync(new WebSearchToolSource(Tools.Clients), Tools.Plan("web_search", new { endpoint = new Uri(stub.Address, "search").ToString(), maxResults = 3 }, "key"),
            new { query = "otters" }, Tools.Activation("k-123"));

        var results = JsonElement.Parse(answer);
        results.GetArrayLength().Should().Be(3);
        results[0].GetProperty("title").GetString().Should().Be("otters 1");
        results[0].GetProperty("snippet").GetString().Should().Be("snippet 1");
    }

    [Fact]
    public async Task A_search_without_a_query_an_address_or_an_answer_says_why()
    {
        var source = new WebSearchToolSource(Tools.Clients);
        (await Tools.CallAsync(source, Tools.Plan("web_search", new { endpoint = new Uri(stub.Address, "search").ToString() }), new { query = " " })).Should().StartWith("Give a query");
        (await Tools.CallAsync(source, Tools.Plan("web_search"), new { query = "x" })).Should().StartWith("The search service's address is not set");
        (await Tools.CallAsync(source, Tools.Plan("web_search", new { endpoint = new Uri(stub.Address, "missing").ToString() }), new { query = "x" })).Should().StartWith("The search failed");
        (await Tools.CallAsync(new WebSearchToolSource(new GuardedHttpClientFactory(new OutboundHttpOptions())), Tools.Plan("web_search", new { endpoint = new Uri(stub.Address, "search").ToString() }), new { query = "x" }))
            .Should().StartWith("The search failed", "a private address is refused unless the deployment allows it");
        WebSearchToolSource.Results(JsonElement.Parse("{}"), 5).Should().BeEmpty();
        (await source.TestAsync(Tools.Plan("web_search", new { endpoint = new Uri(stub.Address, "search").ToString() }), Tools.Activation(), CancellationToken.None)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task A_page_answers_its_main_text()
    {
        var source = new WebPageToolSource(Tools.Clients);

        (await Tools.CallAsync(source, Tools.Plan("web_page"), new { url = new Uri(stub.Address, "page").ToString() })).Should().Be("Title\nFirst & second.");
        (await Tools.CallAsync(source, Tools.Plan("web_page"), new { url = new Uri(stub.Address, "plain").ToString() })).Should().Be("just text");
        (await Tools.CallAsync(source, Tools.Plan("web_page"), new { url = "ftp://x" })).Should().StartWith("Give an absolute");
        (await Tools.CallAsync(source, Tools.Plan("web_page"), new { url = new Uri(stub.Address, "missing").ToString() })).Should().StartWith("The page could not be fetched");
        (await source.TestAsync(Tools.Plan("web_page"), Tools.Activation(), CancellationToken.None)).Succeeded.Should().BeTrue();
        WebPageToolSource.MainText(new string('a', 5)).Should().Be("aaaaa");
    }
}

/// <summary>T7.5: send_email through the SMTP server the credential names.</summary>
public sealed class EmailToolTests
{
    private const string Smtp = """{"host":"smtp.example","port":587,"from":"bot@example.com","username":"u","password":"p"}""";

    [Fact]
    public async Task An_email_is_sent_through_the_credentials_server()
    {
        var sender = Substitute.For<ISmtpSender>();
        var source = new SendEmailToolSource(sender);

        var answer = await Tools.CallAsync(source, Tools.Plan("send_email", credential: "smtp"), new { to = "dana@example.com", subject = "Hi", body = "Hello." }, Tools.Activation(Smtp));

        answer.Should().Be("Sent to dana@example.com.");
        await sender.Received(1).SendAsync(Arg.Is<SmtpSettings>(s => s.Host == "smtp.example" && s.Port == 587 && s.From == "bot@example.com" && s.Username == "u"), "dana@example.com", "Hi", "Hello.",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_bad_address_subject_credential_or_server_says_why_and_sends_nothing()
    {
        var sender = Substitute.For<ISmtpSender>();
        var source = new SendEmailToolSource(sender);
        var plan = Tools.Plan("send_email", credential: "smtp");

        (await source.SendAsync(plan, Tools.Activation(Smtp), "not an address", "s", "b", CancellationToken.None)).Should().StartWith("The address");
        (await source.SendAsync(plan, Tools.Activation(Smtp), "a@example.com", " ", "b", CancellationToken.None)).Should().StartWith("Give a subject");
        (await source.SendAsync(Tools.Plan("send_email"), Tools.Activation(Smtp), "a@example.com", "s", "b", CancellationToken.None)).Should().StartWith("The tool has no SMTP credential");
        (await source.SendAsync(plan, Tools.Activation("not json"), "a@example.com", "s", "b", CancellationToken.None)).Should().StartWith("The SMTP credential does not hold");
        (await source.SendAsync(plan, Tools.Activation("""{"host":"h","port":1,"from":"x"}"""), "a@example.com", "s", "b", CancellationToken.None)).Should().StartWith("The SMTP credential does not hold");
        await sender.DidNotReceiveWithAnyArgs().SendAsync(default!, default!, default!, default!, default);

        sender.SendAsync(Arg.Any<SmtpSettings>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new System.Net.Mail.SmtpException("refused")));
        (await source.SendAsync(plan, Tools.Activation(Smtp), "a@example.com", "s", "b", CancellationToken.None)).Should().StartWith("The email was not sent: refused");
        (await source.TestAsync(plan, Tools.Activation(), CancellationToken.None)).Succeeded.Should().BeTrue();
    }
}

/// <summary>T7.5: scholar_search against each reference service.</summary>
public sealed class ScholarToolTests(ToolStub stub) : IClassFixture<ToolStub>
{
    private async Task<JsonElement> SearchAsync(string service, string? secret = null) =>
        JsonElement.Parse(await Tools.CallAsync(new ScholarSearchToolSource(Tools.Clients), Tools.Plan("scholar_search", new { service, baseUrl = stub.Address.ToString().TrimEnd('/') }, secret is null ? null : "gh"),
            new { query = "otters" }, Tools.Activation(secret)));

    [Fact]
    public async Task Each_service_answers_its_best_results()
    {
        var wikipedia = await SearchAsync("wikipedia");
        wikipedia[0].GetProperty("title").GetString().Should().Be("First Page");
        wikipedia[0].GetProperty("url").GetString().Should().EndWith("wiki/First_Page");
        var arxiv = await SearchAsync("arxiv");
        (arxiv[0].GetProperty("title").GetString(), arxiv[0].GetProperty("authors")[0].GetString()).Should().Be(("A paper", "Ada"));
        (await SearchAsync("pubmed"))[0].GetProperty("url").GetString().Should().Be("https://pubmed.ncbi.nlm.nih.gov/11/");
        var github = await SearchAsync("github", "gh-token");
        (github[0].GetProperty("name").GetString(), github[0].GetProperty("stars").GetInt32(), github[0].GetProperty("description").GetString()).Should().Be(("a/b", 5, "Bearer gh-token"));
    }

    [Fact]
    public async Task An_empty_query_or_a_failure_says_why()
    {
        var source = new ScholarSearchToolSource(Tools.Clients);
        (await source.SearchAsync("wikipedia", stub.Address, " ", null, CancellationToken.None)).Should().StartWith("Give something");
        (await source.SearchAsync("wikipedia", new Uri(stub.Address, "missing/"), "x", null, CancellationToken.None)).Should().StartWith("The search failed");
        await FluentActions.Awaiting(() => source.SearchAsync("bing", stub.Address, "x", null, CancellationToken.None)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        ScholarSearchToolSource.Services.Keys.Should().BeEquivalentTo(["wikipedia", "arxiv", "pubmed", "github"]);
        (await source.TestAsync(Tools.Plan("scholar_search"), Tools.Activation(), CancellationToken.None)).Succeeded.Should().BeTrue();
    }
}

/// <summary>T7.5: execute_sql lets one read-only query run (the moved cases).</summary>
public sealed class SqlToolTests
{
    [Theory]
    [InlineData("SELECT * FROM orders")]
    [InlineData("  select id, name from customers where name = 'insert; drop table x' ;")]
    [InlineData("WITH recent AS (SELECT * FROM orders) SELECT count(*) FROM recent")]
    [InlineData("SELECT 1 -- delete everything\n")]
    [InlineData("/* update */ SELECT \"update\" FROM t")]
    public void A_single_query_may_run(string statement) => SqlExecutor.Problem(statement).Should().BeNull();

    [Theory]
    [InlineData("", "Give a SQL query.")]
    [InlineData("SELECT 1; SELECT 2", "Give one statement.")]
    [InlineData("DELETE FROM orders", "Only a query")]
    [InlineData("INSERT INTO t VALUES (1)", "Only a query")]
    [InlineData("WITH gone AS (DELETE FROM t RETURNING *) SELECT * FROM gone", "may not change")]
    [InlineData("SELECT * INTO copy FROM t", "may not change")]
    [InlineData("SELECT * FROM t FOR UPDATE", "may not change")]
    [InlineData("SELECT pg_sleep(100)", "may not change")]
    public void Anything_else_is_refused_with_why(string statement, string why) => SqlExecutor.Problem(statement).Should().Contain(why);

    [Fact]
    public void A_credential_names_postgresql_and_a_connection_string_and_a_message_hides_it()
    {
        SqlCredential.Parse("""{"provider":"PostgreSQL","connectionString":"Host=h;Password=pw"}""", out _)!.Provider.Should().Be("postgresql");
        SqlCredential.Parse("""{"provider":"mysql","connectionString":"x"}""", out var problem).Should().BeNull();
        problem.Should().Contain("postgresql");
        SqlCredential.Parse("nope", out problem).Should().BeNull();
        problem.Should().Contain("not JSON");
        var credential = new SqlCredential("postgresql", "Host=h;Password=pw-secret");
        ExecuteSqlToolSource.Redact("failed: Host=h;Password=pw-secret and pw-secret", credential).Should().Be("failed: [connection] and [hidden]");
    }

    [Fact]
    public void Rows_are_a_markdown_table_escaped_and_say_when_they_were_cut()
    {
        var result = new SqlResult(["a", "b"], [new Dictionary<string, object?> { ["a"] = "x|y", ["b"] = 1 }], Truncated: true);
        result.Markdown().Should().Contain("| x\\|y | 1 |").And.Contain("Only the first 1 rows are shown.");
    }

    [Fact]
    public async Task A_missing_or_unreadable_credential_is_said_and_nothing_runs()
    {
        (await ExecuteSqlToolSource.RunAsync(Tools.Plan("execute_sql"), Tools.Activation(), "SELECT 1", CancellationToken.None)).Should().Contain("no database credential");
        (await ExecuteSqlToolSource.RunAsync(Tools.Plan("execute_sql", credential: "db"), Tools.Activation("nope"), "SELECT 1", CancellationToken.None)).Should().Contain("not JSON");
    }
}

/// <summary>The PostgreSQL server the component tests of this project share.</summary>
[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlCollectionDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>T7.5, component: execute_sql against PostgreSQL: rows as JSON and Markdown, writes refused even when a function hides them, the row cap
/// and the timeout, and no answer that holds the connection string.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SqlToolDatabaseTests(PostgreSqlFixture postgres)
{
    private async Task<string> CredentialAsync()
    {
        var connection = await postgres.CreateDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(connection);
        foreach (var statement in new[]
                 {
                     "CREATE TABLE orders (id int PRIMARY KEY, customer text, total numeric(10,2))",
                     "INSERT INTO orders SELECT n, 'customer ' || n, n * 1.5 FROM generate_series(1, 50) AS n",
                     "CREATE FUNCTION forget() RETURNS int LANGUAGE sql AS 'DELETE FROM orders RETURNING 1'",
                 })
        {
            await using var command = data.CreateCommand(statement);
            await command.ExecuteNonQueryAsync();
        }

        return JsonSerializer.Serialize(new { provider = "postgresql", connectionString = connection });
    }

    private static Task<string> RunAsync(string credential, string query, object? settings = null) =>
        ExecuteSqlToolSource.RunAsync(Tools.Plan("execute_sql", settings, "db"), Tools.Activation(credential), query, CancellationToken.None);

    [Fact]
    public async Task A_select_returns_its_rows_a_write_is_refused_the_cap_holds_and_no_answer_holds_the_password()
    {
        var credential = await CredentialAsync();

        var answer = JsonElement.Parse(await RunAsync(credential, "SELECT id, customer FROM orders WHERE id <= 2 ORDER BY id"));
        answer.GetProperty("rowCount").GetInt32().Should().Be(2);
        answer.GetProperty("rows")[1].GetProperty("customer").GetString().Should().Be("customer 2");
        answer.GetProperty("markdown").GetString().Should().Contain("| id | customer |");

        (await RunAsync(credential, "SELECT forget()")).Should().StartWith("The query did not run", "the read-only transaction stops a write a function hides");
        var capped = JsonElement.Parse(await RunAsync(credential, "SELECT id FROM orders ORDER BY id", new { maxRows = 5 }));
        (capped.GetProperty("rowCount").GetInt32(), capped.GetProperty("truncated").GetBoolean()).Should().Be((5, true));
        (await RunAsync(credential, "SELECT count(*) FROM orders, pg_catalog.generate_series(1, 2000000000)", new { timeoutSeconds = 1 })).Should().StartWith("The query did not run");
        var bad = JsonSerializer.Serialize(new { provider = "postgresql", connectionString = new NpgsqlConnectionStringBuilder(JsonElement.Parse(credential).GetProperty("connectionString").GetString()) { Password = "wrong-secret-pw", Database = "nowhere" }.ConnectionString });
        (await RunAsync(bad, "SELECT 1")).Should().StartWith("The query did not run").And.NotContain("wrong-secret-pw");
        var test = await new ExecuteSqlToolSource().TestAsync(Tools.Plan("execute_sql", credential: "db"), Tools.Activation(credential), CancellationToken.None);
        test.Succeeded.Should().BeTrue();
    }
}
