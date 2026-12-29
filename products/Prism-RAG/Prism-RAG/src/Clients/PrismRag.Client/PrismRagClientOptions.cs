namespace PrismRag.Client;

/// <summary>How a <see cref="PrismRagClient"/> reaches a deployment and who it acts as.</summary>
public sealed class PrismRagClientOptions
{
    /// <summary>The address of the deployment, such as <c>https://rag.example.com</c>.</summary>
    public required Uri BaseAddress { get; init; }

    /// <summary>
    /// The credential to send as a bearer token: an API key, or an access token of the deployment's identity provider.
    /// Without one the requests carry none, unless the <see cref="Transport"/> adds it.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>The tenant every request names (<c>X-Workspace-Id</c>), which must be the credential's; the credential's when not set.</summary>
    public string? Workspace { get; set; }

    /// <summary>How many times a request refused with 429, 503 or 504 is retried, after the time the server asks for.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>The handler that sends the requests, such as a test server's; a <see cref="SocketsHttpHandler"/> when not given.</summary>
    public HttpMessageHandler? Transport { get; init; }

    /// <summary>The time a request may take; the default of <see cref="HttpClient"/> when not given.</summary>
    public TimeSpan? Timeout { get; init; }
}
