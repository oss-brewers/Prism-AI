using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// A deprecated operation (NFR-COMP-001; WP-9.12): when it was deprecated, when it may be removed, and what replaces it.
/// The compatibility policy keeps a deprecated operation for at least <see cref="MinimumSupportMonths"/> months after its deprecation,
/// so a sunset any earlier is refused when the route is mapped. Each response of the operation carries the
/// <c>Deprecation</c> header (RFC 9745), the <c>Sunset</c> header (RFC 8594) and, when known, a <c>Link</c> to its
/// successor; the API description marks the operation <c>deprecated</c> with the same dates.
/// </summary>
public sealed record ApiDeprecation
{
    /// <summary>How long a deprecated operation stays, at least, in months.</summary>
    public const int MinimumSupportMonths = 12;

    /// <summary>The name of the header that says an operation is deprecated, and since when (RFC 9745).</summary>
    public const string DeprecationHeader = "Deprecation";

    /// <summary>The name of the header that says when an operation may be removed (RFC 8594).</summary>
    public const string SunsetHeader = "Sunset";

    /// <summary>Creates the deprecation of an operation.</summary>
    /// <param name="since">When the operation was deprecated: the release date of the version that deprecated it.</param>
    /// <param name="sunset">The earliest moment it may be removed; at least <see cref="MinimumSupportMonths"/> months after <paramref name="since"/>.</param>
    /// <param name="successor">The path of the operation that replaces it, such as <c>/api/v1/datasets/{datasetId}/documents</c>; null when none does.</param>
    /// <exception cref="ArgumentException">The sunset is earlier than the policy allows.</exception>
    public ApiDeprecation(DateTimeOffset since, DateTimeOffset sunset, string? successor = null)
    {
        if (sunset < since.AddMonths(MinimumSupportMonths))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"A deprecated operation is supported for at least {MinimumSupportMonths} months after its deprecation (NFR-COMP-001): deprecated on {since:yyyy-MM-dd}, it cannot be removed before {since.AddMonths(MinimumSupportMonths):yyyy-MM-dd}, not on {sunset:yyyy-MM-dd}."),
                nameof(sunset));
        }

        Since = since.ToUniversalTime();
        Sunset = sunset.ToUniversalTime();
        Successor = successor;
    }

    /// <summary>When the operation was deprecated, in UTC.</summary>
    public DateTimeOffset Since { get; }

    /// <summary>The earliest moment the operation may be removed, in UTC.</summary>
    public DateTimeOffset Sunset { get; }

    /// <summary>The path of the operation that replaces it; null when none does.</summary>
    public string? Successor { get; }

    /// <summary>The value of the <c>Deprecation</c> header: a structured-field date, <c>@</c> and the seconds since the epoch.</summary>
    public string DeprecationValue => string.Create(CultureInfo.InvariantCulture, $"@{Since.ToUnixTimeSeconds()}");

    /// <summary>The value of the <c>Sunset</c> header: an HTTP date.</summary>
    public string SunsetValue => Sunset.ToString("r", CultureInfo.InvariantCulture);

    /// <summary>The value of the <c>Link</c> header that names the successor; null when there is none.</summary>
    public string? LinkValue => Successor is null ? null : $"<{Successor}>; rel=\"successor-version\"";

    /// <summary>The sentence the API description adds to the operation's description.</summary>
    public string Notice => string.Create(
        CultureInfo.InvariantCulture,
        $"Deprecated on {Since:yyyy-MM-dd}; it may be removed after {Sunset:yyyy-MM-dd}.{(Successor is null ? string.Empty : $" Use {Successor} instead.")}");
}

/// <summary>Marks routes deprecated and answers them with the headers that say so.</summary>
public static class DeprecationExtensions
{
    /// <summary>The route is deprecated: its responses carry the deprecation headers, and the description marks it.</summary>
    public static TBuilder Deprecated<TBuilder>(this TBuilder builder, ApiDeprecation deprecation)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(deprecation);
        return builder.WithMetadata(deprecation);
    }

    /// <summary>
    /// Adds the deprecation headers to every response of a deprecated route, an error included: a caller learns of the
    /// deprecation from whatever answer it gets. The headers are added as the response starts, so that a handler that
    /// clears the response, such as the exception handler, does not lose them.
    /// </summary>
    public static IApplicationBuilder UseDeprecationHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(static (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<ApiDeprecation>() is { } deprecation)
            {
                context.Response.OnStarting(static state =>
                {
                    var (response, deprecated) = ((HttpResponse, ApiDeprecation))state;
                    response.Headers[ApiDeprecation.DeprecationHeader] = deprecated.DeprecationValue;
                    response.Headers[ApiDeprecation.SunsetHeader] = deprecated.SunsetValue;
                    if (deprecated.LinkValue is { } link)
                    {
                        response.Headers.Append("Link", link);
                    }

                    return Task.CompletedTask;
                }, (context.Response, deprecation));
            }

            return next(context);
        });
    }
}
