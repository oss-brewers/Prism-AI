using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>What the journeys J4, J7 and J8 do alike: calls of the REST API as a person's client makes them, and waits.</summary>
internal static class JourneySupport
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Sends a request with the client's credential; answers the status and the JSON body, if any.</summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 || !(response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.Ordinal) ?? false) ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>Sends a request that must succeed; answers the JSON body.</summary>
    public static async Task<JsonElement> OkAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        var (status, answer) = await SendAsync(client, method, path, body);
        ((int)status).Should().BeInRange(200, 299, $"{method} {path} succeeds: {answer}");
        return answer;
    }

    /// <summary>Uploads text files to a dataset, to be parsed at once.</summary>
    public static async Task UploadAsync(PrismRagClient client, string dataset, params (string Name, string Text)[] files)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var body = new MultipartFormDataContent();
        foreach (var (name, text) in files)
        {
            body.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "files", name);
        }

        using var response = await client.Http.PostAsync(new Uri($"api/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
    }

    /// <summary>Waits until the dataset holds the number of documents given, each ingested.</summary>
    public static async Task IngestedAsync(PrismRagClient client, string dataset, int count, TimeSpan? timeout = null)
    {
        var last = default(JsonElement);
        try
        {
            await Eventually.BecomesTrueAsync(
                async () =>
                {
                    last = await OkAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=100");
                    var items = last.GetProperty("items").EnumerateArray().ToList();
                    items.Should().NotContain(item => item.GetProperty("status").GetString() == "failed", last.ToString());
                    return items.Count == count && items.All(item => item.GetProperty("status").GetString() == "succeeded");
                },
                $"the {count} documents of the dataset are ingested",
                timeout ?? TimeSpan.FromMinutes(2),
                Cancellation);
        }
        catch (EventuallyException timedOut)
        {
            throw new InvalidOperationException($"{timedOut.Message} The documents were last: {last}", timedOut);
        }
    }

    /// <summary>The events of a server-sent event stream: name and data.</summary>
    public static List<(string Name, JsonElement Data)> Events(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var events = new List<(string, JsonElement)>();
        foreach (var block in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var name = block.Split('\n').FirstOrDefault(line => line.StartsWith("event: ", StringComparison.Ordinal))?[7..];
            var data = block.Split('\n').FirstOrDefault(line => line.StartsWith("data: ", StringComparison.Ordinal))?[6..];
            if (name is not null && data is not null)
            {
                events.Add((name, JsonDocument.Parse(data).RootElement.Clone()));
            }
        }

        return events;
    }

    /// <summary>
    /// Runs the .NET command line in a folder, without the settings of the build that runs the test; answers its exit code
    /// and everything it printed.
    /// </summary>
    public static async Task<(int ExitCode, string Output)> DotnetAsync(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var variable in new[] { "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildLoadMicrosoftTargetsReadOnly" })
        {
            start.Environment.Remove(variable);
        }

        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The dotnet command could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(Cancellation);
        var error = process.StandardError.ReadToEndAsync(Cancellation);
        await process.WaitForExitAsync(Cancellation);
        return (process.ExitCode, $"{await output}\n{await error}");
    }
}

/// <summary>A request an HTTP server of the test received: its path, headers and body.</summary>
/// <param name="Path">The path.</param>
/// <param name="Headers">The headers, by name.</param>
/// <param name="Body">The body, as text.</param>
internal sealed record ReceivedRequest(string Path, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>
/// A system outside the deployment that receives its outbound calls (a webhook's address): an HTTP server on a port of
/// this machine that answers 200 to every POST and keeps what it received.
/// </summary>
internal sealed class ReceivingServer : IAsyncDisposable
{
    private readonly ConcurrentQueue<ReceivedRequest> _received = new();
    private WebApplication? _app;

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public IReadOnlyList<ReceivedRequest> Received => [.. _received];

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            _received.Enqueue(new ReceivedRequest(context.Request.Path, context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase), body));
            return Results.Ok();
        });
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}
