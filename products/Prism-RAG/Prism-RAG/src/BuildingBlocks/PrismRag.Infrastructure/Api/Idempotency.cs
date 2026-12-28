using PrismRag.Abstractions.Access;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Api;

/// <summary>A request made with an <c>Idempotency-Key</c>, and the answer it got, kept for a day (table <c>idempotency_records</c>).</summary>
public sealed class IdempotencyRecord
{
    /// <summary>Creates a record of a request that has begun.</summary>
    public IdempotencyRecord(string principal, string key, string requestHash, DateTimeOffset createdAt)
    {
        Principal = principal;
        Key = key;
        RequestHash = requestHash;
        CreatedAt = createdAt;
    }

    /// <summary>Who made it: the user, the key, or the client's address.</summary>
    public string Principal { get; private set; }

    /// <summary>The key the client chose.</summary>
    public string Key { get; private set; }

    /// <summary>The SHA-256 of the method, the path and the request's arguments, as hex.</summary>
    public string RequestHash { get; private set; }

    /// <summary>The answer's status, once it has one.</summary>
    public int? Status { get; private set; }

    /// <summary>The answer's body, as JSON, when it had one.</summary>
    public string? Body { get; private set; }

    /// <summary>The answer's <c>Location</c>, when it had one.</summary>
    public string? Location { get; private set; }

    /// <summary>When the request began.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Records the answer.</summary>
    public void Complete(int status, string? body, string? location)
    {
        Status = status;
        Body = body;
        Location = location;
    }
}

/// <summary>Maps <c>idempotency_records</c> on the infrastructure context.</summary>
internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_records");
        builder.HasKey(record => new { record.Principal, record.Key });
        builder.Property(record => record.Principal).HasMaxLength(200);
        builder.Property(record => record.Key).HasMaxLength(200);
        builder.Property(record => record.RequestHash).HasMaxLength(64);
        builder.Property(record => record.Body).HasColumnType("jsonb");
        builder.Property(record => record.Location).HasMaxLength(2000);
        builder.HasIndex(record => record.CreatedAt);
    }
}

/// <summary>What a claim of an idempotency key found.</summary>
public enum IdempotencyClaimKind
{
    /// <summary>The key is new: the request runs.</summary>
    New,

    /// <summary>The same request was answered already: the answer is replayed.</summary>
    Replay,

    /// <summary>The key was used for another request: 422.</summary>
    Mismatch,

    /// <summary>The same request is running now: 409.</summary>
    InProgress,
}

/// <summary>The outcome of claiming a key, with the stored answer for a replay.</summary>
/// <param name="Kind">What was found.</param>
/// <param name="Record">The record, for a replay.</param>
public sealed record IdempotencyClaim(IdempotencyClaimKind Kind, IdempotencyRecord? Record = null);

/// <summary>Keeps the requests made with an <c>Idempotency-Key</c> and their answers, for a day.</summary>
public interface IIdempotencyStore
{
    /// <summary>Claims the key for the request, or finds what it was used for.</summary>
    Task<IdempotencyClaim> ClaimAsync(string principal, string key, string requestHash, CancellationToken cancellationToken);

    /// <summary>Records the answer of a request that ran.</summary>
    Task CompleteAsync(string principal, string key, int status, string? body, string? location, CancellationToken cancellationToken);

    /// <summary>Gives the key back after a request that failed, so that it can be tried again.</summary>
    Task ReleaseAsync(string principal, string key, CancellationToken cancellationToken);
}

/// <summary>The store on the infrastructure context. The primary key makes two requests with one key claim it once.</summary>
/// <param name="scopes">Where the context of each operation comes from.</param>
/// <param name="timeProvider">The time.</param>
public sealed class PostgresIdempotencyStore(IServiceScopeFactory scopes, TimeProvider timeProvider) : IIdempotencyStore
{
    /// <summary>How long a key is kept.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <inheritdoc />
    public async Task<IdempotencyClaim> ClaimAsync(string principal, string key, string requestHash, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InfrastructureDbContext>();
        var records = context.Set<IdempotencyRecord>();
        await records.Where(record => record.Principal == principal && record.Key == key && record.CreatedAt < now - Retention).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        records.Add(new IdempotencyRecord(principal, key, requestHash, now));
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new IdempotencyClaim(IdempotencyClaimKind.New);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.ChangeTracker.Clear();
        }

        var existing = await records.AsNoTracking().SingleAsync(record => record.Principal == principal && record.Key == key, cancellationToken).ConfigureAwait(false);
        return existing.RequestHash != requestHash
            ? new IdempotencyClaim(IdempotencyClaimKind.Mismatch)
            : existing.Status is null ? new IdempotencyClaim(IdempotencyClaimKind.InProgress) : new IdempotencyClaim(IdempotencyClaimKind.Replay, existing);
    }

    /// <inheritdoc />
    public async Task CompleteAsync(string principal, string key, int status, string? body, string? location, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InfrastructureDbContext>();
        var record = await context.Set<IdempotencyRecord>().SingleAsync(candidate => candidate.Principal == principal && candidate.Key == key, cancellationToken).ConfigureAwait(false);
        record.Complete(status, body, location);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string principal, string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InfrastructureDbContext>().Set<IdempotencyRecord>()
            .Where(record => record.Principal == principal && record.Key == key).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>Idempotency-Key</c> on a POST (FR-API-004): the first request with a key runs and its answer is kept; a repeat
/// with the same request gets the same answer without running again; a repeat with another request is refused (422);
/// one that arrives while the first runs is refused (409). A request that fails gives its key back. Without the
/// header, or without a store, the request runs as usual.
/// </summary>
public sealed class IdempotencyEndpointFilter : IEndpointFilter
{
    /// <summary>The header.</summary>
    public const string Header = "Idempotency-Key";

    /// <summary>The code of a key used for another request.</summary>
    public const string MismatchCode = ApiErrorCodes.IdempotencyKeyReused;

    /// <summary>The code of a key whose first request is still running.</summary>
    public const string InProgressCode = ApiErrorCodes.IdempotencyInProgress;

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var key = http.Request.Headers[Header].ToString();
        if (key.Length == 0 || http.RequestServices.GetService<IIdempotencyStore>() is not { } store)
        {
            return await next(context).ConfigureAwait(false);
        }

        if (key.Length > 200)
        {
            return Error.Validation(ApiErrorCodes.IdempotencyKeyInvalid, "The Idempotency-Key is at most 200 characters.").ToProblem();
        }

        var principal = http.User.FindFirstValue(PrismRagClaimTypes.CredentialId) ?? http.User.FindFirstValue(PrismRagClaimTypes.Subject) ?? "address:" + http.Connection.RemoteIpAddress;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{http.Request.Method} {http.Request.Path}\n{JsonSerializer.Serialize(context.Arguments.Where(argument => argument is not (HttpContext or CancellationToken) && argument?.GetType().Namespace?.StartsWith("PrismRag", StringComparison.Ordinal) == true), JsonSerializerOptions.Web)}")));
        var claim = await store.ClaimAsync(principal, key, hash, http.RequestAborted).ConfigureAwait(false);
        switch (claim.Kind)
        {
            case IdempotencyClaimKind.Mismatch:
                return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "The Idempotency-Key was used for another request", detail: "Use a new key for a new request.", extensions: new Dictionary<string, object?> { ["code"] = MismatchCode });
            case IdempotencyClaimKind.InProgress:
                return Error.Conflict(InProgressCode, "The request with this key is still running. Try again shortly.").ToProblem();
            case IdempotencyClaimKind.Replay:
                return new StoredAnswer(claim.Record!);
        }

        object? answer;
        try
        {
            answer = await next(context).ConfigureAwait(false);
        }
        catch
        {
            await store.ReleaseAsync(principal, key, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var status = answer is IStatusCodeHttpResult { StatusCode: { } code } ? code : StatusCodes.Status200OK;
        if (status is >= 200 and < 300)
        {
            var body = answer is IValueHttpResult { Value: { } value } ? JsonSerializer.Serialize(value, value.GetType(), JsonSerializerOptions.Web) : null;
            var location = answer?.GetType().GetProperty("Location")?.GetValue(answer) as string;
            await store.CompleteAsync(principal, key, status, body, location, CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await store.ReleaseAsync(principal, key, CancellationToken.None).ConfigureAwait(false);
        }

        return answer;
    }

    /// <summary>The answer kept from the first request, written as it was.</summary>
    private sealed class StoredAnswer(IdempotencyRecord record) : IResult, IStatusCodeHttpResult
    {
        public int? StatusCode => record.Status;

        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = record.Status ?? StatusCodes.Status200OK;
            httpContext.Response.Headers["Idempotent-Replayed"] = "true";
            if (record.Location is { } location)
            {
                httpContext.Response.Headers.Location = location;
            }

            if (record.Body is { } body)
            {
                httpContext.Response.ContentType = "application/json; charset=utf-8";
                await httpContext.Response.WriteAsync(body, httpContext.RequestAborted).ConfigureAwait(false);
            }
        }
    }
}
