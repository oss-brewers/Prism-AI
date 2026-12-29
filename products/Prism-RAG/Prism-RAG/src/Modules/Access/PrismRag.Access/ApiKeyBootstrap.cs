using Npgsql;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access;

/// <summary>
/// Makes the first API key of a deployment's tenant against the database (L09, section 2; <c>prism-rag admin bootstrap</c>):
/// a key that administers the tenant and works in it (every scope, so <c>rag.admin.manage</c> and the knowledge permissions; the role <c>owner</c>), made by the subject
/// <see cref="Subject"/>, with which every other key and grant can then be made over the API. It refuses a tenant that has a
/// usable key already, so that it is not a way around the API to more keys.
/// </summary>
internal static class ApiKeyBootstrap
{
    /// <summary>The subject the first key is made by, and acts with.</summary>
    public const string Subject = "bootstrap";

    /// <summary>Makes the first key of a tenant.</summary>
    /// <param name="connectionString">The database, with a role that may write <c>api_keys</c> (the migrator's).</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="name">The key's name.</param>
    /// <param name="clock">Where the time comes from.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The key, or the reason none was made.</returns>
    public static async Task<Result<BootstrappedKey>> CreateAsync(string connectionString, TenantId tenant, string name, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(clock);
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ApiKey.MaximumNameLength)
        {
            return new ValidationError("name", $"Enter a name of 1 to {ApiKey.MaximumNameLength} characters.");
        }

        var now = clock.GetUtcNow();
        await using var source = NpgsqlDataSource.Create(connectionString);
        await using var connection = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var existing = new NpgsqlCommand("SELECT count(*) FROM api_keys WHERE tenant_id = @tenant AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > @now)", connection, transaction))
        {
            existing.Parameters.AddWithValue("tenant", tenant.Value);
            existing.Parameters.AddWithValue("now", now);
            if ((long)(await existing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L) > 0)
            {
                return Error.Conflict("access.bootstrap_done", $"The tenant {tenant} has a key already: make more over the API, with that key or a token.");
            }
        }

        var secret = ApiKeySecret.New();
        var id = new IdFactory(clock).NewGuid();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO api_keys (id, tenant_id, created_by, name, prefix, key_hash, scopes, resource_scope, role, expires_at, last_used_at, revoked_at, created_at)
            VALUES (@id, @tenant, @createdBy, @name, @prefix, @hash, @scopes, NULL, @role, NULL, NULL, NULL, @now)
            """,
            connection,
            transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("tenant", tenant.Value);
            insert.Parameters.AddWithValue("createdBy", Subject);
            insert.Parameters.AddWithValue("name", name);
            insert.Parameters.AddWithValue("prefix", secret.Prefix);
            insert.Parameters.AddWithValue("hash", secret.Hash);
            // Every scope: the first key both administers the tenant and works in it (journey J1 goes from it to an answer).
            insert.Parameters.AddWithValue("scopes", Scopes.All.ToArray());
            insert.Parameters.AddWithValue("role", WorkspaceRole.Owner.ToWireName());
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new BootstrappedKey(id, tenant.Value, secret.Prefix, secret.Value);
    }
}
