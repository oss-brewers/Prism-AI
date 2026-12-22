using System.Net;
using System.Text;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Client.Tests;

[Trait("Category", "Unit")]
public sealed class ClientHandlerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Answers each request with the function given, and keeps what it was sent.</summary>
    private sealed class Recording(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_session__fetches_the_anti_forgery_token_once_and_sends_it_in_the_header_it_names()
    {
        var transport = new Recording(request => request.RequestUri!.AbsolutePath == "/api/v1/auth/antiforgery"
            ? Json("""{ "token": "t1", "headerName": "X-Custom-Token" }""")
            : new HttpResponseMessage(HttpStatusCode.NoContent));
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com/"), Transport = transport, Workspace = "ws_1" });

        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);
        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);

        transport.Requests.Select(request => request.RequestUri!.AbsolutePath).Should().Equal("/api/v1/auth/antiforgery", "/api/v1/auth/sign-out", "/api/v1/auth/sign-out");
        transport.Requests.Skip(1).Should().OnlyContain(request => request.Headers.GetValues("X-Custom-Token").Single() == "t1" && request.Headers.GetValues(PrismRagClient.WorkspaceHeader).Single() == "ws_1");
        client.Workspace.Should().Be("ws_1");
    }

    [Fact]
    public async Task A_new_session__gets_a_new_token_and_its_cookie_is_kept()
    {
        var tokens = 0;
        var transport = new Recording(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/antiforgery")
            {
                return Json($$"""{ "token": "t{{++tokens}}" }""");
            }

            var signedIn = new HttpResponseMessage(HttpStatusCode.NoContent);
            signedIn.Headers.Add("Set-Cookie", "prismrag_session=abc; path=/; secure; httponly");
            return signedIn;
        });
        var cookies = new CookieContainer();
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), Transport = transport, Cookies = cookies });

        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = "a@example.com", Password = "p" }, cancellationToken: Cancellation);
        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);

        tokens.Should().Be(2, "the token belongs to the session it was issued in");
        transport.Requests.Last().Headers.GetValues("X-CSRF-TOKEN").Single().Should().Be("t2", "the header is named X-CSRF-TOKEN when the server names none");
        transport.Requests.Last().Headers.GetValues("Cookie").Single().Should().Be("prismrag_session=abc");
        cookies.GetCookies(new Uri("https://rag.example.com"))["prismrag_session"]!.Value.Should().Be("abc");
    }

    [Theory]
    [InlineData("__Host-")]
    [InlineData("")]
    public async Task A_session__keeps_its_cookies_and_token_by_either_name__and_only_a_new_session_cookie_asks_for_a_new_token(string prefix)
    {
        var tokens = 0;
        var transport = new Recording(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/antiforgery")
            {
                var issued = Json($$"""{ "token": "t{{++tokens}}" }""");
                issued.Headers.Add("Set-Cookie", $"{prefix}prismrag_antiforgery=a{tokens}; path=/; secure; samesite=strict; httponly");
                return issued;
            }

            var answer = new HttpResponseMessage(HttpStatusCode.NoContent);
            answer.Headers.Add("Set-Cookie", request.RequestUri.AbsolutePath == "/api/v1/auth/sign-in"
                ? $"{prefix}prismrag_session=abc; path=/; secure; samesite=lax; httponly"
                : $"{prefix}prismrag_antiforgery=again; path=/; secure; samesite=strict; httponly");
            return answer;
        });
        var cookies = new CookieContainer();
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), Transport = transport, Cookies = cookies });

        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);
        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);
        tokens.Should().Be(1, "an answer that sets only the anti-forgery cookie starts no new session");
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = "a@example.com", Password = "p" }, cancellationToken: Cancellation);
        await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);

        tokens.Should().Be(2, "the session cookie starts a session, which needs a token of its own");
        cookies.GetCookies(new Uri("https://rag.example.com"))[$"{prefix}prismrag_session"]!.Value.Should().Be("abc");
        transport.Requests.Last().Headers.GetValues("Cookie").Single().Should().Contain($"{prefix}prismrag_session=abc");
    }

    [Fact]
    public async Task A_refused_anti_forgery_token__fails_the_request()
    {
        var transport = new Recording(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), Transport = transport, MaxRetries = 0 });

        var call = async () => await client.V1.Auth.SignOut.PostAsync(cancellationToken: Cancellation);

        (await call.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Options__set_the_timeout_and_refuse_a_negative_retry_count()
    {
        using var http = PrismRagClient.CreateHttpClient(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Timeout = TimeSpan.FromSeconds(7) });

        http.Timeout.Should().Be(TimeSpan.FromSeconds(7));
        FluentActions.Invoking(() => PrismRagClient.CreateHttpClient(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), MaxRetries = -1 }))
            .Should().Throw<ArgumentOutOfRangeException>();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_stream__resumes_from_the_last_id_the_server_sent_and_waits_as_it_asked()
    {
        var calls = 0;
        var transport = new Recording(request =>
        {
            calls++;
            var body = calls == 1 ? "retry: 1\nid: 4\ndata: four\n\n" : "data: five\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(calls == 1 ? new DroppingAfter(body) : new MemoryStream(Encoding.UTF8.GetBytes(body))) };
        });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Transport = transport, MaxRetries = 0 });

        var events = new List<ServerEvent>();
        await foreach (var item in client.StreamEventsAsync("/api/v1/operations/1/events", cancellationToken: Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Data).Should().Equal("four", "five");
        transport.Requests[1].Headers.GetValues("Last-Event-ID").Single().Should().Be("4");
        FluentActions.Invoking(() => client.StreamEventsAsync(" ")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task A_posted_stream__sends_the_body_and_reads_the_events__and_a_refusal_is_thrown_as_its_problem()
    {
        const string Stream = "event: delta\ndata: {\"text\":\"Hi\"}\n\nevent: done\ndata: {}\n\n";
        string? sent = null;
        var transport = new Recording(request =>
        {
            sent = request.Content!.ReadAsStringAsync(Cancellation).GetAwaiter().GetResult();
            return sent.Contains("refused", StringComparison.Ordinal)
                ? Json("""{ "status": 400, "title": "Failed", "detail": "Write a prompt.", "code": "validation.failed" }""", HttpStatusCode.BadRequest)
                : sent.Contains("broken", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("upstream", Encoding.UTF8, "text/plain") }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Stream, Encoding.UTF8, "text/event-stream") };
        });
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = new Uri("https://rag.example.com"), ApiKey = "k", Transport = transport, MaxRetries = 0 });

        var events = new List<ServerEvent>();
        await foreach (var item in client.PostEventsAsync("/api/v1/models/chat", new PlaygroundChatRequest { Model = "m@i@p", Prompt = "Hello" }, Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Event).Should().Equal("delta", "done");
        sent.Should().Contain("\"prompt\":\"Hello\"");
        transport.Requests[0].Headers.Accept.ToString().Should().Contain("text/event-stream");
        var refused = async () => await client.PostEventsAsync("/api/v1/models/chat", new PlaygroundChatRequest { Model = "m@i@p", Prompt = "refused" }, Cancellation).ToListAsync(Cancellation);
        var problem = (await refused.Should().ThrowAsync<Problem>()).Which;
        problem.Code.Should().Be("validation.failed");
        problem.ResponseStatusCode.Should().Be(400);
        var broken = async () => await client.PostEventsAsync("/api/v1/models/chat", new PlaygroundChatRequest { Model = "m@i@p", Prompt = "broken" }, Cancellation).ToListAsync(Cancellation);
        (await broken.Should().ThrowAsync<Problem>()).Which.ResponseStatusCode.Should().Be(502);
    }

    private sealed class DroppingAfter(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            return read > 0 ? read : throw new IOException("The connection dropped.");
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ProblemsTests
{
    [Fact]
    public void Describe__puts_the_detail_the_code_the_fields_and_the_trace_in_one_line()
    {
        var problem = new Problem { Detail = "Check the fields.", Code = "validation.failed", TraceId = "4bf9", Errors = new Problem_errors() };
        problem.Errors.AdditionalData["scopes"] = new List<object> { "Choose a scope.", "Scopes are lower case." };
        problem.Errors.AdditionalData["name"] = "Enter a name.";
        problem.Errors.AdditionalData["limit"] = 3;

        problem.Describe().Should().Be("Check the fields. (validation.failed) limit: 3 name: Enter a name. scopes: Choose a scope. Scopes are lower case. [trace 4bf9]");
    }

    [Fact]
    public void Describe__falls_back_to_the_title_then_the_status()
    {
        new Problem { Title = "Not Found" }.Describe().Should().Be("Not Found");
        new Problem { ResponseStatusCode = 502 }.Describe().Should().Be("The request failed with 502.");
        new Problem().FieldErrors().Should().BeEmpty();
    }
}
