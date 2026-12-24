using System.Net;
using System.Net.Http.Headers;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: redirects are followed by the guard's handler, each target checked as a new destination (design 06, section 8): the methods
/// of each status, credentials dropped when the origin changes, never from https to http, at most the limit, a relative target resolved, a
/// target with credentials or another scheme refused; the guard's refusal at connection surfaces as itself.</summary>
[Trait("Category", "Unit")]
public sealed class OutboundRedirectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(HttpStatusCode.SeeOther, "POST", "GET", false)]
    [InlineData(HttpStatusCode.Found, "POST", "GET", false)]
    [InlineData(HttpStatusCode.MovedPermanently, "POST", "GET", false)]
    [InlineData(HttpStatusCode.Found, "PUT", "PUT", true)]
    [InlineData(HttpStatusCode.TemporaryRedirect, "POST", "POST", true)]
    [InlineData(HttpStatusCode.PermanentRedirect, "POST", "POST", true)]
    public async Task Each_redirect_status_keeps_or_changes_the_method_as_HTTP_says(HttpStatusCode status, string method, string followed, bool keepsContent)
    {
        var inner = new ScriptedHandler(ScriptedHandler.Redirect(status, "https://example.org/next"), ScriptedHandler.Ok());
        using var invoker = Invoker(inner, new OutboundHttpOptions());
        using var request = new HttpRequestMessage(new HttpMethod(method), "https://example.org/start") { Content = new StringContent("body") };
        using var response = await invoker.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sent[1].Method.Method.Should().Be(followed);
        inner.Sent[1].Uri.Should().Be(new Uri("https://example.org/next"));
        (inner.Sent[1].Content is not null).Should().Be(keepsContent);
    }

    [Fact]
    public async Task Credentials_are_dropped_when_the_origin_changes_and_kept_when_it_does_not()
    {
        var inner = new ScriptedHandler(ScriptedHandler.Redirect(HttpStatusCode.Found, "/same"), ScriptedHandler.Redirect(HttpStatusCode.Found, "https://other.example/"), ScriptedHandler.Ok());
        using var invoker = Invoker(inner, new OutboundHttpOptions());
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.org/");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token");
        using var _ = await invoker.SendAsync(request, Ct);
        inner.Sent.Select(s => s.Authorization).Should().Equal("Bearer token", "Bearer token", null);
        inner.Sent[1].Uri.Should().Be(new Uri("https://example.org/same"), "a relative target is resolved against the current address");
    }

    [Fact]
    public async Task A_redirect_from_https_to_http_is_refused_even_when_TLS_is_not_required()
    {
        var inner = new ScriptedHandler(ScriptedHandler.Redirect(HttpStatusCode.Found, "http://example.org/plain"), ScriptedHandler.Ok());
        using var invoker = Invoker(inner, new OutboundHttpOptions { RequireTls = false });
        var call = async () => await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(OutboundBlockReason.TlsRequired);
        inner.Sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData("https://user:pw@example.org/", OutboundBlockReason.Credentials)]
    [InlineData("ftp://example.org/", OutboundBlockReason.Scheme)]
    public async Task A_redirect_target_is_checked_like_a_request(string target, OutboundBlockReason reason)
    {
        var inner = new ScriptedHandler(ScriptedHandler.Redirect(HttpStatusCode.Found, target), ScriptedHandler.Ok());
        using var invoker = Invoker(inner, new OutboundHttpOptions());
        var call = async () => await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
        (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Reason.Should().Be(reason);
        inner.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task With_no_redirects_allowed_a_redirect_is_returned_as_it_is()
    {
        var inner = new ScriptedHandler(ScriptedHandler.Redirect(HttpStatusCode.Found, "https://example.org/next"));
        using var invoker = Invoker(inner, new OutboundHttpOptions { MaxRedirects = 0 });
        using var response = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Found);
        inner.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task Redirects_beyond_the_limit_are_refused_and_a_redirect_without_a_target_is_returned()
    {
        var looping = new ScriptedHandler(ScriptedHandler.Redirect(HttpStatusCode.Found, "https://example.org/again"));
        using (var invoker = Invoker(looping, new OutboundHttpOptions { MaxRedirects = 3 }))
        {
            var call = async () => await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
            (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Message.Should().Contain("3 redirects");
            looping.Sent.Should().HaveCount(4);
        }

        var targetless = new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var plain = Invoker(targetless, new OutboundHttpOptions());
        using var response = await plain.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Found);
    }

    [Fact]
    public async Task A_refusal_inside_the_handlers_error_surfaces_as_itself_and_other_errors_pass_unchanged()
    {
        var blocked = new OutboundBlockedException(OutboundBlockReason.Address, "intranet", "refused");
        using (var invoker = Invoker(new ThrowingHandler(new HttpRequestException("wrapped", blocked)), new OutboundHttpOptions()))
        {
            var call = async () => await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
            (await call.Should().ThrowAsync<OutboundBlockedException>()).Which.Should().BeSameAs(blocked);
        }

        using var other = Invoker(new ThrowingHandler(new HttpRequestException("down")), new OutboundHttpOptions());
        var failing = async () => await other.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.org/"), Ct);
        (await failing.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should().Be("down");
    }

    private static HttpMessageInvoker Invoker(HttpMessageHandler inner, OutboundHttpOptions options) =>
        new(new OutboundRequestHandler(new OutboundGuard(options)) { InnerHandler = inner });

    private sealed class ThrowingHandler(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(failure);
    }
}
