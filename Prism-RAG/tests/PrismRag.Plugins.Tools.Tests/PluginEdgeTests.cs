using System.Net.Mail;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Plugins.Tools.Email;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Plugins.Tools.Scholar;
using PrismRag.Plugins.Tools.Web;
using PrismRag.Plugins.WebSearch.Brave;
using PrismRag.Plugins.WebSearch.SearXng;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>A tool context of the tests: its settings, credentials, client and services as given.</summary>
internal sealed class EdgeContext(JsonElement? settings = null, HttpClient? client = null, IReadOnlyDictionary<string, string>? credentials = null, Func<Type, object?>? services = null) : ToolActivationContext
{
    public override WorkspaceId Workspace { get; } = WorkspaceId.New();

    public override RunId? Run => null;

    public override UserId? User => null;

    public override JsonElement? Settings => settings;

    public override HttpClient HttpClient => client ?? throw new InvalidOperationException("No client.");

    public override ICodeSandbox? Sandbox => null;

    public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => new(credentials?.GetValueOrDefault(kind));

    public override object? GetService(Type serviceType) => services?.Invoke(serviceType);

    public static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
}

/// <summary>The edges of the tool plugins and the search providers: what they do with nothing configured, empty answers and failures (WP-6.8).</summary>
[Trait("Category", "Unit")]
public sealed class PluginEdgeTests : IDisposable
{
    private readonly ProviderHttpScript _script = new();
    private readonly HttpClient _client = KitClients.Kit();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<string> InvokeAsync(IAgentToolProvider provider, ToolActivationContext context, string tool, Dictionary<string, object?> arguments)
    {
        var function = (await provider.CreateToolsAsync(context, Cancellation)).OfType<AIFunction>().Single(made => made.Name == tool);
        return (await function.InvokeAsync(new AIFunctionArguments(arguments), Cancellation))?.ToString() ?? string.Empty;
    }

    [Fact]
    public async Task The_email_tool__says_when_its_settings_are_missing_or_unreadable__or_the_server_refuses()
    {
        var refusing = new Refusing();
        Dictionary<string, object?> mail = new() { ["to"] = "a@example.org", ["subject"] = "s", ["body"] = "b" };

        var missing = await InvokeAsync(new SendEmailToolProvider(refusing), new EdgeContext(), "send_email", mail);
        var unreadable = await InvokeAsync(new SendEmailToolProvider(refusing), new EdgeContext(credentials: new Dictionary<string, string> { ["smtp"] = "not json" }), "send_email", mail);
        var refused = await InvokeAsync(new SendEmailToolProvider(refusing), new EdgeContext(credentials: new Dictionary<string, string> { ["smtp"] = """{"host":"h","port":25,"from":"f@example.org"}""" }), "send_email", mail);

        (missing, unreadable).Should().Be(("The email server's settings are missing or not readable.", "The email server's settings are missing or not readable."));
        refused.Should().Contain("not sent").And.Contain("MailboxBusy");
    }

    [Fact]
    public async Task The_SMTP_sender__signs_in_when_a_user_is_given__and_fails_against_a_closed_port()
    {
        var plugin = new EmailToolPlugin();
        var sender = (ISmtpSender)Activator.CreateInstance(typeof(SendEmailToolProvider).Assembly.GetType("PrismRag.Plugins.Tools.Email.SmtpSender", throwOnError: true)!)!;
        var send = () => sender.SendAsync(new SmtpSettings("127.0.0.1", 1, "f@example.org") { Username = "u", Password = "p", EnableSsl = false }, "a@example.org", "s", "b", Cancellation);

        await send.Should().ThrowAsync<SmtpException>();
        plugin.Should().NotBeNull();
    }

    [Fact]
    public async Task The_dataset_search__says_what_is_missing__and_reports_a_failed_or_empty_search()
    {
        var provider = new RetrievalToolProvider();
        Dictionary<string, object?> query = new() { ["query"] = "q" };
        var datasets = EdgeContext.Json(new { datasets = new[] { DatasetId.New().ToString(), "not-an-id" } });

        var none = await InvokeAsync(provider, new EdgeContext(EdgeContext.Json(new { datasets = Array.Empty<string>() })), "search_datasets", query);
        var noService = await InvokeAsync(provider, new EdgeContext(datasets), "search_datasets", query);
        var failed = await InvokeAsync(provider, new EdgeContext(datasets, services: type => type == typeof(IRetrievalService) ? new Failing() : null), "search_datasets", query);
        var empty = await InvokeAsync(provider, new EdgeContext(datasets, services: type => type == typeof(IRetrievalService) ? new FakeRetrieval() : null), "search_datasets", query);
        var unset = await InvokeAsync(provider, new EdgeContext(), "search_datasets", query);

        none.Should().Be("No dataset is given to this tool.");
        noService.Should().Be("The knowledge base cannot be searched from here.");
        failed.Should().StartWith("The search failed");
        empty.Should().Be("No passage matches.");
        unset.Should().Be("No dataset is given to this tool.");
    }

    [Fact]
    public async Task The_reference_searches__give_nothing_for_empty_answers__and_say_when_a_service_fails()
    {
        var settings = EdgeContext.Json(new { baseUrl = _script.Address.ToString().TrimEnd('/') });
        var context = new EdgeContext(settings, _client);
        var provider = new ScholarToolProvider();
        _script.Enqueue("/w/api.php", new ScriptedHttpResponse(200, """{"batchcomplete":true}"""));
        _script.Enqueue("/api/query", new ScriptedHttpResponse(200, """<feed xmlns="http://www.w3.org/2005/Atom"></feed>""", "application/atom+xml"));
        _script.Enqueue("/entrez/eutils/esearch.fcgi", new ScriptedHttpResponse(200, """{"esearchresult":{"idlist":[]}}"""));
        _script.Enqueue("/search/repositories", new ScriptedHttpResponse(200, """{"items":[{"full_name":"x/y"}]}"""));
        _script.Enqueue("/w/api.php", new ScriptedHttpResponse(500, "down", "text/plain"));
        _script.Enqueue("/search/repositories", new ScriptedHttpResponse(200, "not json"));

        (await InvokeAsync(provider, context, "wikipedia_search", new() { ["query"] = "x" })).Should().Be("[]");
        (await InvokeAsync(provider, context, "arxiv_search", new() { ["query"] = "x" })).Should().Be("[]");
        (await InvokeAsync(provider, context, "pubmed_search", new() { ["query"] = "x" })).Should().Be("[]");
        (await InvokeAsync(provider, context, "github_search", new() { ["query"] = "x" })).Should().Contain("\"stars\":0");
        (await InvokeAsync(provider, context, "wikipedia_search", new() { ["query"] = "x" })).Should().StartWith("The search failed");
        (await InvokeAsync(provider, context, "github_search", new() { ["query"] = "x" })).Should().StartWith("The search failed");
        await FluentActions.Awaiting(() => ScholarToolProvider.SearchAsync(context, "nothing_search", _script.Address, "x", Cancellation)).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task The_reference_searches__read_answers_of_odd_shapes__as_far_as_they_go()
    {
        var context = new EdgeContext(EdgeContext.Json(new { baseUrl = _script.Address.ToString() }), _client);
        var provider = new ScholarToolProvider();
        _script.Enqueue("/w/api.php", new ScriptedHttpResponse(200, """{"query":{"pages":[]}}"""));
        _script.Enqueue("/w/api.php", new ScriptedHttpResponse(200, """{"query":{"pages":{"2":{"index":2,"title":"Second"},"1":{"extract":"No title"},"3":{"index":1,"title":"First page"}}}}"""));
        _script.Enqueue("/api/query", new ScriptedHttpResponse(200, """<feed xmlns="http://www.w3.org/2005/Atom"><entry><author/><summary>  spaced   out </summary></entry></feed>""", "application/atom+xml"));
        _script.Enqueue("/entrez/eutils/esearch.fcgi", new ScriptedHttpResponse(200, """{"other":{}}"""));
        _script.Enqueue("/entrez/eutils/esearch.fcgi", new ScriptedHttpResponse(200, """{"esearchresult":{"idlist":["7","8"]}}"""));
        _script.Enqueue("/entrez/eutils/esummary.fcgi", new ScriptedHttpResponse(200, """{"result":{"7":{"uid":"7","title":"Seven","source":"J Sev","pubdate":"2024"}}}"""));
        _script.Enqueue("/entrez/eutils/esearch.fcgi", new ScriptedHttpResponse(200, """{"esearchresult":{"idlist":["9"]}}"""));
        _script.Enqueue("/entrez/eutils/esummary.fcgi", new ScriptedHttpResponse(200, """{"header":{}}"""));
        _script.Enqueue("/search/repositories", new ScriptedHttpResponse(200, """{"items":{}}"""));
        _script.Enqueue("/search/repositories", new ScriptedHttpResponse(200, """{"items":[{"full_name":"a/b","stargazers_count":"many"},{"full_name":"c/d","stargazers_count":12,"description":"Kept"}]}"""));
        _script.Enqueue("/api/query", new ScriptedHttpResponse(200, "<feed", "application/atom+xml"));

        var pagesNotAnObject = await InvokeAsync(provider, context, "wikipedia_search", new() { ["query"] = "x" });
        var pages = await InvokeAsync(provider, context, "wikipedia_search", new() { ["query"] = "x" });
        var arxiv = await InvokeAsync(provider, context, "arxiv_search", new() { ["query"] = "x" });
        var noSearchResult = await InvokeAsync(provider, context, "pubmed_search", new() { ["query"] = "x" });
        var pubmed = await InvokeAsync(provider, context, "pubmed_search", new() { ["query"] = "x" });
        var noSummary = await InvokeAsync(provider, context, "pubmed_search", new() { ["query"] = "x" });
        var itemsNotAnArray = await InvokeAsync(provider, context, "github_search", new() { ["query"] = "x" });
        var github = await InvokeAsync(provider, context, "github_search", new() { ["query"] = "x" });
        var badAtom = await InvokeAsync(provider, context, "arxiv_search", new() { ["query"] = "x" });
        var blank = await ScholarToolProvider.SearchAsync(context, "arxiv_search", _script.Address, "  ", Cancellation);

        pagesNotAnObject.Should().Be("[]");
        pages.IndexOf("First page", StringComparison.Ordinal).Should().BeLessThan(pages.IndexOf("Second", StringComparison.Ordinal), "pages come in the order the search ranked them");
        pages.Should().Contain("No title", "a page without an index comes last");
        arxiv.Should().Contain("\"summary\":\"spaced out\"").And.Contain("\"authors\":[]").And.Contain("\"title\":null");
        noSearchResult.Should().Be("[]");
        pubmed.Should().Contain("\"journal\":\"J Sev\"").And.Contain("pubmed.ncbi.nlm.nih.gov/7/").And.NotContain("\"8\"");
        noSummary.Should().Be("[]");
        itemsNotAnArray.Should().Be("[]");
        github.Should().Contain("\"stars\":0").And.Contain("\"stars\":12");
        badAtom.Should().StartWith("The search failed");
        blank.Should().Be("Give something to search for.");
    }

    [Fact]
    public async Task Web_search__says_when_no_provider_is_configured__and_a_keyless_one_is_given_no_key()
    {
        var keyless = new FakeSearch();
        Dictionary<string, object?> query = new() { ["query"] = "x" };

        var none = await InvokeAsync(new WebSearchToolProvider([]), new EdgeContext(), "web_search", query);
        var unnamed = await InvokeAsync(new WebSearchToolProvider([keyless]), new EdgeContext(EdgeContext.Json(new { provider = "other" })), "web_search", query);
        var found = await InvokeAsync(new WebSearchToolProvider([keyless]), new EdgeContext(EdgeContext.Json(new { provider = "fake", maxResults = 1 }), credentials: new Dictionary<string, string> { ["api-key"] = "k" }), "web_search", query);

        none.Should().Be("No web search provider is configured.");
        unnamed.Should().Be("The web search provider 'other' is not configured.");
        found.Should().Contain("Ferries");
        (keyless.Requests.Single().ApiKey, keyless.Requests.Single().MaximumResults).Should().Be(((string?)null, 1));
    }

    [Fact]
    public async Task Web_fetch__reads_lists_code_and_plain_text__cuts_a_long_page__and_says_when_a_page_fails()
    {
        var context = new EdgeContext(client: _client);
        _script.Enqueue("/", new ScriptedHttpResponse(200, "<html><body><main><ul><li>first</li></ul><pre><code>x = 1</code></pre></main></body></html>", "text/html"));
        _script.Enqueue("/notes.txt", new ScriptedHttpResponse(200, new string('n', WebFetchToolProvider.MaximumCharacters + 5), "text/plain"));
        _script.Enqueue("/gone", new ScriptedHttpResponse(404, "missing", "text/plain"));

        var page = await WebFetchToolProvider.FetchAsync(context, _script.Address.ToString(), Cancellation);
        var text = await WebFetchToolProvider.FetchAsync(context, new Uri(_script.Address, "notes.txt").ToString(), Cancellation);
        var gone = await WebFetchToolProvider.FetchAsync(context, new Uri(_script.Address, "gone").ToString(), Cancellation);
        var refused = await WebFetchToolProvider.FetchAsync(context, "http://127.0.0.1:1/", Cancellation);
        var port = await WebFetchToolProvider.FetchAsync(new EdgeContext(client: KitClients.Factory.CreateClient("failing-port")), "http://example.invalid/", Cancellation);

        page.Should().Contain("- first").And.Contain("x = 1");
        text.Should().EndWith("[The page was cut.]");
        gone.Should().Be("The page answered 404.");
        refused.Should().StartWith("The page could not be fetched");
        port.Should().StartWith("The page could not be fetched");
    }

    [Fact]
    public async Task SearXNG__needs_an_endpoint__sends_the_language__and_maps_dates__and_skips_results_without_an_address()
    {
        var unset = () => new SearXngProvider(KitClients.Factory, new SearXngOptions()).SearchAsync(new WebSearchRequest("q"), Cancellation);
        var provider = new SearXngProvider(KitClients.Factory, new SearXngOptions { Endpoint = _script.Address });
        _script.Enqueue("/search", new ScriptedHttpResponse(200, """{"results":[{"title":"A","url":"https://example.org/a","publishedDate":"2024-05-01T00:00:00"},{"title":"B","url":"not a url"},{"url":"https://example.org/c"}]}"""));
        _script.Enqueue("/search", new ScriptedHttpResponse(200, """{"answers":[]}"""));
        _script.Enqueue("/search", new ScriptedHttpResponse(400, "{}"));
        _script.Enqueue("/search", new ScriptedHttpResponse(200, "not json"));
        _script.Enqueue("/search", new ScriptedHttpResponse(200, "{}") { Delay = TimeSpan.FromSeconds(3) });

        await unset.Should().ThrowAsync<PermanentPortException>();
        var results = await provider.SearchAsync(new WebSearchRequest("q") { Language = "fr" }, Cancellation);
        (await provider.SearchAsync(new WebSearchRequest("q"), Cancellation)).Should().BeEmpty();
        await FluentActions.Awaiting(() => provider.SearchAsync(new WebSearchRequest("q"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => provider.SearchAsync(new WebSearchRequest("q"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => new SearXngProvider(KitClients.Factory, new SearXngOptions { Endpoint = _script.Address, Timeout = TimeSpan.FromMilliseconds(300) }).SearchAsync(new WebSearchRequest("q"), Cancellation)).Should().ThrowAsync<TimeoutPortException>();

        results.Should().ContainSingle().Which.PublishedAt.Should().NotBeNull();
        _script.Requests[0].Query.Should().Contain("language=fr");
        new SearXngPlugin().Should().NotBeNull();
    }

    [Fact]
    public async Task Brave__reveals_a_key_given_by_reference__sends_the_language_and_country__and_reads_an_answer_without_results()
    {
        var provider = new BraveSearchProvider(KitClients.Factory, new BraveOptions { Endpoint = new Uri(_script.Address, "res/v1/") }, new Secrets());
        _script.Enqueue("/res/v1/web/search", new ScriptedHttpResponse(200, """{"web":{"results":[{"title":"A","url":"https://example.org/a"},{"url":"https://example.org/b"}]}}"""));
        _script.Enqueue("/res/v1/web/search", new ScriptedHttpResponse(200, """{"query":{}}"""));

        var results = await provider.SearchAsync(new WebSearchRequest("q") { Credential = new SecretRef("ref"), Language = "de", Region = "AT" }, Cancellation);
        var none = await provider.SearchAsync(new WebSearchRequest("q") { ApiKey = "k" }, Cancellation);

        results.Should().ContainSingle().Which.Snippet.Should().BeEmpty();
        none.Should().BeEmpty();
        _script.Requests[0].Headers["X-Subscription-Token"].Should().Be("revealed-key");
        _script.Requests[0].Query.Should().Contain("search_lang=de").And.Contain("country=AT");
        new BravePlugin().Should().NotBeNull();
        new BraveSearchProvider(KitClients.Factory, new BraveOptions()).Descriptor.RequiresCredential.Should().BeTrue();
    }

    public void Dispose()
    {
        _script.Dispose();
        _client.Dispose();
    }

    private sealed class Refusing : ISmtpSender
    {
        public Task SendAsync(SmtpSettings settings, string to, string subject, string body, CancellationToken cancellationToken) => throw new SmtpException(SmtpStatusCode.MailboxBusy);
    }

    private sealed class Failing : IRetrievalService
    {
        public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Failure<RetrievalResponse>(Error.NotFound("dataset.not_found", "Gone.")));

        public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }

    private sealed class Secrets : ISecretStore
    {
        public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken) => Task.FromResult("revealed-key");

        public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RotateKeysAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
