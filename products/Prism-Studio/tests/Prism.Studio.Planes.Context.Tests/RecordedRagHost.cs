using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>What the recorded host saw of a caller: the claims of the token it validated.</summary>
public sealed record SeenCaller(string Path, string? Subject, string? Tenant, IReadOnlyList<string> Groups, string? Kind, string? Audience, string? Issuer, string Algorithm,
    IReadOnlyList<string> Permissions);

/// <summary>A request as the recorded host received it.</summary>
public sealed record RecordedRequest(string Method, string Path, string Query, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>A recorded Prism-RAG host (the plan allows one for T10.1): the routes the context plane calls, answering in the shapes of Prism-RAG's published
/// description (products/Prism-RAG/Prism-RAG/openapi/v1.json), and validating each caller's token as Prism-RAG's host does, ES256 by Studio's published
/// key or HS256 by a shared key, its issuer, its audience <c>prism-rag</c> and its expiry. The same routes run over HTTP, on a loopback port, and as a
/// request pipeline for the in-process binding.</summary>
public sealed class RecordedRagHost : IAsyncDisposable
{
    private readonly List<WebApplication> _apps = [];

    private RecordedRagHost()
    {
    }

    /// <summary>The issuer Studio's tokens carry.</summary>
    public const string Issuer = "https://studio.example";

    /// <summary>The key that verifies ES256 tokens: the public part of Studio's signing key.</summary>
    public ECDsa? VerifyingKey { get; set; }

    /// <summary>The key that verifies HS256 tokens, when a binding has a credential.</summary>
    public byte[]? SharedKey { get; set; }

    /// <summary>The API version the host's description publishes.</summary>
    public string ApiVersion { get; set; } = "1.0.0";

    /// <summary>When true, every route answers 503, as a stopped Prism-RAG behind a proxy would.</summary>
    public bool Stopped { get; set; }

    /// <summary>How many requests reached the host.</summary>
    public int Hits => _hits;

    private int _hits;

    /// <summary>The callers it validated, in order.</summary>
    public ConcurrentQueue<SeenCaller> Seen { get; } = new();

    /// <summary>The requests it received, in order.</summary>
    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    /// <summary>The tenants it holds.</summary>
    public ConcurrentDictionary<string, JsonObject> Tenants { get; } = new(StringComparer.Ordinal);

    /// <summary>The templates it holds, by kind and name, with their draft hash.</summary>
    public ConcurrentDictionary<string, string> Templates { get; } = new(StringComparer.Ordinal);

    /// <summary>Templates whose publication is refused, by kind and name, with the finding's message.</summary>
    public ConcurrentDictionary<string, string> Refused { get; } = new(StringComparer.Ordinal);

    /// <summary>The skills stored, by name, with the version each was stored at.</summary>
    public ConcurrentDictionary<string, string> Skills { get; } = new(StringComparer.Ordinal);

    /// <summary>Datasets and memories made, by name.</summary>
    public ConcurrentBag<string> Made { get; } = [];

    /// <summary>Data sources made, by name, with their identifiers, and their links to datasets as <c>dataset/source</c>.</summary>
    public ConcurrentDictionary<string, string> Sources { get; } = new(StringComparer.Ordinal);

    /// <summary>The links of data sources to datasets, as <c>dataset/source</c>.</summary>
    public ConcurrentBag<string> Links { get; } = [];

    /// <summary>Chunkers beyond the recorded one, as a plugin added to Prism-RAG would add them.</summary>
    public ConcurrentBag<string> ExtraChunkers { get; } = [];

    /// <summary>Parts of the catalogue as a Prism-RAG host answered them, by part (<c>parsers</c> and the others), which replace the host's own small
    /// answers (T10.2).</summary>
    public ConcurrentDictionary<string, string> RecordedCatalogue { get; } = new(StringComparer.Ordinal);

    /// <summary>Released once for each event of the stream after the first.</summary>
    public SemaphoreSlim NextEvent { get; } = new(0);

    /// <summary>The address of the host over HTTP.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>The host as a pipeline, for the in-process binding.</summary>
    public IEmbeddedContextHost Embedded { get; private set; } = null!;

    /// <summary>Starts the host on a loopback port and builds its pipeline.</summary>
    public static async Task<RecordedRagHost> StartAsync()
    {
        var host = new RecordedRagHost();
        var overHttp = host.Build(kestrel: true);
        await overHttp.StartAsync();
        host.Address = new Uri(overHttp.Urls.First() + "/");
        var inProcess = host.Build(kestrel: false);
        host.Embedded = new EmbeddedPipeline(((IApplicationBuilder)inProcess).Build(), inProcess.Services);
        return host;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }

        NextEvent.Dispose();
    }

    private sealed record EmbeddedPipeline(RequestDelegate Pipeline, IServiceProvider Services) : IEmbeddedContextHost;

    private WebApplication Build(bool kestrel)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        if (kestrel)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }

        var app = builder.Build();
        _apps.Add(app);
        app.Use(async (context, next) =>
        {
            Interlocked.Increment(ref _hits);
            context.Request.EnableBuffering();
            var body = await new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true).ReadToEndAsync(context.RequestAborted);
            context.Request.Body.Position = 0;
            Requests.Enqueue(new RecordedRequest(context.Request.Method, context.Request.Path.Value ?? string.Empty, context.Request.QueryString.Value ?? string.Empty,
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body));
            if (Stopped)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            var path = context.Request.Path.Value ?? string.Empty;
            if (path is "/health/ready" or "/openapi/v1.json")
            {
                await next(context);
                return;
            }

            if (Validate(context) is { } refusal)
            {
                await Problem(context, 401, "rag.auth.token_invalid", refusal);
                return;
            }

            await next(context);
        });
        app.UseRouting();
        Map(app);
        app.UseEndpoints(_ => { });
        return app;
    }

    private string? Validate(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return "no token";
        }

        var parts = header[7..].Split('.');
        if (parts.Length != 3)
        {
            return "not a token";
        }

        var head = JsonNode.Parse(Decode(parts[0]))!.AsObject();
        var claims = JsonNode.Parse(Decode(parts[1]))!.AsObject();
        var input = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        var signature = Decode(parts[2]);
        var algorithm = (string?)head["alg"] ?? string.Empty;
        var valid = algorithm switch
        {
            "ES256" => VerifyingKey?.VerifyData(input, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) == true,
            "HS256" => SharedKey is { } key && CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, input), signature),
            _ => false,
        };
        if (!valid)
        {
            return "bad signature";
        }

        if ((string?)claims["aud"] != "prism-rag" || (string?)claims["iss"] != Issuer || (long?)claims["exp"] <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return "wrong audience, issuer or lifetime";
        }

        Seen.Enqueue(new SeenCaller(context.Request.Path.Value ?? string.Empty, (string?)claims["sub"], (string?)claims["tenant_id"],
            [.. (claims["groups"] as JsonArray ?? []).Select(g => (string)g!)], (string?)claims["prism_principal_kind"], (string?)claims["aud"], (string?)claims["iss"], algorithm,
            [.. (claims["prism_permission"] as JsonArray ?? []).Select(g => (string)g!)]));
        return null;
    }

    private static byte[] Decode(string part)
    {
        var text = part.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));
    }

    private static Task Problem(HttpContext context, int status, string code, string detail)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        return context.Response.WriteAsync(new JsonObject { ["status"] = status, ["code"] = code, ["detail"] = detail, ["retryable"] = false }.ToJsonString());
    }

    /// <summary>What the format of a template says of it, without a catalogue: a kind of the four, a name, and for each kind the members it needs, of
    /// the types the format gives them (Prism-RAG's L04, section 1). A plugin, a function or a skill it names is not checked here.</summary>
    internal static JsonArray FormatFindings(JsonObject template)
    {
        var findings = new JsonArray();
        void Add(string pointer, string message) => findings.Add(new JsonObject { ["code"] = "TPL-100", ["pointer"] = pointer, ["message"] = message, ["severity"] = "error" });
        var kind = (string?)template["kind"];
        if (template["name"] is not JsonValue name || !name.TryGetValue<string>(out var text) || text.Length == 0)
        {
            Add("/name", "A template has a name.");
        }

        switch (kind)
        {
            case "ingestion":
                if (template["match"] is { } match && match is not JsonObject)
                {
                    Add("/match", "A match is an object.");
                }

                if (template["stages"] is not JsonObject stages)
                {
                    Add("/stages", "An ingestion template has stages.");
                }
                else
                {
                    foreach (var (stage, value) in stages)
                    {
                        var expected = stage switch { "enrich" or "extract" => "list", "compile" => "text", _ => "object" };
                        var fits = expected switch { "list" => value is JsonArray, "text" => value is JsonValue v && v.TryGetValue<string>(out _), _ => value is JsonObject };
                        if (stage is not ("parse" or "chunk" or "enrich" or "extract" or "compile" or "embed" or "index"))
                        {
                            Add("/stages/" + stage, $"There is no stage '{stage}'.");
                        }
                        else if (!fits)
                        {
                            Add("/stages/" + stage, $"The stage '{stage}' is an {expected}.");
                        }
                    }
                }

                break;
            case "extraction":
                if (template["skill"] is null && template["instructions"] is null)
                {
                    Add("/skill", "An extraction names a skill or gives instructions.");
                }

                if ((string?)template["scope"] is { } scope && scope is not ("chunk" or "document" or "dataset" or "message"))
                {
                    Add("/scope", "A scope is chunk, document, dataset or message.");
                }

                break;
            case "compilation":
                if (template["compilers"] is not JsonArray)
                {
                    Add("/compilers", "A compilation template lists its compilers.");
                }

                break;
            case "retrieval":
                if (template["strategy"] is not JsonValue strategy || !strategy.TryGetValue<string>(out _))
                {
                    Add("/strategy", "A retrieval template names its strategy.");
                }

                break;
            default:
                Add("/kind", "A template is of the kind ingestion, extraction, compilation or retrieval.");
                break;
        }

        return findings;
    }

    private static IResult Json(JsonNode node, int status = 200) => Results.Text(node.ToJsonString(), "application/json", Encoding.UTF8, status);

    private void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/health/ready", () => Results.Text("Healthy"));
        app.MapGet("/openapi/v1.json", () => Json(new JsonObject { ["openapi"] = "3.1.1", ["info"] = new JsonObject { ["title"] = "Prism-RAG API", ["version"] = ApiVersion } }));

        // The catalogue: each part with an entity tag, and 304 when the caller has it.
        app.MapGet("/rag/v1/catalog/{part}", (HttpContext context, string part) =>
        {
            var items = RecordedCatalogue.TryGetValue(part, out var recorded) ? JsonNode.Parse(recorded)!.AsArray() : part switch
            {
                "parsers" => [new JsonObject { ["id"] = "pdf", ["displayName"] = "PDF", ["version"] = "1", ["formats"] = new JsonArray("pdf"), ["optionsSchema"] = Schema("ocr") }],
                "chunkers" => [.. new[] { "token" }.Concat(ExtraChunkers.Order()).Select(id => (JsonNode)new JsonObject { ["id"] = id, ["displayName"] = id + " chunker", ["optionsSchema"] = Schema("size") })],
                "enrichers" => [new JsonObject { ["id"] = "keywords", ["displayName"] = "Keywords", ["optionsSchema"] = Schema("count") }],
                "compilers" => [new JsonObject { ["id"] = "graph", ["displayName"] = "Graph", ["optionsSchema"] = Schema("depth") }],
                "functions" => [new JsonObject { ["id"] = "dates.normalise", ["version"] = "1", ["summary"] = "Normalises dates", ["inputSchema"] = Schema("text") }],
                "strategies" => [new JsonObject { ["id"] = "hybrid", ["sectionSchema"] = Schema("weight"), ["requires"] = new JsonArray(), ["unavailable"] = null }],
                _ => [],
            };
            var etag = "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(items.ToJsonString())))[..16] + "\"";
            if (context.Request.Headers.IfNoneMatch.ToString() == etag)
            {
                return Results.StatusCode(304);
            }

            context.Response.Headers.ETag = etag;
            return Json(items);
        });

        // A template written in the format prism.rag/1.0 is answered for itself, by the format's own rules that need no catalogue (T10.3); any other
        // document by the recorded finding.
        app.MapPost("/rag/v1/templates:validate", async (HttpContext context) =>
        {
            var request = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync(context.RequestAborted)) as JsonObject;
            var findings = request?["document"] is JsonObject document && (string?)document["template"] == "prism.rag/1.0"
                ? FormatFindings(document)
                : new JsonArray(new JsonObject { ["code"] = "TPL-210", ["pointer"] = "/stages/1/chunker", ["message"] = "No such chunker.", ["severity"] = "error" });
            return Json(new JsonObject { ["findings"] = findings, ["identity"] = null, ["resolved"] = null });
        });
        app.MapPost("/rag/v1/templates:test", () => Json(new JsonObject
        {
            ["template"] = "contracts",
            ["identity"] = "sha256:abc",
            ["stages"] = new JsonArray(
                new JsonObject { ["stage"] = "parse", ["status"] = "succeeded", ["durationMs"] = "4", ["counters"] = new JsonObject { ["blocks"] = "3" }, ["result"] = new JsonObject { ["blocks"] = new JsonArray("Page 1") } },
                new JsonObject { ["stage"] = "chunk", ["status"] = "failed", ["durationMs"] = 1, ["message"] = "The sample has no text." }),
            ["usage"] = new JsonObject(),
        }));
        app.MapGet("/rag/v1/templates/{kind}/{name}", (string kind, string name) =>
            Templates.TryGetValue(kind + "/" + name, out var hash) ? Json(new JsonObject { ["kind"] = kind, ["name"] = name, ["draftHash"] = hash }) : Results.NotFound());
        app.MapPut("/rag/v1/templates/{kind}/{name}/draft", async (HttpContext context, string kind, string name) =>
        {
            var body = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!.AsObject();
            var current = Templates.GetValueOrDefault(kind + "/" + name);
            if ((string?)body["baseHash"] != current)
            {
                return Json(new JsonObject { ["status"] = 409, ["code"] = "rag.template.draft_changed" }, 409);
            }

            var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body["document"]!.ToJsonString())))[..12];
            Templates[kind + "/" + name] = hash;
            return Json(new JsonObject { ["name"] = name, ["kind"] = kind, ["draftHash"] = hash, ["findings"] = new JsonArray() });
        });
        app.MapPost("/rag/v1/templates/{kind}/{name}:publish", async (HttpContext context, string kind, string name) =>
        {
            var body = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!.AsObject();
            if (Refused.TryGetValue(kind + "/" + name, out var finding))
            {
                return Json(new JsonObject
                {
                    ["status"] = 422,
                    ["code"] = "template.invalid",
                    ["detail"] = finding,
                    ["findings"] = new JsonArray(new JsonObject { ["code"] = "TPL-210", ["pointer"] = "/stages/chunk/chunker", ["message"] = finding, ["severity"] = "error" }),
                }, 422);
            }

            var identity = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((string?)body["draftHash"] ?? string.Empty)));
            return Json(new JsonObject { ["name"] = name, ["kind"] = kind, ["version"] = 1, ["identity"] = identity, ["unchanged"] = false });
        });
        app.MapPut("/rag/v1/skills/{name}/versions", async (HttpContext context, string name) =>
        {
            using var copy = new MemoryStream();
            await context.Request.Body.CopyToAsync(copy, context.RequestAborted);
            copy.Position = 0;
            using var zip = new System.IO.Compression.ZipArchive(copy, System.IO.Compression.ZipArchiveMode.Read);
            var lines = zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal).Select(e =>
            {
                using var stream = e.Open();
                return e.FullName + "\0" + Convert.ToHexStringLower(SHA256.HashData(stream)) + "\n";
            });
            var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))));
            Skills[name] = version;
            return Json(new JsonObject { ["name"] = name, ["version"] = version, ["created"] = true, ["files"] = new JsonArray() });
        });
        app.MapGet("/rag/v1/datasets", () => Json(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = "ds_existing", ["name"] = "existing" }), ["nextCursor"] = null }));
        app.MapPost("/rag/v1/datasets", async (HttpContext context) =>
        {
            Made.Add("dataset:" + (string?)JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!["name"]);
            return Json(new JsonObject { ["id"] = "ds_new" }, 201);
        });
        app.MapGet("/rag/v1/memories", () => Json(new JsonArray()));
        app.MapPost("/rag/v1/memories", async (HttpContext context) =>
        {
            Made.Add("memory:" + (string?)JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!["name"]);
            return Json(new JsonObject { ["id"] = "mem_new" }, 201);
        });
        app.MapPut("/rag/v1/datasets/{dataset}/templates", (string dataset) => Json(new JsonObject { ["pins"] = new JsonArray(), ["affectedDocuments"] = "2" }));
        app.MapGet("/rag/v1/datasets/{dataset}/stats", (string dataset) => Json(new JsonObject { ["documents"] = "4", ["chunks"] = 40, ["tokens"] = 4000, ["bytes"] = 1024 }));
        app.MapPost("/rag/v1/datasets/{dataset}/documents:reapply", (string dataset) =>
            Json(new JsonObject { ["changed"] = new JsonArray("doc_1"), ["unchanged"] = 3, ["runs"] = new JsonArray(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["documentId"] = "doc_1" }) }));
        app.MapGet("/rag/v1/data-sources", () => Json(new JsonArray([.. Sources.Select(s => (JsonNode)new JsonObject { ["id"] = s.Value, ["name"] = s.Key })])));
        app.MapPost("/rag/v1/data-sources", async (HttpContext context) =>
        {
            var name = (string?)JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!["name"] ?? string.Empty;
            var id = Sources.GetOrAdd(name, _ => Guid.NewGuid().ToString());
            Made.Add("source:" + name);
            return Json(new JsonObject { ["id"] = id, ["name"] = name }, 201);
        });
        app.MapGet("/rag/v1/datasets/{dataset}/data-sources", (string dataset) =>
            Json(new JsonArray([.. Links.Where(l => l.StartsWith(dataset + "/", StringComparison.Ordinal)).Select(l => (JsonNode)new JsonObject { ["id"] = l, ["dataSource"] = l[(dataset.Length + 1)..] })])));
        app.MapPost("/rag/v1/datasets/{dataset}/data-sources", async (HttpContext context, string dataset) =>
        {
            var source = (string?)JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!["dataSource"];
            Links.Add(dataset + "/" + source);
            Made.Add("link:" + dataset);
            return Json(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["dataSource"] = source, ["dataset"] = dataset }, 201);
        });
        app.MapPost("/rag/v1/citations:attribute", () => Json(new JsonObject
        {
            ["text"] = "Refunds take 14 days.",
            ["citations"] = new JsonArray(new JsonObject { ["start"] = 0, ["end"] = 21, ["sources"] = new JsonArray(1) }),
            ["sources"] = new JsonArray(new JsonObject { ["id"] = 1, ["document"] = "doc_refunds" }),
        }));
        app.MapPut("/rag/v1/admin/tenants/{tenant}", (string tenant) =>
        {
            Tenants.TryAdd(tenant, new JsonObject());
            return Json(new JsonObject { ["tenant"] = tenant, ["state"] = "active", ["displayName"] = null, ["updatedAt"] = null });
        });
        app.MapPut("/rag/v1/admin/tenants/{tenant}/limits", async (HttpContext context, string tenant) =>
        {
            Tenants[tenant] = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!.AsObject();
            return Json(new JsonObject { ["tenant"] = tenant, ["quotas"] = new JsonArray() });
        });
        app.MapPost("/rag/v1/admin/tenants/{tenant}:erase", (string tenant) =>
        {
            Tenants.TryRemove(tenant, out _);
            return Json(new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["kind"] = "tenant.erase", ["status"] = "succeeded", ["progress"] = 100, ["message"] = "Erased." }, 202);
        });
        app.MapDelete("/rag/v1/memories/users/{subject}", (string subject) =>
            Json(new JsonObject { ["memories"] = new JsonArray(), ["total"] = new JsonObject { ["messages"] = "2", ["items"] = 3 } }));

        // A route the Context area forwards, which echoes what it received, and a server-sent stream that waits between events.
        app.MapMethods("/rag/v1/datasets/{dataset}/documents", ["GET", "POST"], (HttpContext context, string dataset) =>
        {
            context.Response.Headers["X-Internal-Trace"] = "secret-internal";
            context.Response.Headers.ETag = "\"docs-1\"";
            return Json(new JsonObject { ["items"] = new JsonArray(), ["dataset"] = dataset });
        });
        app.MapGet("/rag/v1/datasets/{dataset}/events", async (HttpContext context, string dataset) =>
        {
            context.Response.ContentType = "text/event-stream";
            for (var i = 1; i <= 3; i++)
            {
                if (i > 1)
                {
                    await NextEvent.WaitAsync(context.RequestAborted);
                }

                await context.Response.WriteAsync($"id: {i}\ndata: {{\"progress\":{i}}}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        });
    }

    private static JsonObject Schema(string property) =>
        new() { ["type"] = "object", ["properties"] = new JsonObject { [property] = new JsonObject { ["type"] = "string" } } };
}
