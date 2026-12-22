using System.Net;
using System.Text;

namespace PrismRag.Cli.Tests;

/// <summary>A request the CLI sent to a <see cref="ScriptedDeployment"/>: its method, path, query, body and entity tag.</summary>
internal sealed record SentRequest(string Method, string Path, string Query, string Body, string? IfMatch, string? ContentType)
{
    /// <summary>The method and path, such as <c>GET /api/v1/agents</c>.</summary>
    public string Route => $"{Method} {Path}";
}

/// <summary>
/// A deployment that answers the routes a test scripts, each with a body of its shape, an event stream, bytes or a
/// problem, and keeps every request the CLI sent. A route is a method and a path, with or without its query; the one
/// with the query wins. A route nobody scripted answers 404 with a problem document.
/// </summary>
internal sealed class ScriptedDeployment : HttpMessageHandler
{
    /// <summary>The server the tests sign in to.</summary>
    public const string Server = "https://rag.example.com";

    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public ScriptedDeployment()
    {
        Json("GET /api/v1/me", """{"id":"usr_1","email":"ops@example.com","displayName":"Ops","isPlatformAdmin":true}""");
        Json("GET /api/v1/workspaces", """[{"id":"ws_1","name":"Personal","role":"owner","isPersonal":true}]""");
    }

    public List<SentRequest> Requests { get; } = [];

    /// <summary>The routes the CLI called, in order, such as <c>GET /api/v1/agents</c>.</summary>
    public IEnumerable<string> Routes => Requests.Select(request => request.Route);

    /// <summary>Answers a route with a JSON body, or with 204 when the body is empty.</summary>
    public ScriptedDeployment Json(string route, string body, HttpStatusCode status = HttpStatusCode.OK, string? entityTag = null)
    {
        _routes[route] = () =>
        {
            var response = new HttpResponseMessage(body.Length == 0 && status == HttpStatusCode.OK ? HttpStatusCode.NoContent : status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (entityTag is not null)
            {
                response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(entityTag);
            }

            return response;
        };
        return this;
    }

    /// <summary>Answers a route with a problem document.</summary>
    public ScriptedDeployment Problem(string route, HttpStatusCode status, string code, string detail)
    {
        _routes[route] = () => new HttpResponseMessage(status)
        {
            Content = new StringContent($$"""{"title":"Refused.","status":{{(int)status}},"detail":"{{detail}}","code":"{{code}}"}""", Encoding.UTF8, "application/problem+json"),
        };
        return this;
    }

    /// <summary>Answers a route with a body that is not JSON.</summary>
    public ScriptedDeployment Text(string route, string body, HttpStatusCode status, string mediaType = "text/plain")
    {
        _routes[route] = () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        return this;
    }

    /// <summary>Answers a route with bytes of a media type.</summary>
    public ScriptedDeployment Bytes(string route, byte[] content, string mediaType)
    {
        _routes[route] = () =>
        {
            var body = new ByteArrayContent(content);
            body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
        };
        return this;
    }

    /// <summary>Answers a route with a stream of server-sent events.</summary>
    public ScriptedDeployment Events(string route, params (string Event, string Data)[] events)
    {
        var text = new StringBuilder();
        foreach (var (name, data) in events)
        {
            text.Append("event: ").Append(name).Append('\n').Append("data: ").Append(data).Append("\n\n");
        }

        _routes[route] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text.ToString(), Encoding.UTF8, "text/event-stream") };
        return this;
    }

    /// <summary>A CLI signed in to this deployment with an API key.</summary>
    public async Task<CliRunner> SignedInAsync(string? workingDirectory = null)
    {
        var cli = new CliRunner(() => this) { WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory };
        var login = await cli.RunAsync($"auth login --server {Server} --api-key-stdin", "prismrag_placeholder");
        login.ExitCode.Should().Be(0, login.Error);
        Requests.Clear();
        return cli;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var body = request.Content is null || request.Content is MultipartContent ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new SentRequest(
            request.Method.Method,
            Uri.UnescapeDataString(uri.AbsolutePath),
            uri.Query,
            body,
            request.Headers.IfMatch.FirstOrDefault()?.Tag,
            request.Content?.Headers.ContentType?.MediaType));

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (_routes.TryGetValue($"{request.Method.Method} {path}{uri.Query}", out var withQuery) || _routes.TryGetValue($"{request.Method.Method} {path}", out withQuery))
        {
            return withQuery();
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"title":"Not found.","status":404,"code":"test.not_found"}""", Encoding.UTF8, "application/problem+json"),
        };
    }
}
