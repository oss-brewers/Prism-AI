using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Planes.Context;

/// <summary>Prism-RAG, as Studio reaches it (L06, section 7; T10.1): the members Studio itself uses, each one call or a short sequence of calls on
/// Prism-RAG's API, and the forwarding of the Context area's requests. Both bindings are this one implementation over <see cref="ContextTransport"/>,
/// which sends a request over HTTP or through the embedded pipeline; the identity Prism-RAG sees is always the person's, never the service's.</summary>
public sealed class ContextPlane(ContextTransport transport, ContextPlaneOptions options, TimeProvider time) : IContextPlane
{
    /// <summary>The six parts of a catalogue, with the route of each (L06, section 7.1).</summary>
    private static readonly string[] CatalogueParts = ["parsers", "chunkers", "enrichers", "compilers", "functions", "strategies"];

    private readonly ConcurrentDictionary<(string Workspace, string Binding), CachedCatalogue> _catalogues = new();

    /// <inheritdoc />
    public string Component => "prism-rag";

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) =>

        // The plane is never a readiness check (L06, section 8): each binding is checked on its own, and an open circuit is shown, not failed.
        ValueTask.FromResult(new PlaneHealth(Reachable: true, Version: options.TestedApiVersion, Supported: true)
        {
            Detail = transport.OpenCircuits == 0 ? "Each context binding is checked on its own." : $"{transport.OpenCircuits} context binding(s) failing; their circuits are open.",
        });

    /// <inheritdoc />
    public IReadOnlyList<string> Bindings(WorkspaceId workspace) => transport.Known(workspace);

    /// <inheritdoc />
    public async ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        HttpMessageInvoker invoker;
        Uri root;
        try
        {
            (invoker, root) = transport.Route(bound);
        }
        catch (PlaneException exception)
        {
            return new PlaneHealth(Reachable: false, Version: null, Supported: false) { Detail = exception.Error.Message };
        }

        // The check goes round the circuit, so that an operator can see whether Prism-RAG is back.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(options.ReadTimeout);
        try
        {
            using var ready = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(root, "health/ready")), limit.Token);
            if (!ready.IsSuccessStatusCode)
            {
                return new PlaneHealth(Reachable: false, Version: null, Supported: true) { Detail = $"Prism-RAG is not ready: it answered {(int)ready.StatusCode}." };
            }

            using var described = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(root, "openapi/v1.json")), limit.Token);
            string? version = null;
            if (described.IsSuccessStatusCode)
            {
                using var document = JsonDocument.Parse(await described.Content.ReadAsStreamAsync(limit.Token));
                version = document.RootElement.TryGetProperty("info", out var info) && info.TryGetProperty("version", out var v) ? v.GetString() : null;
            }

            var supported = options.Supports(version);
            transport.Breaker(by.Workspace, binding).Succeeded();
            return new PlaneHealth(Reachable: true, Version: version, Supported: supported)
            {
                Detail = supported ? null : $"Prism-RAG's API version {version ?? "(not published)"} is not the {options.TestedApiVersion} this Studio was tested against.",
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || (exception is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new PlaneHealth(Reachable: false, Version: null, Supported: true) { Detail = "Prism-RAG did not answer." };
        }
    }

    /// <inheritdoc />
    public async ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var key = (by.Workspace.Value, binding);
        var now = time.GetUtcNow();
        if (_catalogues.TryGetValue(key, out var cached) && now - cached.At < options.CatalogueCacheFor)
        {
            return cached.Catalogue;
        }

        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var parts = new Dictionary<string, (string? ETag, JsonElement Body)>(StringComparer.Ordinal);
        foreach (var part in CatalogueParts)
        {
            var previous = cached?.Parts.GetValueOrDefault(part);
            using var response = await transport.SendAsync(by, bound, () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, new Uri("rag/v1/catalog/" + part, UriKind.Relative));
                if (previous?.ETag is { } etag)
                {
                    request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                }

                return request;
            }, ContextCallKind.Read, ct);
            parts[part] = response.StatusCode == HttpStatusCode.NotModified && previous is { } kept
                ? kept
                : (response.Headers.ETag?.ToString(), await ContextTransport.ReadAsync(response, ct));
        }

        var joined = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', CatalogueParts.Select(p => parts[p].ETag ?? parts[p].Body.GetRawText())))));
        var catalogue = new ContextCatalogue
        {
            Parsers = Components(parts["parsers"].Body, "displayName", "optionsSchema"),
            Chunkers = Components(parts["chunkers"].Body, "displayName", "optionsSchema"),
            Enrichers = Components(parts["enrichers"].Body, "displayName", "optionsSchema"),
            Compilers = Components(parts["compilers"].Body, "displayName", "optionsSchema"),
            Functions = Components(parts["functions"].Body, "summary", "inputSchema"),
            Strategies = Components(parts["strategies"].Body, "id", "sectionSchema"),
            ETag = "\"" + joined + "\"",
        };
        _catalogues[key] = new CachedCatalogue(catalogue, parts, now);
        return catalogue;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(templates);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var findings = new List<Finding>();
        for (var index = 0; index < templates.Count; index++)
        {
            var template = templates[index];
            var body = await PostAsync(by, bound, "rag/v1/templates:validate", new JsonObject { ["document"] = Node(template.Body), ["stage"] = "publish" }, ContextCallKind.Read, ct);
            foreach (var finding in Array(body, "findings"))
            {
                findings.Add(new Finding(
                    Text(finding, "code") ?? "TPL-000",
                    Text(finding, "severity") switch { "warning" => FindingSeverity.Warning, "info" => FindingSeverity.Info, _ => FindingSeverity.Error },
                    NodeId: null,
                    Pointer: $"/templates/{index}{Text(finding, "pointer")}",
                    MessageKey: "context.template.finding")
                {
                    Arguments = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["template"] = template.Name,
                        ["kind"] = template.Kind,
                        ["pointer"] = Text(finding, "pointer") ?? string.Empty,
                        ["message"] = Text(finding, "message") ?? string.Empty,
                    },
                    FixKey = Text(finding, "fix") is null ? null : "context.template.fix",
                });
            }
        }

        return findings;
    }

    /// <inheritdoc />
    public async ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);

        // The sample as Prism-RAG reads it (L04, section 8): a file's content in base64 with its name and media type, a text (a retrieval
        // template's question), or a blob it holds. A retrieval template's test answers its trace; the others their blocks, chunks and items.
        var sample = new JsonObject();
        if (request.SampleContent is { } content)
        {
            sample["content"] = Convert.ToBase64String(content.Span);
            sample["fileName"] = request.SampleName ?? "sample";
            sample["mediaType"] = request.SampleMediaType ?? "application/octet-stream";
        }
        else if (request.SampleText is { } text)
        {
            sample["text"] = text;
        }
        else if (request.SampleBlob is { } blob)
        {
            sample["blob"] = blob;
        }

        var test = new JsonObject
        {
            ["template"] = new JsonObject { ["document"] = Node(request.Template.Body), ["kind"] = request.Template.Kind, ["name"] = request.Template.Name },
            ["sample"] = sample,
            ["include"] = request.Template.Kind == "retrieval" ? new JsonArray("chunks", "trace") : new JsonArray("blocks", "chunks", "items"),
        };
        if (request.Datasets.Count > 0)
        {
            test["datasets"] = new JsonArray([.. request.Datasets.Select(d => (JsonNode)d)]);
        }

        var body = await PostAsync(by, bound, "rag/v1/templates:test", test, ContextCallKind.Write, ct);
        return new TemplateTestResult([.. Array(body, "stages").Select(s => new StageResult(Text(s, "stage") ?? "stage",
            s.TryGetProperty("result", out var result) && result.ValueKind != JsonValueKind.Null ? result.Clone() : s.TryGetProperty("counters", out var counters) ? counters.Clone() : PlanJson.EmptyObject)
        {
            Error = Text(s, "status") == "failed" ? Text(s, "message") ?? "The stage failed." : null,
            Status = Text(s, "status") ?? "succeeded",
            DurationMs = Number(s, "durationMs"),
            Counters = s.TryGetProperty("counters", out var counted) && counted.ValueKind == JsonValueKind.Object
                ? counted.EnumerateObject().Where(c => c.Value.ValueKind == JsonValueKind.Number && c.Value.TryGetInt64(out _)).ToDictionary(c => c.Name, c => c.Value.GetInt64(), StringComparer.Ordinal)
                : new Dictionary<string, long>(StringComparer.Ordinal),
            Warnings = [.. Array(s, "warnings").Select(w => w.ValueKind == JsonValueKind.String ? w.GetString() : Text(w, "message")).OfType<string>()],
        })]);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TemplateIdentity>> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Skills.Count > 0 || plan.Sources.Count > 0)
        {
            // Skills' files and sources' connectors are read from Studio's blobs and catalogue, which the publication of a context layer brings (T10.4).
            throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "Publishing skills and sources to Prism-RAG arrives with the publication of a context layer (T10.4)."));
        }

        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var identities = new List<TemplateIdentity>();

        // Each template as a published version: its draft saved on the draft it starts from, then published. Publishing a draft that is the latest
        // version answers that version, so that a second publication is a no-op.
        foreach (var template in plan.Templates)
        {
            var path = $"rag/v1/templates/{Uri.EscapeDataString(template.Kind)}/{Uri.EscapeDataString(template.Name)}";
            string? baseHash = null;
            using (var current = await transport.SendAsync(by, bound, () => new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative)), ContextCallKind.Read, ct))
            {
                if (current.StatusCode != HttpStatusCode.NotFound)
                {
                    baseHash = Text(await ContextTransport.ReadAsync(current, ct), "draftHash");
                }
            }

            var draft = await SendJsonAsync(by, bound, HttpMethod.Put, path + "/draft", new JsonObject { ["baseHash"] = baseHash, ["document"] = Node(template.Body) }, ContextCallKind.Write, ct);
            var published = await PostAsync(by, bound, path + ":publish", new JsonObject { ["draftHash"] = Text(draft, "draftHash") }, ContextCallKind.Write, ct);
            identities.Add(new TemplateIdentity(template.Kind, template.Name, Text(published, "identity") ?? string.Empty));
        }

        // Datasets and memories by name: one that exists is used, so that a publication repeated makes nothing twice.
        var datasets = plan.Datasets.Count == 0 ? [] : await NamesAsync(by, bound, "rag/v1/datasets?limit=200", ct);
        foreach (var dataset in plan.Datasets.Where(d => d.Existing is null && !datasets.Contains(d.Name)))
        {
            await PostAsync(by, bound, "rag/v1/datasets", new JsonObject { ["name"] = dataset.Name, ["embeddingModel"] = dataset.EmbeddingModel }, ContextCallKind.Write, ct);
        }

        var memories = plan.Memories.Count == 0 ? [] : await NamesAsync(by, bound, "rag/v1/memories", ct);
        foreach (var memory in plan.Memories.Where(m => !memories.Contains(m.Name)))
        {
            await PostAsync(by, bound, "rag/v1/memories", new JsonObject { ["name"] = memory.Name, ["extractionTemplate"] = memory.Extraction }, ContextCallKind.Write, ct);
        }

        return identities;
    }

    /// <inheritdoc />
    public async ValueTask ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(pins);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        foreach (var pin in pins)
        {
            var dataset = $"rag/v1/datasets/{Uri.EscapeDataString(pin.Dataset)}";
            await SendJsonAsync(by, bound, HttpMethod.Put, dataset + "/templates", new JsonObject { ["templates"] = new JsonArray([.. pin.Templates.Select(t => (JsonNode)t)]) },
                ContextCallKind.Write, ct);
            if (reapply == ReapplyMode.AllDocuments)
            {
                await PostAsync(by, bound, dataset + "/documents:reapply", new JsonObject(), ContextCallKind.Write, ct);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var sources = new JsonArray();
        for (var i = 0; i < request.Passages.Count; i++)
        {
            var passage = request.Passages[i];
            sources.Add(passage.ValueKind == JsonValueKind.Object && passage.TryGetProperty("id", out _)
                ? Node(passage)
                : new JsonObject { ["id"] = i + 1, [passage.ValueKind == JsonValueKind.String ? "ref" : "text"] = passage.ValueKind == JsonValueKind.String ? passage.GetString() : passage.GetRawText() });
        }

        var cited = await PostAsync(by, bound, "rag/v1/citations:attribute", new JsonObject { ["text"] = request.Text, ["sources"] = sources, ["attribute"] = true }, ContextCallKind.Read, ct);
        return new CitationResult(Property(cited, "citations"), Property(cited, "sources"));
    }

    /// <inheritdoc />
    public async ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(limits);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var tenant = $"rag/v1/admin/tenants/{Uri.EscapeDataString(by.Workspace.Value)}";
        await SendJsonAsync(by, bound, HttpMethod.Put, tenant, new JsonObject { ["state"] = "active" }, ContextCallKind.Write, ct);
        await SendJsonAsync(by, bound, HttpMethod.Put, tenant + "/limits", new JsonObject
        {
            ["documents"] = limits.Documents,
            ["storageBytes"] = limits.StorageBytes,
            ["datasets"] = limits.Datasets,
            ["memories"] = limits.Memories,
            ["concurrentIngestion"] = limits.ConcurrentIngestion,
        }, ContextCallKind.Write, ct);
    }

    /// <inheritdoc />
    public async ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        using var response = await transport.SendAsync(by, bound,
            () => new HttpRequestMessage(HttpMethod.Post, new Uri($"rag/v1/admin/tenants/{Uri.EscapeDataString(by.Workspace.Value)}:erase", UriKind.Relative)), ContextCallKind.Write, ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            // An erasure already under way: the saga asks again at its next pass.
            return new ErasureReport(Component) { Completed = false, Detail = "Prism-RAG is already erasing the tenant." };
        }

        var operation = await ContextTransport.ReadAsync(response, ct);
        var status = Text(operation, "status");
        return new ErasureReport(Component)
        {
            Completed = status is "succeeded" || operation.ValueKind != JsonValueKind.Object,
            Operation = Text(operation, "id"),
            Detail = status == "failed" ? Text(operation, "errorMessage") ?? "Prism-RAG's erasure failed." : Text(operation, "message"),
        };
    }

    /// <inheritdoc />
    public async ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        using var response = await transport.SendAsync(by, bound,
            () => new HttpRequestMessage(HttpMethod.Delete, new Uri($"rag/v1/memories/users/{Uri.EscapeDataString(subject)}", UriKind.Relative)), ContextCallKind.Write, ct);
        var report = await ContextTransport.ReadAsync(response, ct);
        var total = Property(report, "total");
        return new ErasureReport(Component)
        {
            Removed = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["memory_messages"] = Number(total, "messages"),
                ["memory_items"] = Number(total, "items"),
            },
        };
    }

    /// <inheritdoc />
    public async ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var stream = request.Headers.Any(h => h.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase));
        var sent = false;
        var response = await transport.SendAsync(by, bound, () =>
        {
            // A body is a stream that can be sent once: a forwarded request is never tried again.
            if (sent)
            {
                throw new InvalidOperationException("A forwarded request is sent once.");
            }

            sent = true;
            var message = new HttpRequestMessage(new HttpMethod(request.Method), new Uri(request.Path.TrimStart('/') + (request.Query is { Length: > 0 } q ? (q.StartsWith('?') ? q : "?" + q) : string.Empty), UriKind.Relative));
            if (request.Body is { } body)
            {
                message.Content = new StreamContent(body);
            }

            foreach (var (name, value) in request.Headers.Where(h => ForwardedHeaders.Request.Contains(h.Key)))
            {
                ForwardedHeaders.Add(message, name, value);
            }

            return message;
        }, stream ? ContextCallKind.Stream : ContextCallKind.Forward, ct);

        return new ForwardedResponse((int)response.StatusCode)
        {
            Headers = [.. ForwardedHeaders.All(response)],
            Body = new ResponseStream(await response.Content.ReadAsStreamAsync(ct), response),
        };
    }

    // ---- the wire ----

    private async Task<JsonElement> PostAsync(Principal by, ContextBinding binding, string path, JsonNode body, ContextCallKind kind, CancellationToken ct) =>
        await SendJsonAsync(by, binding, HttpMethod.Post, path, body, kind, ct);

    private async Task<JsonElement> SendJsonAsync(Principal by, ContextBinding binding, HttpMethod method, string path, JsonNode body, ContextCallKind kind, CancellationToken ct)
    {
        var text = body.ToJsonString();
        using var response = await transport.SendAsync(by, binding,
            () => new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = new StringContent(text, Encoding.UTF8, "application/json") }, kind, ct);
        return await ContextTransport.ReadAsync(response, ct);
    }

    private async Task<HashSet<string>> NamesAsync(Principal by, ContextBinding binding, string path, CancellationToken ct)
    {
        using var response = await transport.SendAsync(by, binding, () => new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative)), ContextCallKind.Read, ct);
        var body = await ContextTransport.ReadAsync(response, ct);
        var items = body.ValueKind == JsonValueKind.Array ? body.EnumerateArray() : Array(body, "items");
        return [.. items.Select(i => Text(i, "name")).OfType<string>()];
    }

    private static IReadOnlyList<ContextComponent> Components(JsonElement items, string name, string schema) =>
        items.ValueKind != JsonValueKind.Array
            ? []
            : [.. items.EnumerateArray().Where(i => Text(i, "id") is not null).Select(i => new ContextComponent(Text(i, "id")!, Text(i, name) ?? Text(i, "id")!)
            {
                SettingsSchema = i.TryGetProperty(schema, out var s) && s.ValueKind == JsonValueKind.Object ? s.Clone() : PlanJson.EmptyObject,
                Version = i.TryGetProperty("version", out var v) ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.Number => v.GetRawText(),
                    _ => null,
                } : null,

                // A strategy says why it cannot run on the host; a parser says whether it can be used now, and why not (T10.2: CNV-703).
                Unavailable = Text(i, "unavailable")
                              ?? (i.TryGetProperty("available", out var available) && available.ValueKind == JsonValueKind.False
                                  ? Text(i, "reason") ?? "It cannot be used in this deployment now."
                                  : null),
            })];

    private static JsonElement.ArrayEnumerator Array(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : default;

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind == JsonValueKind.Number ? value.GetInt64() : long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0
            : 0;

    private static JsonElement Property(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value.Clone() : PlanJson.EmptyObject;

    private static JsonNode? Node(JsonElement element) => element.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(element.GetRawText());

    private sealed record CachedCatalogue(ContextCatalogue Catalogue, IReadOnlyDictionary<string, (string? ETag, JsonElement Body)> Parts, DateTimeOffset At);

    /// <summary>A forwarded body: disposing it disposes the response, and with it the call.</summary>
    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
