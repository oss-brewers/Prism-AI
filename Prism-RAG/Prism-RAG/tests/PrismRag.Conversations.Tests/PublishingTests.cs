using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Client;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Data;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>The completions host with the text and PDF parsers, for attachments.</summary>
public sealed class AttachmentsHost(PostgresFixture server) : CompletionsHost(server)
{
    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
    {
        ["PrismRag:Plugins:Load:Enabled:6"] = "parsing.text",
        ["PrismRag:Plugins:Load:Enabled:7"] = "parsing.pdf",
    };

    protected override ApiTestHostOptions Options
    {
        get
        {
            var options = base.Options;
            return new ApiTestHostOptions
            {
                Settings = options.Settings,
                Configure = options.Configure,
                Plugins = [.. options.Plugins, typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Parsing.Pdf.ParsingPdfPlugin).Assembly],
            };
        }
    }
}

/// <summary>What the WP-6.14 tests share.</summary>
internal static class Publishing
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(PrismRagClient client, string path, string name, byte[] content, string mediaType)
    {
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        using var response = await client.Http.PostAsync(new Uri($"{path}?name={Uri.EscapeDataString(name)}", UriKind.Relative), body, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public static string Seen(ScriptedChatRequest request) =>
        string.Join("\n", request.Messages.Select(message => message.Text)) + "\n" + request.Options?.Instructions;
}

[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ChatAttachmentTests : IClassFixture<AttachmentsHost>, IDisposable
{
    private readonly AttachmentsHost _fixture;

    public ChatAttachmentTests(AttachmentsHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task An_attached_PDF__is_answerable_without_touching_any_dataset()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Reader" });
        var (uploaded, attachment) = await Publishing.UploadAsync(owner, $"api/v1/assistants/{assistant}/attachments", "report.pdf", Fixtures.DocumentBytes("report.pdf"), "application/pdf");
        var (_, datasets, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets");
        var client = _fixture.Answer("Growth was twelve percent.");

        var (status, answer, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "What was the growth?", stream = false, attachments = new[] { attachment.GetProperty("id").GetString() } });
        var (read, readBack, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}/attachments/{attachment.GetProperty("id").GetString()}");
        var (_, datasetsAfter, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets");

        uploaded.Should().Be(HttpStatusCode.Created, attachment.ToString());
        attachment.GetProperty("kind").GetString().Should().Be("document");
        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        Publishing.Seen(client.Requests.Single()).Should().Contain("twelve percent").And.Contain("## report.pdf");
        read.Should().Be(HttpStatusCode.OK);
        readBack.GetProperty("name").GetString().Should().Be("report.pdf");
        datasetsAfter.ToString().Should().Be(datasets.ToString(), "the attachment is used for the conversation only");
    }

    [Fact]
    public async Task An_image__for_a_model_without_vision__is_refused__and_unknown_or_unreadable_attachments_are_refused()
    {
        using var owner = await _fixture.OwnerAsync();
        using var member = await _fixture.MemberAsync("editor");
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Looker" });
        var (_, image) = await Publishing.UploadAsync(owner, $"api/v1/assistants/{assistant}/attachments", "chart.png", [0x89, 0x50, 0x4E, 0x47], "image/png");
        var (unreadable, _) = await Publishing.UploadAsync(owner, $"api/v1/assistants/{assistant}/attachments", "data.xyz", Encoding.UTF8.GetBytes("?"), "application/octet-stream");
        var (empty, _) = await Publishing.UploadAsync(owner, $"api/v1/assistants/{assistant}/attachments", "empty.txt", [], "text/plain");
        var (unnamed, _) = await Publishing.UploadAsync(owner, $"api/v1/assistants/{assistant}/attachments", " ", Encoding.UTF8.GetBytes("x"), "text/plain");

        var (vision, visionBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "What does it show?", stream = false, attachments = new[] { image.GetProperty("id").GetString() } });
        var (unknown, unknownBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "And this?", stream = false, attachments = new[] { IdFactory.System.NewGuid().ToString() } });
        var (malformed, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "And this?", stream = false, attachments = new[] { "not-an-id" } });
        var (someoneElses, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}/attachments/{IdFactory.System.NewGuid()}");

        image.GetProperty("kind").GetString().Should().Be("image");
        vision.Should().Be(HttpStatusCode.UnprocessableEntity, visionBody.ToString());
        visionBody.GetProperty("code").GetString().Should().Be(PrismRag.AI.Context.AttachmentContextProvider.VisionRequiredCode);
        unknown.Should().Be(HttpStatusCode.NotFound);
        unknownBody.GetProperty("code").GetString().Should().Be(CompletionErrors.AttachmentNotFound);
        malformed.Should().Be(HttpStatusCode.NotFound);
        unreadable.Should().Be(HttpStatusCode.UnprocessableEntity);
        empty.Should().Be(HttpStatusCode.BadRequest);
        unnamed.Should().Be(HttpStatusCode.BadRequest);
        someoneElses.Should().Be(HttpStatusCode.NotFound);
    }
}

[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class PublicAssistantEndpointsTests : IClassFixture<CompletionsHost>, IDisposable
{
    private const string Origin = "https://shop.example.com";

    private readonly CompletionsHost _fixture;

    public PublicAssistantEndpointsTests(CompletionsHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task An_embed_token__opens_its_public_assistant_only__from_its_origins__and_each_visitor_has_their_own_conversations()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Shop helper", greeting = "Hello!" });
        var other = await CompletionsHost.AssistantAsync(owner, new { name = "Other" });
        var (refusedToken, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{assistant}/publishing", new { @public = true })).Status.Should().Be(HttpStatusCode.OK);
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{other}/publishing", new { @public = true })).Status.Should().Be(HttpStatusCode.OK);
        var token = await IssueAsync(owner, assistant);
        using var first = Visitor(token, "visitor-one");
        using var second = Visitor(token, "visitor-two");
        using var elsewhere = Visitor(token, "visitor-one", "https://evil.example.com");
        using var nameless = Visitor(token, null);
        // The public page in a widget's frame reads from the platform's own origin, and a browser sends no Origin then.
        using var framed = Visitor(token, "visitor-one", origin: null, fetchSite: "same-origin");
        using var unsaid = Visitor(token, "visitor-one", origin: null);

        var (described, description) = await SendAsync(first, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");
        var (otherAssistant, _) = await SendAsync(first, HttpMethod.Get, $"api/v1/public/assistants/{other}");
        var (wrongOrigin, _) = await SendAsync(elsewhere, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");
        var (fromFrame, _) = await SendAsync(framed, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");
        var (fromNowhere, _) = await SendAsync(unsaid, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");
        _fixture.Answer("We open at nine.");
        var (asked, answer) = await SendAsync(first, HttpMethod.Post, $"api/v1/public/assistants/{assistant}/completions", new { question = "When do you open?", stream = false });
        var conversation = answer.GetProperty("conversation").GetProperty("id").GetString();
        var (_, firstList) = await SendAsync(first, HttpMethod.Get, $"api/v1/public/assistants/{assistant}/conversations");
        var (_, secondList) = await SendAsync(second, HttpMethod.Get, $"api/v1/public/assistants/{assistant}/conversations");
        var (stolen, _) = await SendAsync(second, HttpMethod.Post, $"api/v1/public/assistants/{assistant}/completions", new { question = "And on Sunday?", stream = false, conversation });
        var (noVisitor, noVisitorBody) = await SendAsync(nameless, HttpMethod.Post, $"api/v1/public/assistants/{assistant}/completions", new { question = "Hi", stream = false });
        var (_, ownerList, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}/conversations");
        var (uploaded, attachment) = await Publishing.UploadAsync(first, $"api/v1/public/assistants/{assistant}/attachments", "photo.png", [0x89, 0x50], "image/png");
        var (ownerCannotUse, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}/attachments/{attachment.GetProperty("id").GetString()}");
        var (managementRefused, _) = await SendAsync(first, HttpMethod.Get, $"api/v1/assistants/{assistant}/conversations");
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{assistant}/publishing", new { @public = false })).Status.Should().Be(HttpStatusCode.OK);
        var (closed, _) = await SendAsync(first, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");

        refusedToken.Should().Be(HttpStatusCode.Conflict, "an assistant is opened to the public before its tokens are issued");
        described.Should().Be(HttpStatusCode.OK, description.ToString());
        description.GetProperty("name").GetString().Should().Be("Shop helper");
        description.GetProperty("greeting").GetString().Should().Be("Hello!");
        otherAssistant.Should().Be(HttpStatusCode.NotFound, "a token opens its own assistant only");
        wrongOrigin.Should().Be(HttpStatusCode.NotFound, "a token is used from its origins only");
        fromFrame.Should().Be(HttpStatusCode.OK, "a same-origin request of the platform's own page is admitted without an Origin");
        fromNowhere.Should().Be(HttpStatusCode.NotFound, "a request that says nothing of where it comes from is not");
        asked.Should().Be(HttpStatusCode.OK, answer.ToString());
        answer.GetProperty("answer").GetProperty("content").GetString().Should().Be("We open at nine.");
        firstList.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Equal(conversation);
        secondList.EnumerateArray().Should().BeEmpty("a visitor sees their own conversations only");
        stolen.Should().Be(HttpStatusCode.NotFound);
        noVisitor.Should().Be(HttpStatusCode.BadRequest, noVisitorBody.ToString());
        noVisitorBody.GetProperty("code").GetString().Should().Be(ConversationsErrors.VisitorMissing);
        ownerList.GetProperty("items").EnumerateArray().Should().NotContain(item => item.GetProperty("id").GetString() == conversation, "a visitor's conversations are kept apart from the owner's");
        uploaded.Should().Be(HttpStatusCode.Created, attachment.ToString());
        ownerCannotUse.Should().Be(HttpStatusCode.NotFound, "a visitor's attachment is theirs");
        managementRefused.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        closed.Should().Be(HttpStatusCode.NotFound, "a closed assistant opens to no token");
    }

    [Fact]
    public async Task A_revoked_token__opens_nothing__and_publishing_reads_back()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Revoked" });
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{assistant}/publishing", new { @public = true })).Status.Should().Be(HttpStatusCode.OK);
        var (_, settings, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}/publishing");
        var (issued, body, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        using var visitor = Visitor(body.GetProperty("token").GetString()!, "v");

        var (before, _) = await SendAsync(visitor, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");
        var (revoked, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/assistants/{assistant}/embed-tokens/{body.GetProperty("id").GetString()}");
        var (after, _) = await SendAsync(visitor, HttpMethod.Get, $"api/v1/public/assistants/{assistant}");

        settings.GetProperty("public").GetBoolean().Should().BeTrue();
        issued.Should().Be(HttpStatusCode.Created);
        before.Should().Be(HttpStatusCode.OK);
        revoked.Should().Be(HttpStatusCode.NoContent);
        after.Should().Be(HttpStatusCode.NotFound);
    }

    private static DateTimeOffset Later() => TimeProvider.System.GetUtcNow().AddDays(7);

    private static async Task<string> IssueAsync(PrismRagClient owner, string assistant)
    {
        var (status, body, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("token").GetString()!;
    }

    private PrismRagClient Visitor(string token, string? visitor, string? origin = Origin, string? fetchSite = null)
    {
        var client = _fixture.Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null)
        {
            client.Http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", origin);
        }

        if (fetchSite is not null)
        {
            client.Http.DefaultRequestHeaders.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
        }

        if (visitor is not null)
        {
            client.Http.DefaultRequestHeaders.Add(PublicVisitors.Header, visitor);
        }

        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Publishing.Cancellation);
        var text = await response.Content.ReadAsStringAsync(Publishing.Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}

[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class FeedbackExportTests : IClassFixture<CompletionsHost>, IDisposable
{
    private readonly CompletionsHost _fixture;

    public FeedbackExportTests(CompletionsHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task The_export__has_the_ratings_and_comments_of_the_answers_in_its_range()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Rated" });
        _fixture.Answer("=SUM(A1) is a formula, not an answer.");
        var (_, first, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "What is, \"quoted\", here?", stream = false });
        _fixture.Answer("Unrated.");
        var conversation = first.GetProperty("conversation").GetProperty("id").GetString();
        await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "And then?", stream = false, conversation });
        var message = first.GetProperty("answer").GetProperty("id").GetString();
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{assistant}/conversations/{conversation}/messages/{message}/feedback", new { rating = -1, comment = "Wrong, try again" })).Status.Should().Be(HttpStatusCode.OK);

        var inRange = await ExportAsync(owner, assistant, $"?from={Uri.EscapeDataString(TimeProvider.System.GetUtcNow().AddHours(-1).ToString("O"))}");
        var outOfRange = await ExportAsync(owner, assistant, $"?to={Uri.EscapeDataString(TimeProvider.System.GetUtcNow().AddDays(-1).ToString("O"))}");
        using var member = await _fixture.MemberAsync("editor");
        using var notTheirs = await member.Http.GetAsync(new Uri($"api/v1/assistants/{assistant}/feedback:export", UriKind.Relative), Publishing.Cancellation);

        var lines = inRange.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        lines[0].Should().Be("conversation_id,message_id,answered_at,rating,comment,question,answer");
        lines.Should().HaveCount(2, "only the rated answer is exported");
        lines[1].Should().Contain(message!).And.Contain(",-1,").And.Contain("\"Wrong, try again\"").And.Contain("\"What is, \"\"quoted\"\", here?\"").And.Contain("'=SUM(A1)");
        outOfRange.TrimEnd('\r', '\n').Split('\n').Should().ContainSingle("the range holds no rated answer");
        notTheirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_range__holds_an_answer_given_at_its_start_but_not_one_at_its_end__and_the_answers_come_in_the_order_they_were_given()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Ranged" });
        _fixture.Answer("First answer.");
        var (_, first, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "One?", stream = false });
        var conversation = first.GetProperty("conversation").GetProperty("id").GetString();
        _fixture.Answer("Second answer.");
        var (_, second, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/assistants/{assistant}/completions", new { question = "Two?", stream = false, conversation });
        var answers = new[] { first, second }.Select(body => body.GetProperty("answer").GetProperty("id").GetString()!).ToList();
        foreach (var answer in answers.AsEnumerable().Reverse())
        {
            (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/assistants/{assistant}/conversations/{conversation}/messages/{answer}/feedback", new { rating = 1 })).Status.Should().Be(HttpStatusCode.OK);
        }

        var all = Rows(await ExportAsync(owner, assistant, string.Empty));
        var firstAnsweredAt = Uri.EscapeDataString(all[0][2]);
        var fromFirst = Rows(await ExportAsync(owner, assistant, $"?from={firstAnsweredAt}"));
        var toFirst = Rows(await ExportAsync(owner, assistant, $"?to={firstAnsweredAt}"));

        all.Select(row => row[1]).Should().Equal(answers, "the answers come in the order they were given, not rated");
        all.Select(row => row[5]).Should().Equal("One?", "Two?");
        fromFirst.Select(row => row[1]).Should().Equal(answers, "an answer given at the start of the range is in it");
        toFirst.Should().BeEmpty("an answer given at the end of the range is not in it");
    }

    private static List<string[]> Rows(string csv) =>
        [.. csv.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n').Skip(1).Select(line => line.Split(','))];

    private static async Task<string> ExportAsync(PrismRagClient client, string assistant, string query)
    {
        using var response = await client.Http.GetAsync(new Uri($"api/v1/assistants/{assistant}/feedback:export{query}", UriKind.Relative), Publishing.Cancellation);
        var text = await response.Content.ReadAsStringAsync(Publishing.Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        return text;
    }
}

/// <summary>The text an attached document gives a question, and the cells of the feedback export.</summary>
[Trait("Category", "Unit")]
public sealed class AttachmentTextAndExportCellTests
{
    [Fact]
    public void A_documents_text__is_its_blocks_text__a_blank_line_between_them__and_nothing_from_blocks_without_text()
    {
        var document = new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "pdf", ParserId = "pdf.layout", ParserVersion = "1.0.0" },
            Blocks =
            [
                new HeadingBlock(1, "Report") { Order = 0 },
                new ParagraphBlock("Revenue grew.") { Order = 1 },
                new ListItemBlock(0, false, "A point") { Order = 2 },
                new CodeBlock("csharp", "var x = 1;") { Order = 3 },
                new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(2), null, "Welcome.") { Order = 4 },
                new FormulaBlock("E = mc^2", "E equals m c squared") { Order = 5 },
                new FormulaBlock("a^2") { Order = 6 },
                new FigureBlock("img1", "Figure 1") { Order = 7 },
                new FigureBlock("img2", null, "A chart.") { Order = 8 },
                new FigureBlock("img3", null, null, "Scanned words") { Order = 9 },
                new FigureBlock("img4") { Order = 10 },
                new TableBlock("<table></table>", [], "Table 1") { Order = 11 },
                new TableBlock("<table><tr><td>2</td></tr></table>", []) { Order = 12 },
                new HeaderFooterBlock(true, "Confidential") { Order = 13 },
                new ParagraphBlock("   ") { Order = 14 },
            ],
        };

        ChatAttachments.TextOf(document).Split("\n\n").Should().Equal(
            "Report", "Revenue grew.", "A point", "var x = 1;", "Welcome.", "E equals m c squared", "a^2", "Figure 1", "A chart.", "Scanned words",
            "Table 1\n<table></table>", "<table><tr><td>2</td></tr></table>");
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("a, b", "\"a, b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("\"quoted\"", "\"\"\"quoted\"\"\"")]
    [InlineData(",lead", "\",lead\"")]
    public void An_export_cell__is_quoted_when_it_must_be__and_never_read_as_a_formula(string? value, string cell) =>
        FeedbackExport.Cell(value).Should().Be(cell);
}
