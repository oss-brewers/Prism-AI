using PrismRag.ServiceDefaults;

namespace PrismRag.Api;

/// <summary>
/// <c>PrismRag.Api --healthcheck</c> (implementation document 13, section 2): asks the host running beside it whether it
/// is ready and exits 0 when it is, 1 when it is not. A chiselled image has no shell and no HTTP client, so a container's
/// health check runs the host itself with this argument.
/// </summary>
internal static class HealthCheckCommand
{
    public const string Argument = "--healthcheck";

    /// <summary>How long the check waits for the answer.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(4);

    /// <summary>The address of the readiness endpoint, on the first port of <c>ASPNETCORE_HTTP_PORTS</c> (8080 when unset).</summary>
    public static Uri Address(string? httpPorts)
    {
        var port = (httpPorts ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "8080";
        return new Uri($"http://127.0.0.1:{port}{ServiceDefaultsExtensions.ReadinessPath}");
    }

    /// <summary>Asks the readiness endpoint; 0 when it answers success, 1 otherwise.</summary>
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

            await error.WriteLineAsync($"{address} answered {(int)response.StatusCode}.").ConfigureAwait(false);
            return 1;
        }
        catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException)
        {
            await error.WriteLineAsync($"{address} did not answer: {failure.Message}").ConfigureAwait(false);
            return 1;
        }
    }
}
