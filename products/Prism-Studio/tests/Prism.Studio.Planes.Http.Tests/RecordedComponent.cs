using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>A request a recorded component received.</summary>
public sealed record Received(HttpMethod Method, string PathAndQuery, string? Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>A component that answers by a function of the request and keeps what it received.</summary>
public sealed class RecordedComponent : HttpMessageHandler
{
    private readonly Func<Received, CancellationToken, Task<HttpResponseMessage>> _answer;

    public RecordedComponent(Func<Received, HttpResponseMessage> answer)
        : this((r, _) => Task.FromResult(answer(r)))
    {
    }

    public RecordedComponent(Func<Received, CancellationToken, Task<HttpResponseMessage>> answer) => _answer = answer;

    public ConcurrentQueue<Received> Requests { get; } = new();

    public Received Last => Requests.Last();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var received = new Received(request.Method, request.RequestUri!.PathAndQuery, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken), headers);
        Requests.Enqueue(received);
        return await _answer(received, cancellationToken);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    public static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
}

/// <summary>Tokens that name their audience and subject, so that a test can see which a call carried.</summary>
public sealed class NamedTokens : IServiceTokenSource
{
    public ValueTask<string> MintAsync(Principal principal, string audience, CancellationToken ct) => ValueTask.FromResult($"{audience}:{principal.Workspace.Value}:{principal.Subject}");
}

public static class Rig
{
    public static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["approvers"] }
        .WithPermissions(["gateway.settings.read", "gateway.settings.write", "runs.read", "runs.start", "prism.workflow.erase", "prism.workflow.erase-tenant"]);

    public static readonly Principal Viewer = new Principal(new WorkspaceId("acme"), "user:vic", PrincipalKind.User).WithPermissions(["runs.read"]);

    public static HttpPlaneOptions Options(string? pathBase = null) => new()
    {
        Address = new Uri("http://component.test/"),
        PathBase = pathBase,
        RetryDelay = TimeSpan.Zero,
        ReadTimeout = TimeSpan.FromSeconds(5),
        WriteTimeout = TimeSpan.FromSeconds(5),
    };

    public static PlaneTransport Transport(string component, RecordedComponent handler, HttpPlaneOptions? options = null, TimeProvider? time = null) =>
        new(component, options ?? Options(), new HttpPlaneHandler(handler), new NamedTokens(), time ?? TimeProvider.System, NullLogger.Instance);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
