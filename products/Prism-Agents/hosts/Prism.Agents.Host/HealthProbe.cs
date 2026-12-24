namespace Prism.Agents.Host;

/// <summary>The image's health check: <c>dotnet Prism.Agents.Host.dll probe [url]</c> asks the host's readiness route and exits 0 when it answers 200,
/// 1 otherwise. The image's chiseled base has no shell and no curl, so the check is the host's own program, run by the same runtime.</summary>
internal static class HealthProbe
{
    /// <summary>The readiness route of this container, on the image's port.</summary>
    public const string DefaultUrl = "http://127.0.0.1:8080/health/ready";

    public static async Task<int> RunAsync(string? url)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        try
        {
            using var response = await client.GetAsync(new Uri(url ?? DefaultUrl));
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
