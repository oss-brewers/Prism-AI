using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Infrastructure.Tests.Http;

/// <summary>A connector's HTTP answers as the port's failures (WP-8.1): throttled, refused, transient, permanent.</summary>
[Trait("Category", "Unit")]
public sealed class ConnectorHttpTests
{
    private static readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));

    private static HttpResponseMessage Answer(HttpStatusCode status, RetryConditionHeaderValue? retryAfter = null)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.RetryAfter = retryAfter;
        return response;
    }

    [Fact]
    public void A_429__is_throttled_for_the_seconds_or_until_the_date_the_source_gave__or_a_minute()
    {
        using var seconds = Answer(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromSeconds(42)));
        using var date = Answer(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_clock.GetUtcNow().AddMinutes(3)));
        using var past = Answer(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_clock.GetUtcNow().AddMinutes(-3)));
        using var none = Answer(HttpStatusCode.TooManyRequests);

        ConnectorHttp.FailureOf(seconds, "Source", _clock).Should().BeOfType<ThrottledPortException>().Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(42));
        ConnectorHttp.FailureOf(date, "Source", _clock).Should().BeOfType<ThrottledPortException>().Which.RetryAfter.Should().Be(TimeSpan.FromMinutes(3));
        ConnectorHttp.FailureOf(past, "Source", _clock).Should().BeOfType<ThrottledPortException>().Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
        ConnectorHttp.FailureOf(none, "Source", _clock).Should().BeOfType<ThrottledPortException>().Which.RetryAfter.Should().Be(ConnectorHttp.DefaultRetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.Unauthorized, false, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.Forbidden, false, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.RequestTimeout, false, typeof(TimeoutPortException))]
    [InlineData(HttpStatusCode.BadGateway, false, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.NotFound, false, typeof(PermanentPortException))]
    public void An_answer__is_the_failure_of_its_status(HttpStatusCode status, bool retryAfter, Type failure)
    {
        using var response = Answer(status, retryAfter ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(5)) : null);

        ConnectorHttp.FailureOf(response, "Source", _clock).Should().BeOfType(failure);
    }

    [Fact]
    public async Task A_call__returns_a_successful_answer__throws_another__and_a_failed_connection_is_transient()
    {
        var answers = new Queue<Func<HttpResponseMessage>>([() => Answer(HttpStatusCode.OK), () => Answer(HttpStatusCode.Unauthorized), () => throw new HttpRequestException("refused")]);
        using var client = new HttpClient(new Scripted(answers));
        var clients = new Clients(client);
        var cancellation = TestContext.Current.CancellationToken;

        var created = ConnectorHttp.CreateClient(clients, "fake");
        clients.Purposes.Should().Equal("connector:fake");
        using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://source.example/items")))
        using (var ok = await ConnectorHttp.SendAsync(created, request, _clock, cancellation))
        {
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://source.example/items")))
        {
            await FluentActions.Awaiting(() => ConnectorHttp.SendAsync(created, request, _clock, cancellation)).Should().ThrowAsync<AuthenticationPortException>();
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://source.example/items")))
        {
            (await FluentActions.Awaiting(() => ConnectorHttp.SendAsync(created, request, _clock, cancellation)).Should().ThrowAsync<TransientPortException>())
                .Which.Message.Should().Contain("source.example");
        }
    }

    private sealed class Clients(HttpClient client) : IGuardedHttpClientFactory
    {
        public List<string> Purposes { get; } = [];

        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose)
        {
            Purposes.Add(purpose);
            return client;
        }
    }

    private sealed class Scripted(Queue<Func<HttpResponseMessage>> answers) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answers.Dequeue()());
    }
}
