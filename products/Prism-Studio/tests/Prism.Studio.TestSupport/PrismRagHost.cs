using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Prism.Studio.TestSupport;

/// <summary>Prism-RAG's own host, in its minimal deployment profile (products/Prism-RAG/Prism-RAG/deploy/compose/minimal): PostgreSQL with pgvector, the
/// migrator run once, and one application container with every role, started with Testcontainers from the images Prism-RAG's build tags locally
/// (<c>prism-rag:0.1.0</c> and <c>prism-rag-migrator:0.1.0</c>; others by <c>PRISM_RAG_IMAGE</c> and <c>PRISM_RAG_MIGRATOR_IMAGE</c>). Its one issuer is
/// Studio's, by the key a binding's credential holds (HS256, the path T10.1 built for a Prism-RAG that cannot read Studio's published keys), and it reads
/// Studio's workspace roles from <c>prism_permission</c> by a role map: <c>reader</c> reads, <c>editor</c> (a builder) authors datasets and templates,
/// <c>owner</c> administers. Its models are a small OpenAI-compatible endpoint on this machine, for the embedding model a new dataset needs. When the images
/// are not there, <see cref="Unavailable"/> says why and the tests that need the host are skipped.</summary>
public sealed class PrismRagHost : IAsyncLifetime
{
    /// <summary>The issuer Studio's tokens carry in the tests of the context packages (the recorded host's too).</summary>
    public const string Issuer = "https://studio.example";

    private const string Password = "prism-rag-contract-tests";

    private INetwork? _network;
    private IContainer? _postgres;
    private IContainer? _api;
    private WebApplication? _models;

    /// <summary>The key Studio's binding signs tokens with, base64: the issuer's <c>SigningKey</c>.</summary>
    public string SharedKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>The address of Prism-RAG's API from this machine.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Why the host could not be started; null when it runs.</summary>
    public string? Unavailable { get; private set; }

    private static string ApiImage => Present(Environment.GetEnvironmentVariable("PRISM_RAG_IMAGE"), "prism-rag:0.1.0", "ghcr.io/oss-brewers/prism-rag:0.1.0");

    private static string MigratorImage =>
        Present(Environment.GetEnvironmentVariable("PRISM_RAG_MIGRATOR_IMAGE"), "prism-rag-migrator:0.1.0", "ghcr.io/oss-brewers/prism-rag-migrator:0.1.0");

    // The first of the images that this machine has, by the names Prism-RAG's build tags them with; the first named when it has none.
    private static string Present(params string?[] names)
    {
        foreach (var name in names.OfType<string>())
        {
            using var inspect = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker", $"image inspect --format x {name}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            inspect.WaitForExit(30_000);
            if (inspect.HasExited && inspect.ExitCode == 0)
            {
                return name;
            }
        }

        return names.OfType<string>().First();
    }

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        try
        {
            await StartAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Unavailable = $"Prism-RAG's host did not start: {exception.GetType().Name}: {exception.Message}"
                          + (_api is null ? string.Empty : "\n" + await LogsAsync(_api));
            await DisposeAsync();
        }
    }

    private async Task StartAsync()
    {
        // The models: an endpoint of the OpenAI form on this machine, which the container reaches at host.docker.internal.
        var models = WebApplication.CreateSlimBuilder();
        models.Logging.ClearProviders();
        models.WebHost.UseUrls("http://0.0.0.0:0");
        _models = models.Build();
        _models.MapGet("/v1/models", () => Results.Json(new { @object = "list", data = new[] { new { id = "scripted-embed", @object = "model" }, new { id = "scripted-chat", @object = "model" } } }));
        _models.MapPost("/v1/embeddings", async (HttpContext context) =>
        {
            var request = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync(context.RequestAborted))!;
            var inputs = request["input"] is JsonArray many ? many.Select(i => i!.ToString()).ToList() : [request["input"]!.ToString()];
            return Results.Json(new
            {
                @object = "list",
                model = "scripted-embed",
                data = inputs.Select((text, i) => new { @object = "embedding", index = i, embedding = Vector(text) }),
                usage = new { prompt_tokens = inputs.Count, total_tokens = inputs.Count },
            });
        });
        _models.MapPost("/v1/chat/completions", Chat);
        await _models.StartAsync();
        var port = new Uri(_models.Urls.First().Replace("0.0.0.0", "127.0.0.1", StringComparison.Ordinal)).Port;

        _network = new NetworkBuilder().Build();
        await _network.CreateAsync();
        _postgres = new ContainerBuilder("pgvector/pgvector:pg17")
            .WithNetwork(_network).WithNetworkAliases("postgres")
            .WithEnvironment("POSTGRES_DB", "prismrag").WithEnvironment("POSTGRES_USER", "prism_rag_owner").WithEnvironment("POSTGRES_PASSWORD", Password)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("pg_isready", "-U", "prism_rag_owner", "-d", "prismrag"))
            .Build();
        await _postgres.StartAsync();

        var database = new Dictionary<string, string>
        {
            ["Prism__Rag__Database__Host"] = "postgres",
            ["Prism__Rag__Database__Name"] = "prismrag",
            ["Prism__Rag__Database__OwnerUser"] = "prism_rag_owner",
            ["Prism__Rag__Database__Password"] = Password,
            ["Prism__Rag__Plugins__SearchIndex__Provider"] = "postgres",
        };
        // The migrator runs once and exits. PostgreSQL can answer its own readiness check a moment before the network reaches it: a migrator that
        // could not connect is run again, up to three times.
        for (var attempt = 1; ; attempt++)
        {
            var migrator = new ContainerBuilder(MigratorImage).WithNetwork(_network).WithEnvironment(database)
                .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new Exited(), o => o.WithTimeout(TimeSpan.FromMinutes(3)))).Build();
            try
            {
                await migrator.StartAsync();
            }
            catch (Exception exception) when (exception.GetType().Name == "ContainerNotRunningException")
            {
                // Testcontainers reports an exit before its checks; the exit code says how it went.
            }

            var exit = await migrator.GetExitCodeAsync();
            var logs = exit == 0 ? string.Empty : await LogsAsync(migrator);
            await migrator.DisposeAsync();
            if (exit == 0)
            {
                break;
            }

            if (attempt >= 3 || !logs.Contains("Failed to connect", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The migrator exited with {exit}: {logs}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var settings = new Dictionary<string, string>(database)
        {
            ["ASPNETCORE_HTTP_PORTS"] = "8080",
            ["Prism__Rag__Host__Roles"] = "all",
            ["Prism__Rag__Jobs__Queues__ingestion__Concurrency"] = "1",
            ["Prism__Rag__Jobs__Queues__memory__Concurrency"] = "1",
            ["Prism__Rag__Jobs__Queues__connectors__Concurrency"] = "1",
            ["Prism__Rag__Jobs__Queues__webhooks__Concurrency"] = "1",
            ["Prism__Rag__PublicUrl"] = "http://localhost:8080",
            ["Prism__Rag__Plugins__JobQueue__Provider"] = "postgres",
            ["Prism__Rag__Plugins__EventBus__Provider"] = "postgres",
            ["Prism__Rag__Plugins__Leases__Provider"] = "postgres",
            ["Prism__Rag__Plugins__BlobStore__Provider"] = "filesystem",
            ["Prism__Rag__Plugins__BlobStore__Options__Root"] = "/tmp/blobs",
            ["Prism__Rag__Plugins__SecretStore__Provider"] = "dataprotection",
            ["Prism__Rag__Plugins__SecretStore__Options__KeyEncryption"] = "Key",
            ["Prism__Rag__Plugins__SecretStore__Options__Key"] = key,
            ["Prism__Rag__Access__DataProtection__KeyEncryption"] = "Key",
            ["Prism__Rag__Access__DataProtection__Key"] = key,
            ["Prism__Rag__Security__AllowPlainHttp"] = "true",

            // Studio's tokens: HS256 by the binding's key, Studio's workspace roles read from prism_permission.
            ["Prism__Rag__Access__Issuers__0__Name"] = "studio",
            ["Prism__Rag__Access__Issuers__0__Issuer"] = Issuer,
            ["Prism__Rag__Access__Issuers__0__Audience"] = "prism-rag",
            ["Prism__Rag__Access__Issuers__0__SigningKey"] = SharedKey,
            ["Prism__Rag__Access__Issuers__0__RequireHttpsMetadata"] = "false",
            ["Prism__Rag__Access__Issuers__0__Claims__Roles"] = "prism_permission",
            ["Prism__Rag__Access__Issuers__0__Claims__Permissions"] = "prism_rag_permissions",
            ["Prism__Rag__Access__RoleMap__reader__0"] = "rag.knowledge.read",
            ["Prism__Rag__Access__RoleMap__editor__0"] = "rag.knowledge.read",
            ["Prism__Rag__Access__RoleMap__editor__1"] = "rag.knowledge.create",
            ["Prism__Rag__Access__RoleMap__editor__2"] = "rag.knowledge.write",
            ["Prism__Rag__Access__RoleMap__editor__3"] = "rag.templates.publish",
            ["Prism__Rag__Access__RoleMap__editor__4"] = "rag.sources.manage",
            ["Prism__Rag__Access__RoleMap__owner__0"] = "rag.admin.manage",

            // The models.
            ["Prism__Gateway__Connections__scripted__Provider"] = "openai-compatible",
            ["Prism__Gateway__Connections__scripted__Endpoint"] = $"http://host.docker.internal:{port}/v1",
            ["Prism__Gateway__Connections__scripted__AllowInsecureTransport"] = "true",
            ["Prism__Gateway__Defaults__Chat"] = "scripted/scripted-chat",
            ["Prism__Gateway__Defaults__Embedding"] = "scripted/scripted-embed",
            ["Prism__Gateway__Catalogue__scripted/scripted-embed__Kind"] = "Embedding",
            ["Prism__Gateway__Catalogue__scripted/scripted-embed__EmbeddingDimensions"] = "256",
            ["Prism__Gateway__Catalogue__scripted/scripted-chat__Kind"] = "Chat",
            ["Prism__Gateway__Catalogue__scripted/scripted-chat__ContextWindow"] = "32000",
            ["Prism__Gateway__Catalogue__scripted/scripted-chat__MaxOutputTokens"] = "1024",
            ["Prism__Gateway__Catalogue__scripted/scripted-chat__Capabilities__0"] = "Streaming",
            ["Prism__Gateway__Catalogue__scripted/scripted-chat__Capabilities__1"] = "StructuredOutput",
            ["Prism__Rag__Http__Outbound__AllowedHosts__0"] = "host.docker.internal",

            // The database's one login is its superuser, as the image of PostgreSQL makes it: the gateway's guard against a role that can bypass
            // row-level security is for a deployment, not this test.
            ["Prism__Gateway__Stores__PostgreSql__RefuseBypassRls"] = "false",
        };
        var plugins = new[]
        {
            "queue.postgres", "search.postgres", "storage.filesystem", "secrets.dataprotection", "analysis.standard", "parsing.text", "parsing.web", "parsing.office",
            "parsing.pdf", "chunking.builtin", "compilation.builtin", "rerank.http", "connector.rss", "connector.rest", "functions.builtin", "strategies.builtin",
        };
        for (var i = 0; i < plugins.Length; i++)
        {
            settings[$"Prism__Rag__Plugins__Load__Enabled__{i}"] = plugins[i];
        }

        _api = new ContainerBuilder(ApiImage).WithNetwork(_network).WithEnvironment(settings).WithPortBinding(8080, assignRandomHostPort: true)
            .WithExtraHost("host.docker.internal", "host-gateway")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health/ready"), o => o.WithTimeout(TimeSpan.FromMinutes(3))))
            .Build();
        await _api.StartAsync();
        Address = new Uri($"http://{_api.Hostname}:{_api.GetMappedPublicPort(8080)}/");
    }

    /// <summary>The host's log, for a test that fails.</summary>
    public async Task<string> LogsAsync() => _api is null ? string.Empty : await LogsAsync(_api);

    private static async Task<string> LogsAsync(IContainer container)
    {
        var (stdout, stderr) = await container.GetLogsAsync();
        var text = stdout + stderr;
        return text.Length > 6000 ? text[^6000..] : text;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
            _api = null;
        }

        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
            _postgres = null;
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
            _network = null;
        }

        if (_models is not null)
        {
            await _models.DisposeAsync();
            _models = null;
        }
    }

    // The chat model (T10.6): asked for an answer from Prism-RAG's sources (<source id="n" …>text</source>), it answers with the first sentence of
    // the first source, cited [ID:n], streamed when asked; asked anything else, it answers {}.
    private static async Task Chat(HttpContext context)
    {
        var request = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync(context.RequestAborted))!;
        var prompt = string.Join("\n", (request["messages"] as JsonArray ?? []).Select(m => m?["content"] is JsonValue v ? v.ToString() : m?["content"]?.ToJsonString() ?? string.Empty));
        var source = System.Text.RegularExpressions.Regex.Match(prompt, "<source id=\\\"(\\d+)\\\"[^>]*>\\s*(.+?)(?:\\.|\\n|</source>)", System.Text.RegularExpressions.RegexOptions.Singleline);
        var answer = source.Success ? $"{source.Groups[2].Value.Trim()}. [ID:{source.Groups[1].Value}]" : "{}";
        if (request["stream"]?.GetValue<bool>() != true)
        {
            await Results.Json(new
            {
                id = "chat-1",
                @object = "chat.completion",
                model = "scripted-chat",
                choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } },
                usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 },
            }).ExecuteAsync(context);
            return;
        }

        context.Response.ContentType = "text/event-stream";
        var half = answer.Length / 2;
        foreach (var piece in new[] { answer[..half], answer[half..] })
        {
            await context.Response.WriteAsync("data: " + System.Text.Json.JsonSerializer.Serialize(new
            {
                id = "chat-1",
                @object = "chat.completion.chunk",
                model = "scripted-chat",
                choices = new[] { new { index = 0, delta = new { role = "assistant", content = piece }, finish_reason = (string?)null } },
            }) + "\n\n", context.RequestAborted);
        }

        await context.Response.WriteAsync("data: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            id = "chat-1",
            @object = "chat.completion.chunk",
            model = "scripted-chat",
            choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } },
            usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 },
        }) + "\n\ndata: [DONE]\n\n", context.RequestAborted);
    }

    // A vector of 256 numbers made from the text, the same for the same text.
    private static float[] Vector(string text)
    {
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var vector = new float[256];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (seed[i % seed.Length] - 128) / 128f;
        }

        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        return [.. vector.Select(v => norm == 0 ? 0 : v / norm)];
    }

    /// <summary>Done when the container has exited: the migrator.</summary>
    private sealed class Exited : IWaitUntil
    {
        public Task<bool> UntilAsync(IContainer container) => Task.FromResult(container.State == TestcontainersStates.Exited);
    }
}
