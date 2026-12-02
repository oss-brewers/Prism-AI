using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Platform.Contracts;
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

    /// <summary>The largest request body of the management API, in bytes.</summary>
    public static readonly SettingKey<long> ManagementBodyLimit = new("requests.management_body_bytes", 1024 * 1024, SettingScope.Platform, "The largest request body of the management API, in bytes.", value => value is >= 1024 and <= 100 * 1024 * 1024 ? null : "Choose from 1 KiB to 100 MiB.");

    /// <summary>The largest request body of the authentication routes, in bytes.</summary>
    public const long AuthenticationBodyLimit = 64 * 1024;

    private static string? PositiveLimit(int value) => value is >= 1 and <= 1_000_000 ? null : "Choose from 1 to 1,000,000.";
}

/// <summary>
/// The rate limits of the API (design document 07, section 6): a fixed window of a minute per route class and
/// partition (credential, client address, or embed token and address), with the limit read from the runtime
/// settings, so that a change takes effect at once. A refusal is 429 with <c>Retry-After</c>.
/// </summary>
public sealed class RateLimitingMiddleware : IMiddleware
{
    /// <summary>The code of a refused request.</summary>
    public const string Code = ApiErrorCodes.RateLimitExceeded;

    private static readonly TimeSpan _window = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, FixedWindowRateLimiter> _limiters = new(StringComparer.Ordinal);

    /// <summary>Admits the request, or answers 429.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var endpointClass = ClassOf(context);
        var settings = context.RequestServices.GetService<ISettings>();
        var limit = settings is null ? Default(endpointClass) : await settings.GetAsync(Key(endpointClass), null, context.RequestAborted).ConfigureAwait(false);
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var partition = endpointClass switch
        {
            EndpointClass.Authentication => address,
            EndpointClass.PublicEmbed => context.Request.Headers.Authorization.ToString().GetHashCode(StringComparison.Ordinal).ToString(CultureInfo.InvariantCulture) + "@" + address,
            EndpointClass.Webhook => context.Request.Path.Value + "@" + address,
            _ => context.User.FindFirstValue(PrismRagClaimTypes.CredentialId) ?? context.User.FindFirstValue(PrismRagClaimTypes.UserId) ?? address,
        };

        // The limit is part of the partition: when the setting changes, a new window with the new limit starts.
        var limiter = _limiters.GetOrAdd($"{endpointClass}|{limit}|{partition}", _ => new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = _window, QueueLimit = 0, AutoReplenishment = true }));
        if (_limiters.Count > 100_000)
        {
            _limiters.Clear();
        }

        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
        {
            var retry = lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : _window;
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many requests", detail: "Wait for the time Retry-After gives.", extensions: new Dictionary<string, object?> { ["code"] = Code }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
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
        return path.StartsWithSegments("/api/v1/auth", StringComparison.OrdinalIgnoreCase) ? EndpointClass.Authentication
            : path.StartsWithSegments("/api/v1/public", StringComparison.OrdinalIgnoreCase) ? EndpointClass.PublicEmbed
            : path.StartsWithSegments("/api/v1/hooks", StringComparison.OrdinalIgnoreCase) ? EndpointClass.Webhook
            : EndpointClass.Management;
    }

    private static SettingKey<int> Key(EndpointClass endpointClass) => endpointClass switch
    {
        EndpointClass.Authentication => ApiSettings.AuthenticationPerMinute,
        EndpointClass.PublicEmbed => ApiSettings.PublicEmbedPerMinute,
        EndpointClass.Webhook => ApiSettings.WebhookPerMinute,
        _ => ApiSettings.ManagementPerMinute,
    };

    private static int Default(EndpointClass endpointClass) => Key(endpointClass).Default;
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
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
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
    /// <summary>Every stable error code: the string constants of the product's public classes named <c>…Codes</c>.</summary>
    public static IReadOnlyList<string> All() =>
        [.. AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name?.StartsWith("PrismRag.", StringComparison.Ordinal) == true && !assembly.GetName().Name!.EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(Loadable)
            .Where(type => type.IsAbstract && type.IsSealed && type.IsPublic && type.Name.EndsWith("Codes", StringComparison.Ordinal))
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral && field.FieldType == typeof(string)))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => code.Contains('.', StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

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
        services.TryAddSingleton<IdempotencyEndpointFilter>();
        services.TryAddSingleton<RateLimitingMiddleware>();
        services.TryAddSingleton<RequestLimitsMiddleware>();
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

    /// <summary>The route takes <c>Idempotency-Key</c>.</summary>
    public static TBuilder WithIdempotency<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, IdempotencyEndpointFilter>();

    /// <summary>The route belongs to a class of rate limits and body sizes other than the management API's.</summary>
    public static TBuilder InClass<TBuilder>(this TBuilder builder, EndpointClass endpointClass)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new EndpointClassMetadata(endpointClass));
}
