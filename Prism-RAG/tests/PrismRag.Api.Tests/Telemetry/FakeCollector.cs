using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace PrismRag.Api.Tests.Telemetry;

/// <summary>A span as an OTLP request carried it: its name, trace, attributes and the attributes of its resource.</summary>
public sealed record ExportedSpan(string Name, string TraceId, IReadOnlyDictionary<string, string> Attributes, IReadOnlyDictionary<string, string> Resource);

/// <summary>A request the collector received: its headers and the spans it carried.</summary>
public sealed record ExportRequest(IReadOnlyDictionary<string, string> Headers, IReadOnlyList<ExportedSpan> Spans);

/// <summary>
/// An OTLP receiver over HTTP on a port of this machine, standing in for a workspace's LLM-observability product: it
/// accepts <c>POST /v1/traces</c> with a protobuf body, keeps what it received, and answers 200, or the status it is told to.
/// </summary>
public sealed class FakeCollector : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<ExportRequest> _requests = new();

    private FakeCollector(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>The collector's base address; its traces are under <c>/v1/traces</c>.</summary>
    public Uri Address { get; }

    /// <summary>The status every request is answered with.</summary>
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    public IReadOnlyList<ExportRequest> Requests => [.. _requests];

    public IReadOnlyList<ExportedSpan> Spans => [.. _requests.SelectMany(request => request.Spans)];

    public static async Task<FakeCollector> StartAsync()
    {
        var port = FreePort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        var collector = new FakeCollector(app, new Uri($"http://127.0.0.1:{port}/"));
        app.MapPost("/v1/traces", async (HttpContext context) =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            var headers = context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            collector._requests.Enqueue(new ExportRequest(headers, OtlpTraces.Read(body.ToArray())));
            context.Response.StatusCode = (int)collector.Status;
            context.Response.ContentType = "application/x-protobuf";
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        return collector;
    }

    /// <summary>A port nothing listens on, for an endpoint that cannot be reached.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>
/// Reads the spans of an OTLP <c>ExportTraceServiceRequest</c> from its protobuf encoding: only the fields the tests
/// look at (resource attributes; each span's trace id, name and string, integer and boolean attributes).
/// </summary>
public static class OtlpTraces
{
    public static IReadOnlyList<ExportedSpan> Read(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var spans = new List<ExportedSpan>();
        foreach (var resourceSpans in Fields(body).Where(field => field.Number == 1))
        {
            var resource = new Dictionary<string, string>(StringComparer.Ordinal);
            var fields = Fields(resourceSpans.Bytes).ToList();
            foreach (var attribute in fields.Where(field => field.Number == 1).SelectMany(field => Fields(field.Bytes)).Where(field => field.Number == 1))
            {
                var (key, value) = KeyValue(attribute.Bytes);
                resource[key] = value;
            }

            foreach (var span in fields.Where(field => field.Number == 2).SelectMany(scope => Fields(scope.Bytes)).Where(field => field.Number == 2))
            {
                var name = string.Empty;
                var trace = string.Empty;
                var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var field in Fields(span.Bytes))
                {
                    switch (field.Number)
                    {
                        case 1:
                            trace = Convert.ToHexStringLower(field.Bytes.Span);
                            break;
                        case 5:
                            name = Encoding.UTF8.GetString(field.Bytes.Span);
                            break;
                        case 9:
                            var (key, value) = KeyValue(field.Bytes);
                            attributes[key] = value;
                            break;
                    }
                }

                spans.Add(new ExportedSpan(name, trace, attributes, resource));
            }
        }

        return spans;
    }

    private static (string Key, string Value) KeyValue(ReadOnlyMemory<byte> bytes)
    {
        var key = string.Empty;
        var value = string.Empty;
        foreach (var field in Fields(bytes))
        {
            if (field.Number == 1)
            {
                key = Encoding.UTF8.GetString(field.Bytes.Span);
            }
            else if (field.Number == 2)
            {
                foreach (var any in Fields(field.Bytes))
                {
                    value = any.Number switch
                    {
                        1 => Encoding.UTF8.GetString(any.Bytes.Span),
                        2 => (any.Varint != 0).ToString(),
                        3 => ((long)any.Varint).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        _ => value,
                    };
                }
            }
        }

        return (key, value);
    }

    // The fields of a message: its number, and its bytes (length-delimited) or its value (varint); fixed-width fields are skipped.
    private static List<(int Number, ReadOnlyMemory<byte> Bytes, ulong Varint)> Fields(ReadOnlyMemory<byte> message)
    {
        var fields = new List<(int Number, ReadOnlyMemory<byte> Bytes, ulong Varint)>();
        var position = 0;
        while (position < message.Length)
        {
            var tag = Varint(message.Span, ref position);
            var number = (int)(tag >> 3);
            switch (tag & 7)
            {
                case 0:
                    fields.Add((number, ReadOnlyMemory<byte>.Empty, Varint(message.Span, ref position)));
                    break;
                case 1:
                    position += 8;
                    break;
                case 2:
                    var length = (int)Varint(message.Span, ref position);
                    fields.Add((number, message.Slice(position, length), 0));
                    position += length;
                    break;
                case 5:
                    position += 4;
                    break;
                default:
                    throw new FormatException($"Wire type {tag & 7} is not expected in an OTLP request.");
            }
        }

        return fields;
    }

    private static ulong Varint(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var current = bytes[position++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                return value;
            }
        }
    }
}
