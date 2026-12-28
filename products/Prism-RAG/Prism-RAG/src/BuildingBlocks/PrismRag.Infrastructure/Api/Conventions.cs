using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>The stable codes of the errors the API conventions answer with.</summary>
public static class ApiErrorCodes
{
    /// <summary>A change without the <c>If-Match</c> it needs (428).</summary>
    public const string PreconditionRequired = "precondition.required";

    /// <summary>A change whose <c>If-Match</c> no longer matches (412).</summary>
    public const string PreconditionFailed = "precondition.failed";

    /// <summary>An <c>Idempotency-Key</c> used for another request (422).</summary>
    public const string IdempotencyKeyReused = "idempotency.key_reused";

    /// <summary>An <c>Idempotency-Key</c> whose first request is still running (409).</summary>
    public const string IdempotencyInProgress = "idempotency.in_progress";

    /// <summary>An <c>Idempotency-Key</c> longer than 200 characters (400).</summary>
    public const string IdempotencyKeyInvalid = "idempotency.key_invalid";

    /// <summary>Too many requests (429).</summary>
    public const string RateLimitExceeded = "rate_limit.exceeded";

    /// <summary>A request body over the route's limit (413).</summary>
    public const string RequestTooLarge = "request.too_large";

    /// <summary>A request that cannot be read as the route's request: a property it does not have, or a value of the wrong type (400).</summary>
    public const string RequestInvalid = "request.invalid";
}

/// <summary>
/// Runs the FluentValidation validator of the request body before the handler (design document 07, section 1.2,
/// step 10): a body that fails answers 400 with its failures by field.
/// </summary>
/// <typeparam name="T">The body's type.</typeparam>
public sealed class ValidationEndpointFilter<T> : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (context.Arguments.OfType<T>().FirstOrDefault() is { } body && context.HttpContext.RequestServices.GetService<IValidator<T>>() is { } validator)
        {
            var outcome = await validator.ValidateAsync(body, context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (!outcome.IsValid)
            {
                var failures = outcome.Errors
                    .Select(failure => new KeyValuePair<string, string>(JsonNamingPolicy.CamelCase.ConvertName(failure.PropertyName), failure.ErrorMessage))
                    .ToList();
                return new ValidationError(failures).ToProblem();
            }
        }

        return await next(context).ConfigureAwait(false);
    }
}

/// <summary>Entity tags from a row's concurrency token, and the <c>If-Match</c> a change of a configuration resource must carry.</summary>
public static class EntityTags
{
    /// <summary>The code of a change that carries no <c>If-Match</c> where one is required (428).</summary>
    public const string PreconditionRequired = ApiErrorCodes.PreconditionRequired;

    /// <summary>The code of a change whose <c>If-Match</c> no longer matches (412).</summary>
    public const string Stale = ApiErrorCodes.PreconditionFailed;

    /// <summary>The entity tag of a concurrency token (PostgreSQL's <c>xmin</c>), strong and quoted.</summary>
    public static string Of(uint concurrencyToken) => "\"" + concurrencyToken.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>Puts the tag on the response.</summary>
    public static void Set(HttpResponse response, uint concurrencyToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.ETag = Of(concurrencyToken);
    }

    /// <summary>The concurrency token the request's <c>If-Match</c> names, if it names one.</summary>
    public static uint? IfMatch(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var header = request.Headers.IfMatch.ToString().Trim();
        return header.Length > 2 && header[0] == '"' && header[^1] == '"' && uint.TryParse(header.AsSpan(1, header.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var token)
            ? token
            : null;
    }

    /// <summary>Success when the request's <c>If-Match</c> names the current token, otherwise the 412 error.</summary>
    public static Result Check(HttpRequest request, uint current) =>
        IfMatch(request) == current ? Result.Success() : Error.PreconditionFailed(Stale, "The resource changed since you read it. Read it again and repeat the change.");
}

/// <summary>Refuses a change without an <c>If-Match</c> of the entity tag form (428), so that no change overwrites one it did not see.</summary>
public sealed class IfMatchEndpointFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        return EntityTags.IfMatch(context.HttpContext.Request) is null
            ? Results.Problem(statusCode: StatusCodes.Status428PreconditionRequired, title: "If-Match is required", detail: "Send the entity tag of the resource you read in If-Match.", extensions: new Dictionary<string, object?> { ["code"] = EntityTags.PreconditionRequired })
            : await next(context).ConfigureAwait(false);
    }
}

/// <summary>One sort key of a list: a field, ascending or descending.</summary>
/// <param name="Field">The field.</param>
/// <param name="Descending">Whether the order is descending (<c>-field</c>).</param>
public sealed record SortField(string Field, bool Descending);

/// <summary>
/// The paging of a list (FR-API-003): <c>limit</c> (1 to 200, 50 by default), <c>cursor</c>, <c>sort</c> (comma-separated
/// fields, <c>-</c> for descending), <c>filter[field]=value</c> and <c>includeTotal</c>. A malformed value answers 400.
/// </summary>
/// <param name="Limit">How many items a page holds.</param>
/// <param name="Cursor">The opaque cursor of the page after the last, if any.</param>
/// <param name="Sort">The sort keys.</param>
/// <param name="Filters">The filters by field.</param>
/// <param name="IncludeTotal">Whether the total count is wanted.</param>
public sealed record PageRequest(int Limit, string? Cursor, IReadOnlyList<SortField> Sort, IReadOnlyDictionary<string, string> Filters, bool IncludeTotal)
{
    /// <summary>The largest page.</summary>
    public const int MaximumLimit = 200;

    /// <summary>The page when none is asked for.</summary>
    public const int DefaultLimit = 50;

    /// <summary>Reads the paging of a request; minimal APIs call it to bind a parameter of this type, and answer 400 when it reads nothing.</summary>
    public static ValueTask<PageRequest?> BindAsync(HttpContext context, ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(context);
        var query = context.Request.Query;
        var limit = DefaultLimit;
        if (query.TryGetValue("limit", out var limitText) && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1))
        {
            return ValueTask.FromResult<PageRequest?>(null);
        }

        var cursor = query.TryGetValue("cursor", out var cursorText) ? cursorText.ToString() : null;
        if (cursor is { Length: > 0 } && Cursors.Decode(cursor) is null)
        {
            return ValueTask.FromResult<PageRequest?>(null);
        }

        var sort = query.TryGetValue("sort", out var sortText)
            ? sortText.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(field => field.StartsWith('-', StringComparison.Ordinal) ? new SortField(field[1..], true) : new SortField(field, false)).ToList()
            : [];
        var filters = query.Where(pair => pair.Key.StartsWith("filter[", StringComparison.Ordinal) && pair.Key.EndsWith(']', StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key["filter[".Length..^1], pair => pair.Value.ToString(), StringComparer.Ordinal);
        var includeTotal = query.TryGetValue("includeTotal", out var totalText) && bool.TryParse(totalText, out var total) && total;
        return ValueTask.FromResult<PageRequest?>(new PageRequest(Math.Min(limit, MaximumLimit), cursor is { Length: > 0 } ? cursor : null, sort, filters, includeTotal));
    }
}

/// <summary>A page of a list, with the cursor of the next page when there is one.</summary>
/// <typeparam name="T">The items' type.</typeparam>
/// <param name="Items">The items.</param>
/// <param name="NextCursor">The cursor of the next page; null on the last.</param>
/// <param name="Total">The number of items of the whole list, when it was asked for.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor, long? Total);

/// <summary>Opaque cursors: the last key of a page, which the next page starts after.</summary>
public static class Cursors
{
    /// <summary>The cursor of a key.</summary>
    public static string Encode(string key) => Convert.ToBase64String(Encoding.UTF8.GetBytes("k:" + key)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The key of a cursor, or null when it is not one of ours.</summary>
    public static string? Decode(string cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=')));
            return text.StartsWith("k:", StringComparison.Ordinal) ? text[2..] : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// A page of items ordered by a unique, time-ordered key (a version-7 id): the items after the cursor's key, one
    /// more read than the page holds to know whether another page follows. Items inserted while a client pages appear
    /// after the ones it has seen, never twice and never instead of one.
    /// </summary>
    public static async Task<Page<T>> PageAsync<T>(IQueryable<T> source, System.Linq.Expressions.Expression<Func<T, Guid>> key, PageRequest page, Func<IQueryable<T>, CancellationToken, Task<List<T>>> materialise, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(materialise);
        var query = source;
        if (page.Cursor is { } cursor && Guid.TryParse(Decode(cursor), out var after))
        {
            var parameter = key.Parameters[0];
            var greater = System.Linq.Expressions.Expression.GreaterThan(
                System.Linq.Expressions.Expression.Call(key.Body, typeof(Guid).GetMethod(nameof(Guid.CompareTo), [typeof(Guid)])!, System.Linq.Expressions.Expression.Constant(after)),
                System.Linq.Expressions.Expression.Constant(0));
            query = query.Where(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(greater, parameter));
        }

        var items = await materialise(query.OrderBy(key).Take(page.Limit + 1), cancellationToken).ConfigureAwait(false);
        var compiled = key.Compile();
        var next = items.Count > page.Limit ? Encode(compiled(items[page.Limit - 1]).ToString()) : null;
        long? total = page.IncludeTotal ? (await materialise(source, cancellationToken).ConfigureAwait(false)).Count : null;
        return new Page<T>(items.Take(page.Limit).ToList(), next, total);
    }
}

/// <summary>One event of a server-sent event stream.</summary>
/// <param name="Id">Its id, which a client sends back in <c>Last-Event-ID</c> to resume after it.</param>
/// <param name="Event">Its name.</param>
/// <param name="Data">Its data, as JSON.</param>
public sealed record ServerSentEvent(string Id, string Event, string Data);

/// <summary>
/// Streams server-sent events (FR-API-005): <c>text/event-stream</c>, a comment as heartbeat whenever the stream is
/// quiet for the interval given, and the <c>Last-Event-ID</c> a reconnecting client sent, for the source to resume after.
/// </summary>
public static class EventStreams
{
    /// <summary>The heartbeat interval when none is given.</summary>
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(15);

    /// <summary>The id of the last event a reconnecting client saw, if it sent one.</summary>
    public static string? LastEventId(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var header = request.Headers["Last-Event-ID"].ToString();
        return header.Length > 0 ? header : null;
    }

    /// <summary>Writes the events as they come, with heartbeats between them, until the source ends or the client leaves.</summary>
    public static async Task WriteAsync(HttpContext context, IAsyncEnumerable<ServerSentEvent> events, TimeSpan? heartbeat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(events);
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
        var enumerator = events.GetAsyncEnumerator(cancellationToken);
        await using (enumerator.ConfigureAwait(false))
        {
            var pending = enumerator.MoveNextAsync().AsTask();
            while (true)
            {
                var beat = Task.Delay(heartbeat ?? DefaultHeartbeat, cancellationToken);
                if (await Task.WhenAny(pending, beat).ConfigureAwait(false) == beat)
                {
                    await response.WriteAsync(": heartbeat\n\n", cancellationToken).ConfigureAwait(false);
                    await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!await pending.ConfigureAwait(false))
                {
                    return;
                }

                var item = enumerator.Current;
                var data = string.Join('\n', item.Data.Split('\n').Select(line => "data: " + line));
                await response.WriteAsync($"id: {item.Id}\nevent: {item.Event}\n{data}\n\n", cancellationToken).ConfigureAwait(false);
                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                pending = enumerator.MoveNextAsync().AsTask();
            }
        }
    }
}

/// <summary>
/// A second body a route answers with for the same status under another content type, such as JSON beside a stream of
/// server-sent events; the API description lists both.
/// </summary>
/// <param name="Status">The status.</param>
/// <param name="ContentType">The content type of this body.</param>
/// <param name="Type">The type of this body.</param>
public sealed record AlternateResponseMetadata(int Status, string ContentType, Type Type);

/// <summary>Declares the conventions of a route.</summary>
public static class ConventionExtensions
{
    /// <summary>The route also answers <typeparamref name="T"/> as <paramref name="contentType"/> for <paramref name="status"/>.</summary>
    public static TBuilder ProducesAlternate<TBuilder, T>(this TBuilder builder, int status, string contentType)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AlternateResponseMetadata(status, contentType, typeof(T)));

    /// <summary>The body of type <typeparamref name="T"/> is validated by its registered validator before the handler.</summary>
    public static TBuilder WithValidation<TBuilder, T>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, ValidationEndpointFilter<T>>();

    /// <summary>A change of the route must carry <c>If-Match</c>.</summary>
    public static TBuilder RequireIfMatch<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter<TBuilder, IfMatchEndpointFilter>();
}
