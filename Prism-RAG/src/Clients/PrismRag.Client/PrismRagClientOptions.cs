using System.Net;

namespace PrismRag.Client;

/// <summary>How a <see cref="PrismRagClient"/> reaches a deployment and who it acts as.</summary>
public sealed class PrismRagClientOptions
{
    /// <summary>The address of the deployment, such as <c>https://rag.example.com</c>.</summary>
    public required Uri BaseAddress { get; init; }

    /// <summary>
    /// The API key to send as a bearer token. Without one the client acts as a signed-in session, through
    /// <see cref="Cookies"/>, and sends the anti-forgery token on state-changing requests.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>The session cookies, when there is no API key; a new, empty container when not given. Keep it to resume the session later.</summary>
    public CookieContainer? Cookies { get; init; }

    /// <summary>The workspace every request acts in (<c>X-Workspace-Id</c>); the user's personal workspace when not set.</summary>
    public string? Workspace { get; set; }

    /// <summary>How many times a request refused with 429, 503 or 504 is retried, after the time the server asks for.</summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>The handler that sends the requests, such as a test server's; a <see cref="SocketsHttpHandler"/> when not given. The client keeps the cookies itself.</summary>
    public HttpMessageHandler? Transport { get; init; }

    /// <summary>The time a request may take; the default of <see cref="HttpClient"/> when not given.</summary>
    public TimeSpan? Timeout { get; init; }
}
