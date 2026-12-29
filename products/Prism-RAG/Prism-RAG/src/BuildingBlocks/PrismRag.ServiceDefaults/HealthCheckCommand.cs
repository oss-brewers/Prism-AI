using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PrismRag.ServiceDefaults;

/// <summary>
/// <c>PrismRag.Api --healthcheck</c> and <c>PrismRag.Worker --healthcheck</c> (implementation document 13, section 2): asks
/// the host running beside it whether it is ready and exits 0 when it is, 1 when it is not. A chiselled image has no shell
/// and no HTTP client, so a container's health check runs the host itself with this argument.
/// </summary>
public static class HealthCheckCommand
{
    /// <summary>The argument that runs the check instead of the host.</summary>
    public const string Argument = "--healthcheck";

    /// <summary>How long the check waits for the answer.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(4);

    /// <summary>Whether the host was started to run the check.</summary>
    /// <param name="args">The arguments of the process.</param>
    public static bool IsRequested(IEnumerable<string> args) => args?.Contains(Argument, StringComparer.Ordinal) ?? false;

    /// <summary>The address of the readiness endpoint, on the first port of <c>ASPNETCORE_HTTP_PORTS</c> (8080 when unset).</summary>
    /// <param name="httpPorts">The value of <c>ASPNETCORE_HTTP_PORTS</c>.</param>
    public static Uri Address(string? httpPorts)
    {
        var port = (httpPorts ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "8080";
        return new Uri($"http://127.0.0.1:{port}{ServiceDefaultsExtensions.ReadinessPath}");
    }

    /// <summary>Asks the readiness endpoint; 0 when it answers success, 1 otherwise.</summary>
    /// <param name="client">The client that asks.</param>
    /// <param name="address">The readiness endpoint.</param>
    /// <param name="error">Where the reason for a failure is written.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    public static async Task<int> RunAsync(HttpClient client, Uri address, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            using var response = await client.GetAsync(address, timeout.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return 0;
            }

            await error.WriteLineAsync($"{address} answered {(int)response.StatusCode}.", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException)
        {
            await error.WriteLineAsync($"{address} did not answer: {failure.Message}", cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    /// <summary>The check as a host's entry point runs it, on this process's ports.</summary>
    /// <param name="error">Where the reason for a failure is written: the host's standard error.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    [ExcludeFromCodeCoverage(Justification = "The process entry point; the container health checks of the Compose smoke tests run it.")]
    public static async Task<int> RunAsync(TextWriter error, CancellationToken cancellationToken)
    {
        var check = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        check.Services.AddHttpClient();
        using var checker = check.Build();
        using var client = checker.Services.GetRequiredService<IHttpClientFactory>().CreateClient();
        return await RunAsync(client, Address(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")), error, cancellationToken).ConfigureAwait(false);
    }
}
