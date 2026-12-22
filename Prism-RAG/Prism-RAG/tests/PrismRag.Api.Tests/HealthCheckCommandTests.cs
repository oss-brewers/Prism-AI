using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.ServiceDefaults;

namespace PrismRag.Api.Tests;

/// <summary><c>PrismRag.Api --healthcheck</c> and <c>PrismRag.Worker --healthcheck</c>, which a container's health check runs (implementation document 13, section 2).</summary>
[Trait("Category", "Unit")]
public sealed class HealthCheckCommandTests
{
    private sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    // A client over the handler, from the factory as the host's own is.
    private static HttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("check").ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("check");
    }

    [Theory]
    [InlineData(new[] { "--healthcheck" }, true)]
    [InlineData(new[] { "--urls", "http://+:8080" }, false)]
    [InlineData(new string[0], false)]
    public void The_argument__runs_the_check_instead_of_the_host(string[] args, bool requested) =>
        HealthCheckCommand.IsRequested(args).Should().Be(requested);

    [Theory]
    [InlineData(null, "http://127.0.0.1:8080/health/ready")]
    [InlineData("", "http://127.0.0.1:8080/health/ready")]
    [InlineData("5000", "http://127.0.0.1:5000/health/ready")]
    [InlineData(" 8081 ; 9000", "http://127.0.0.1:8081/health/ready")]
    public void The_address__is_the_readiness_endpoint_on_the_first_HTTP_port(string? ports, string address) =>
        HealthCheckCommand.Address(ports).Should().Be(new Uri(address));

    [Theory]
    [InlineData(HttpStatusCode.OK, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1)]
    public async Task The_exit_code__is_0_when_the_host_is_ready__and_1_when_it_is_not(HttpStatusCode status, int exitCode)
    {
        var handler = new Answering(_ => new HttpResponseMessage(status));
        using var client = Client(handler);
        using var error = new StringWriter();

        var result = await HealthCheckCommand.RunAsync(client, HealthCheckCommand.Address("8080"), error, TestContext.Current.CancellationToken);

        result.Should().Be(exitCode);
        handler.Asked.Should().Equal(new Uri("http://127.0.0.1:8080/health/ready"));
        error.ToString().Should().Be(exitCode == 0 ? string.Empty : $"http://127.0.0.1:8080/health/ready answered 503.{Environment.NewLine}");
    }

    [Fact]
    public async Task A_host_that_does_not_answer__is_not_healthy()
    {
        using var client = Client(new Answering(_ => throw new HttpRequestException("Connection refused")));
        using var error = new StringWriter();

        var result = await HealthCheckCommand.RunAsync(client, HealthCheckCommand.Address(null), error, TestContext.Current.CancellationToken);

        result.Should().Be(1);
        error.ToString().Should().Contain("did not answer: Connection refused");
    }
}
