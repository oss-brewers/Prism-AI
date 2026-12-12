using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace PrismRag.Plugins.Search.OpenSearch.Tests;

/// <summary>
/// The health check against a scripted cluster: the state the cluster reports, the status its registration asks for
/// when it is red or cannot be reached, and the default when there is no registration; and the options' languages.
/// </summary>
[Trait("Category", "Unit")]
public sealed class OpenSearchHealthCheckTests
{
    private static async Task<HealthCheckResult> CheckAsync(Func<HttpResponseMessage> answer, HealthCheckContext? context)
    {
        await using var services = new ServiceCollection()
            .AddHttpClient(SearchOpenSearchPlugin.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new Cluster(answer))
            .Services
            .BuildServiceProvider();
        var check = new OpenSearchHealthCheck(new OpenSearchSearchOptions { Endpoint = new Uri("http://opensearch.example:9200") }, services.GetRequiredService<IHttpClientFactory>());
        return await check.CheckHealthAsync(context!, TestContext.Current.CancellationToken);
    }

    private static Func<HttpResponseMessage> Health(string body) =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HealthCheckContext Registered(HealthStatus failure) =>
        new() { Registration = new HealthCheckRegistration(OpenSearchHealthCheck.Name, _ => null!, failure, null) };

    [Theory]
    [InlineData("""{"status":"green"}""", "The OpenSearch cluster is green.")]
    [InlineData("""{"status":"yellow"}""", "The OpenSearch cluster is yellow.")]
    [InlineData("""{"cluster_name":"prismrag"}""", "The OpenSearch cluster is .")]
    [InlineData("", "The OpenSearch cluster is .")]
    public async Task A_cluster_that_is_not_red__is_healthy(string body, string description)
    {
        var result = await CheckAsync(Health(body), new HealthCheckContext());

        result.Status.Should().Be(HealthStatus.Healthy);
        result.Description.Should().Be(description);
    }

    [Fact]
    public async Task A_red_cluster__has_the_status_its_registration_asks_for__and_is_unhealthy_without_one()
    {
        var registered = await CheckAsync(Health("""{"status":"red"}"""), Registered(HealthStatus.Degraded));
        var unregistered = await CheckAsync(Health("""{"status":"red"}"""), new HealthCheckContext());
        var withoutContext = await CheckAsync(Health("""{"status":"red"}"""), null);

        registered.Status.Should().Be(HealthStatus.Degraded);
        registered.Description.Should().Be("The OpenSearch cluster is red.");
        unregistered.Status.Should().Be(HealthStatus.Unhealthy);
        withoutContext.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task A_cluster_that_cannot_be_reached_or_refuses__is_reported_with_its_failure()
    {
        var unreachable = await CheckAsync(() => throw new HttpRequestException("Connection refused."), Registered(HealthStatus.Degraded));
        var refused = await CheckAsync(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("""{"error":{"reason":"Overloaded."}}""") }, null);

        unreachable.Status.Should().Be(HealthStatus.Degraded);
        unreachable.Description.Should().Be("OpenSearch cannot be reached.");
        unreachable.Exception.Should().NotBeNull();
        refused.Status.Should().Be(HealthStatus.Unhealthy);
        refused.Description.Should().Be("OpenSearch cannot be reached.");
    }

    [Fact]
    public void The_options__refuse_a_language_without_a_built_in_analyser()
    {
        var supported = new OpenSearchSearchOptions();
        supported.Languages.Add("en");
        var unsupported = new OpenSearchSearchOptions();
        unsupported.Languages.Add("en");
        unsupported.Languages.Add("tlh");

        supported.Validate(new ValidationContext(supported)).Should().BeEmpty();
        unsupported.Validate(new ValidationContext(unsupported)).Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("OpenSearch has no built-in analyser for the language 'tlh'.");
    }

    private sealed class Cluster(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.AbsolutePath.Should().Be("/_cluster/health");
            return Task.FromResult(answer());
        }
    }
}
