using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>The classes of route that rate limits and body sizes are set for (design document 07, sections 5 and 6).</summary>
public enum EndpointClass
{
    /// <summary>The management API: limited per credential.</summary>
    Management,

    /// <summary>Signing in, registering and recovering an account: limited per client address.</summary>
    Authentication,

    /// <summary>The public embed endpoints: limited per token and client address.</summary>
    PublicEmbed,

    /// <summary>The agent webhooks (WP-6.11): limited per client address and webhook path.</summary>
    Webhook,

    /// <summary>
    /// Inference: completions, agent runs, retrieval, the OpenAI-compatible API and the MCP server (WP-9.10). Limited per
    /// credential and workspace, and in how many run at once in a workspace.
    /// </summary>
    Inference,
}

/// <summary>What a request counts against in its workspace's limits of requests in flight (WP-9.10).</summary>
public enum ConcurrencyClass
{
    /// <summary>An inference request: a completion, an agent run, a retrieval, a call of the compatible APIs.</summary>
    Inference,

    /// <summary>An upload: a route whose body is streamed.</summary>
    Upload,
}

/// <summary>The class a route belongs to, when it is not the management API's.</summary>
/// <param name="Class">The class.</param>
public sealed record EndpointClassMetadata(EndpointClass Class);

/// <summary>
/// A route whose body is streamed, such as an upload: it is not held to the management API's limit, and its handler
/// enforces its own as it reads (a body over <paramref name="Limit"/> is refused with 413 before it is read at all).
/// </summary>
/// <param name="Limit">The largest body the route accepts, read from the request's services.</param>
public sealed record StreamedBodyMetadata(Func<IServiceProvider, long> Limit)
{
    /// <summary>
    /// The media types the API description gives the body; <c>application/octet-stream</c> by default. They describe the
    /// body only: unlike declared accepted types, they never refuse a request before it is authorized.
    /// </summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = ["application/octet-stream"];
}

/// <summary>Declares a route with a streamed body.</summary>
public static class StreamedBodyExtensions
{
    /// <summary>The route streams its body, up to the limit given, which its handler enforces as it reads.</summary>
    public static TBuilder WithStreamedBody<TBuilder>(this TBuilder builder, Func<IServiceProvider, long> limit)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new StreamedBodyMetadata(limit));

    /// <summary>The route streams its body of one of the media types given, up to the limit given.</summary>
    public static TBuilder WithStreamedBody<TBuilder>(this TBuilder builder, Func<IServiceProvider, long> limit, IReadOnlyList<string> contentTypes)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new StreamedBodyMetadata(limit) { ContentTypes = contentTypes });
}

/// <summary>The runtime settings of the API conventions (design document 07, section 6: limits are runtime settings).</summary>
public static class ApiSettings
{
    /// <summary>Requests a minute per client address on the authentication routes.</summary>
    public static readonly SettingKey<int> AuthenticationPerMinute = new("ratelimit.authentication_per_minute", 10, SettingScope.Platform, "Requests a minute per client address on the authentication routes.", PositiveLimit);

    /// <summary>Requests a minute per credential on the management API.</summary>
    public static readonly SettingKey<int> ManagementPerMinute = new("ratelimit.management_per_minute", 600, SettingScope.Platform, "Requests a minute per credential on the management API.", PositiveLimit);

    /// <summary>Requests a minute per embed token and client address on the public embed routes.</summary>
    public static readonly SettingKey<int> PublicEmbedPerMinute = new("ratelimit.public_embed_per_minute", 30, SettingScope.Platform, "Requests a minute per embed token and client address on the public embed routes.", PositiveLimit);

    /// <summary>Requests a minute per client address and webhook on the agent webhooks.</summary>
    public static readonly SettingKey<int> WebhookPerMinute = new("ratelimit.webhook_per_minute", 120, SettingScope.Platform, "Requests a minute per client address and webhook on the agent webhooks.", PositiveLimit);

    /// <summary>Requests a minute per credential and workspace on the inference routes (design document 07, section 6).</summary>
    public static readonly SettingKey<int> InferencePerMinute = new("ratelimit.inference_per_minute", 60, SettingScope.Platform, "Requests a minute per credential and workspace on the inference routes: completions, agent runs, retrieval, the OpenAI-compatible API and MCP.", PositiveLimit);

    /// <summary>Inference requests one workspace may have in flight at once, a stream counting until it ends.</summary>
    public static readonly SettingKey<int> InferenceConcurrencyPerWorkspace = new("ratelimit.inference_concurrency_per_workspace", 20, SettingScope.Platform, "Inference requests one workspace may have in flight at once; a stream counts until it ends.", PositiveLimit);

    /// <summary>Uploads one workspace may have in flight at once.</summary>
    public static readonly SettingKey<int> UploadConcurrencyPerWorkspace = new("ratelimit.upload_concurrency_per_workspace", 8, SettingScope.Platform, "Uploads one workspace may have in flight at once.", PositiveLimit);

    /// <summary>The largest request body of the management API, in bytes.</summary>
    public static readonly SettingKey<long> ManagementBodyLimit = new("requests.management_body_bytes", 1024 * 1024, SettingScope.Platform, "The largest request body of the management API, in bytes.", value => value is >= 1024 and <= 100 * 1024 * 1024 ? null : "Choose from 1 KiB to 100 MiB.");

    /// <summary>The largest request body of the authentication routes, in bytes.</summary>
    public const long AuthenticationBodyLimit = 64 * 1024;

    private static string? PositiveLimit(int value) => value is >= 1 and <= 1_000_000 ? null : "Choose from 1 to 1,000,000.";
}

/// <summary>
/// The rate limits of the API (design document 07, section 6): a fixed window of a minute per route class and
/// partition (credential, client address, or embed token and address), with the limit read from the runtime
/// settings, so that a change takes effect at once. A refusal is 429 with <c>Retry-After</c>. The API, the
/// OpenAI-compatible API and the MCP server are all limited (WP-9.10). The partitions are kept by a partitioned
/// limiter that lets go of idle ones, so that many callers never reset the windows of the others.
/// </summary>
public sealed class RateLimitingMiddleware : IMiddleware, IDisposable
{
    /// <summary>The code of a refused request.</summary>
    public const string Code = ApiErrorCodes.RateLimitExceeded;

    /// <summary>The address prefixes the limits apply to.</summary>
    public static IReadOnlyList<string> LimitedPrefixes { get; } = ApiSurfaces.Prefixes;

    private static readonly TimeSpan _window = TimeSpan.FromMinutes(1);

    // The limit is part of the partition's key: when the setting changes, a new window with the new limit starts.
    private readonly PartitionedRateLimiter<(string Key, int Limit)> _limiter = PartitionedRateLimiter.Create<(string Key, int Limit), string>(
        resource => RateLimitPartition.GetFixedWindowLimiter(resource.Key, _ => new FixedWindowRateLimiterOptions { PermitLimit = resource.Limit, Window = _window, QueueLimit = 0, AutoReplenishment = true }));

    /// <summary>Admits the request, or answers 429.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!IsLimited(context.Request.Path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var endpointClass = ClassOf(context);
        var settings = context.RequestServices.GetService<ISettings>();
        var limit = settings is null ? Default(endpointClass) : await settings.GetAsync(Key(endpointClass), null, context.RequestAborted).ConfigureAwait(false);
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var credential = context.User.FindFirstValue(PrismRagClaimTypes.CredentialId) ?? context.User.FindFirstValue(PrismRagClaimTypes.Subject);
        var partition = endpointClass switch
        {
            EndpointClass.Authentication => address,

            // The token the authentication accepted, never the header as sent: a caller who varies an invalid header
            // stays in the window of its address.
            EndpointClass.PublicEmbed => (context.User.FindFirstValue(PrismRagClaimTypes.CredentialId) ?? "anonymous") + "@" + address,
            EndpointClass.Webhook => context.Request.Path.Value + "@" + address,
            EndpointClass.Inference => (credential ?? address) + "|" + (context.User.FindFirstValue(PrismRagClaimTypes.Workspace) ?? context.Request.Headers[WorkspaceHeaders.TenantId].ToString()),
            _ => credential ?? address,
        };

        using var lease = _limiter.AttemptAcquire(($"{endpointClass}|{limit}|{partition}", limit));
        if (!lease.IsAcquired)
        {
            var retry = lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : _window;
            await RefuseAsync(context, retry, "Wait for the time Retry-After gives.", context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    /// <summary>Whether the limits apply to an address.</summary>
    public static bool IsLimited(PathString path) => LimitedPrefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Answers 429 with <c>Retry-After</c> and the code of a refused request.</summary>
    public static Task RefuseAsync(HttpContext context, TimeSpan retry, string detail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests", detail: detail, extensions: new Dictionary<string, object?> { ["code"] = Code }).ExecuteAsync(context);
    }

    /// <summary>The class of the request's route: declared on it, else by its path.</summary>
    public static EndpointClass ClassOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetEndpoint()?.Metadata.GetMetadata<EndpointClassMetadata>() is { } declared)
        {
            return declared.Class;
        }

        var path = context.Request.Path;
        return path.StartsWithSegments("/rag/v1/auth", StringComparison.OrdinalIgnoreCase) ? EndpointClass.Authentication
            : path.StartsWithSegments("/rag/v1/public", StringComparison.OrdinalIgnoreCase) ? EndpointClass.PublicEmbed
            : path.StartsWithSegments("/rag/v1/hooks", StringComparison.OrdinalIgnoreCase) ? EndpointClass.Webhook
            : path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase) ? EndpointClass.Inference
            : EndpointClass.Management;
    }

    /// <inheritdoc />
    public void Dispose() => _limiter.Dispose();

    private static SettingKey<int> Key(EndpointClass endpointClass) => endpointClass switch
    {
        EndpointClass.Authentication => ApiSettings.AuthenticationPerMinute,
        EndpointClass.PublicEmbed => ApiSettings.PublicEmbedPerMinute,
        EndpointClass.Webhook => ApiSettings.WebhookPerMinute,
        EndpointClass.Inference => ApiSettings.InferencePerMinute,
        _ => ApiSettings.ManagementPerMinute,
    };

    private static int Default(EndpointClass endpointClass) => Key(endpointClass).Default;
}

/// <summary>
/// How many inference requests and uploads one workspace may have in flight at once (design document 07, section 6;
/// WP-9.10): inference 20 and uploads 8 by default, runtime settings both. A stream holds its place until it ends. A
/// request over the limit is answered 429 at once, not queued. It runs after the workspace is resolved.
/// </summary>
public sealed class WorkspaceConcurrencyMiddleware : IMiddleware, IDisposable
{
    private readonly PartitionedRateLimiter<(string Key, int Limit)> _limiter = PartitionedRateLimiter.Create<(string Key, int Limit), string>(
        resource => RateLimitPartition.GetConcurrencyLimiter(resource.Key, _ => new ConcurrencyLimiterOptions { PermitLimit = resource.Limit, QueueLimit = 0 }));

    /// <summary>Admits the request, or answers 429.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var key = KindOf(context) switch
        {
            ConcurrencyClass.Inference => ApiSettings.InferenceConcurrencyPerWorkspace,
            ConcurrencyClass.Upload => ApiSettings.UploadConcurrencyPerWorkspace,
            _ => null,
        };
        if (key is null || context.RequestServices.GetService<IKnowledgeContext>()?.Current is not { } workspace)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var settings = context.RequestServices.GetService<ISettings>();
        var limit = settings is null ? key.Default : await settings.GetAsync(key, null, context.RequestAborted).ConfigureAwait(false);
        using var lease = _limiter.AttemptAcquire(($"{key.Name}|{limit}|{workspace}", limit));
        if (!lease.IsAcquired)
        {
            await RateLimitingMiddleware.RefuseAsync(context, TimeSpan.FromSeconds(1), $"The workspace has {limit} such requests in flight; try again when one has ended.", context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// What a request counts against: inference for an inference route (on the compatible surfaces only their posts,
    /// whose gets are listings and the MCP server's notification stream), an upload for a route with a streamed body,
    /// and nothing for the rest.
    /// </summary>
    public static ConcurrencyClass? KindOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var metadata = context.GetEndpoint()?.Metadata;
        if (metadata?.GetMetadata<EndpointClassMetadata>() is { Class: EndpointClass.Inference })
        {
            return ConcurrencyClass.Inference;
        }

        var path = context.Request.Path;
        if (path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase) && HttpMethods.IsPost(context.Request.Method))
        {
            return ConcurrencyClass.Inference;
        }

        return metadata?.GetMetadata<StreamedBodyMetadata>() is not null ? ConcurrencyClass.Upload : null;
    }

    /// <inheritdoc />
    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// The body size limits of the API by route class (design document 07, section 5): a body larger than its class
/// allows is refused with 413 before it is read.
/// </summary>
public sealed class RequestLimitsMiddleware : IMiddleware
{
    /// <summary>The code of a refused body.</summary>
    public const string Code = ApiErrorCodes.RequestTooLarge;

    /// <summary>Refuses a body over the limit, and sets the limit for the rest.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (ApiSurfaces.Includes(context.Request.Path))
        {
            var streamed = context.GetEndpoint()?.Metadata.GetMetadata<StreamedBodyMetadata>();
            var limit = streamed is not null
                ? streamed.Limit(context.RequestServices)
                : RateLimitingMiddleware.ClassOf(context) == EndpointClass.Authentication
                ? ApiSettings.AuthenticationBodyLimit
                : context.RequestServices.GetService<ISettings>() is { } settings
                    ? await settings.GetAsync(ApiSettings.ManagementBodyLimit, null, context.RequestAborted).ConfigureAwait(false)
                    : ApiSettings.ManagementBodyLimit.Default;
            if (context.Request.ContentLength > limit)
            {
                await Error.PayloadTooLarge(Code, $"The request body is larger than the {limit} bytes this route accepts.").ToProblem().ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            {
                feature.MaxRequestBodySize = limit;
            }
        }

        await next(context).ConfigureAwait(false);
    }
}

/// <summary>The stable error codes of the product, for the API description and its tests.</summary>
public static class ErrorCodeCatalog
{
    /// <summary>The stable error codes of the application that runs: <see cref="Of"/> its entry assembly.</summary>
    public static IReadOnlyList<string> All() => Of(Assembly.GetEntryAssembly() ?? typeof(ErrorCodeCatalog).Assembly);

    /// <summary>
    /// Every stable error code of a host: the string constants of the public classes named <c>…Codes</c> in the host's
    /// product assemblies, which are the host, the product assemblies it references, directly or not, and the plugins
    /// compiled into it (<see cref="Plugins.PluginCatalog.HostMetadataKey"/>), with theirs. The list does not depend on which
    /// assemblies happen to be loaded when it is read (D-R1-31): the assemblies are found from the host and loaded.
    /// </summary>
    public static IReadOnlyList<string> Of(Assembly host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([host]);
        while (pending.TryDequeue(out var assembly))
        {
            if (!found.TryAdd(assembly.GetName().Name ?? string.Empty, assembly))
            {
                continue;
            }

            var named = assembly.GetReferencedAssemblies().Concat(assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Where(metadata => metadata.Key == Plugins.PluginCatalog.HostMetadataKey && !string.IsNullOrWhiteSpace(metadata.Value))
                .Select(metadata => new AssemblyName(metadata.Value!)));
            foreach (var name in named.Where(name => IsProduct(name.Name) && !found.ContainsKey(name.Name!)))
            {
                if (TryLoad(name) is { } referenced)
                {
                    pending.Enqueue(referenced);
                }
            }
        }

        return [.. found.Values
            .Where(assembly => IsProduct(assembly.GetName().Name) && !assembly.GetName().Name!.EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(Loadable)
            .Where(type => type.IsAbstract && type.IsSealed && type.IsPublic && type.Name.EndsWith("Codes", StringComparison.Ordinal))
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral && field.FieldType == typeof(string)))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => code.Contains('.', StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    private static bool IsProduct(string? name) => name?.StartsWith("PrismRag.", StringComparison.Ordinal) == true;

    // An assembly the host names but the application does not ship cannot hold a code it answers with.
    private static Assembly? TryLoad(AssemblyName name)
    {
        try
        {
            return Assembly.Load(name);
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException)
        {
            return null;
        }
    }

    private static IEnumerable<Type> Loadable(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}

/// <summary>Registers and uses the API conventions.</summary>
public static class ApiConventionExtensions
{
    /// <summary>
    /// Registers the conventions: the settings they read, the idempotency store when the host has a database, and the
    /// filters. Called by the API host.
    /// </summary>
    public static IServiceCollection AddPrismRagApiConventions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSetting(ApiSettings.AuthenticationPerMinute);
        services.AddSetting(ApiSettings.ManagementPerMinute);
        services.AddSetting(ApiSettings.PublicEmbedPerMinute);
        services.AddSetting(ApiSettings.WebhookPerMinute);
        services.AddSetting(ApiSettings.ManagementBodyLimit);
        services.AddSetting(ApiSettings.InferencePerMinute);
        services.AddSetting(ApiSettings.InferenceConcurrencyPerWorkspace);
        services.AddSetting(ApiSettings.UploadConcurrencyPerWorkspace);
        services.TryAddSingleton<IdempotencyEndpointFilter>();
        services.TryAddSingleton<RateLimitingMiddleware>();
        services.TryAddSingleton<RequestLimitsMiddleware>();
        services.TryAddSingleton<WorkspaceConcurrencyMiddleware>();
        services.TryAddSingleton<IfMatchEndpointFilter>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(PersistenceOptions)))
        {
            services.TryAddSingleton<IIdempotencyStore, PostgresIdempotencyStore>();
        }

        return services;
    }

    /// <summary>Registers a runtime setting of a module, once: the settings service and the administration endpoints know it from then on.</summary>
    public static IServiceCollection AddSetting(this IServiceCollection services, ISettingKey key)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(key);
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(ISettingKey) && ReferenceEquals(descriptor.ImplementationInstance, key)))
        {
            services.AddSingleton(key);
        }

        return services;
    }

    /// <summary>The rate limits and body size limits, after authentication so that the credential partitions them.</summary>
    public static IApplicationBuilder UsePrismRagRequestLimits(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<RateLimitingMiddleware>().UseMiddleware<RequestLimitsMiddleware>();
    }

    /// <summary>The concurrency limits per workspace, after the workspace is resolved.</summary>
    public static IApplicationBuilder UsePrismRagWorkspaceConcurrency(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<WorkspaceConcurrencyMiddleware>();
    }

    /// <summary>The route takes <c>Idempotency-Key</c>.</summary>
    public static TBuilder WithIdempotency<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, IdempotencyEndpointFilter>();

    /// <summary>The route belongs to a class of rate limits and body sizes other than the management API's.</summary>
    public static TBuilder InClass<TBuilder>(this TBuilder builder, EndpointClass endpointClass)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new EndpointClassMetadata(endpointClass));
}

/// <summary>
/// The paths of the API's surfaces, which the request limits, the rate limits, the no-store header and the database's
/// readiness apply to: the REST API under <c>/rag</c> (C6.6), its older root <c>/api</c>, and MCP.
/// </summary>
public static class ApiSurfaces
{
    /// <summary>The prefixes, each a whole path segment.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["/rag", "/api", "/mcp"];

    /// <summary>Whether a path is on one of the surfaces.</summary>
    public static bool Includes(PathString path) => Prefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
