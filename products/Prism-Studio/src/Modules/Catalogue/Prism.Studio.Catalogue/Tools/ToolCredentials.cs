using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Tools;

/// <summary>A tool credential as the API shows it: its name, kind and public fields, never its value.</summary>
/// <param name="Name">Its name, which a tool or a design names.</param>
/// <param name="Kind"><c>bearer</c>, <c>header</c>, <c>query</c>, <c>basic</c> or <c>oauth2</c>.</param>
/// <param name="PublicFields">The parts that are not secret: a user name, a token address.</param>
/// <param name="CreatedBy">Who set it.</param>
/// <param name="CreatedAt">When.</param>
public sealed record ToolCredentialView(string Name, string Kind, IReadOnlyDictionary<string, string> PublicFields, string CreatedBy, DateTimeOffset CreatedAt)
{
    /// <summary>When its value or fields last changed.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>The tools that read it when a design names none.</summary>
    public IReadOnlyList<string> UsedBy { get; init; } = [];
}

/// <summary>The body of <c>PUT /tool-credentials/{name}</c>.</summary>
public sealed record ToolCredentialBody
{
    /// <summary>The kind.</summary>
    public string? Kind { get; init; }

    /// <summary>The value, the first or a new one: written to the secret store and never read back. Absent to keep the value the secret of the same
    /// name already holds.</summary>
    public string? Value { get; init; }

    /// <summary>The parts that are not secret.</summary>
    public IReadOnlyDictionary<string, string>? PublicFields { get; init; }
}

/// <summary>The body of <c>POST /tool-credentials/{name}:test</c>.</summary>
public sealed record ToolCredentialTestBody
{
    /// <summary>The tool to try it with; the first enabled tool that reads it when absent.</summary>
    public string? Tool { get; init; }
}

/// <summary>A workspace's tool credentials (T8.2; L02, section 5): a name, a kind and public fields here, the value in the secret store under the
/// secret of the same name, written through <see cref="ISecretWriter"/> and read only at the moment of use. Tried through a tool's source.</summary>
public sealed partial class ToolCredentialService(StudioDataSource source, IEnumerable<ISecretWriter> writers, ToolService tools, IWorkspaceContext workspace,
    IStudioAuditor audit, TimeProvider time)
{
    /// <summary>The kinds of credential.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["bearer", "header", "query", "basic", "oauth2"];

    /// <summary>The longest value.</summary>
    public const int MaxValueLength = 8192;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,62}$")]
    private static partial Regex Name();

    /// <summary>The credentials, without their values.</summary>
    public async Task<Result<Page<ToolCredentialView>>> ListAsync(CancellationToken ct)
    {
        if (Builder() is { } refused)
        {
            return refused;
        }

        return new Page<ToolCredentialView>(await ReadAsync(null, ct));
    }

    /// <summary>Sets a credential: its kind and public fields, and its value when one is given.</summary>
    public async Task<Result<ToolCredentialView>> PutAsync(string name, ToolCredentialBody? body, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (!Name().IsMatch(name))
        {
            return Invalid("name", "A credential's name is lower-case letters, digits and hyphens, starting with a letter, at most 63 characters.");
        }

        if (body?.Kind is not { } kind || !Kinds.Contains(kind))
        {
            return Invalid("kind", $"A credential's kind is one of {string.Join(", ", Kinds)}.");
        }

        if (body.Value is { } value && (value.Length == 0 || value.Length > MaxValueLength))
        {
            return Invalid("value", $"A credential's value is 1 to {MaxValueLength} characters.");
        }

        var fields = body.PublicFields ?? new Dictionary<string, string>();
        if (fields.Count > 20 || fields.Any(f => f.Key.Length is 0 or > 100 || f.Value.Length > 1000))
        {
            return Invalid("publicFields", "At most 20 public fields, each a name of 1 to 100 characters and a value of at most 1,000.");
        }

        if (body.Value is { } secret && fields.Values.Any(v => v.Contains(secret, StringComparison.Ordinal)))
        {
            return Invalid("publicFields", "A public field holds the credential's value: keep it in the value only.");
        }

        var writer = writers.FirstOrDefault(w => w.CanWrite);
        if (body.Value is not null && writer is null)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "The host's secret provider cannot be written by Studio: the operator fills it, and the credential names it.");
        }

        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            if (body.Value is not null)
            {
                await using var upsertSecret = tx.Command("""
                    INSERT INTO prism_studio.secrets (workspace_id, name, description, kind, created_by, created_at, updated_at) VALUES (@w, @n, @d, 'token', @by, @now, @now)
                    ON CONFLICT (workspace_id, name) DO UPDATE SET version = secrets.version + 1, updated_at = EXCLUDED.updated_at
                    """);
                upsertSecret.Parameters.AddWithValue("w", principal.Workspace.Value);
                upsertSecret.Parameters.AddWithValue("n", name);
                upsertSecret.Parameters.AddWithValue("d", $"The value of the tool credential {name}.");
                upsertSecret.Parameters.AddWithValue("by", principal.Subject);
                upsertSecret.Parameters.AddWithValue("now", now);
                await upsertSecret.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using var exists = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.secrets WHERE workspace_id = @w AND name = @n)");
                exists.Parameters.AddWithValue("w", principal.Workspace.Value);
                exists.Parameters.AddWithValue("n", name);
                if (!(bool)(await exists.ExecuteScalarAsync(ct))!)
                {
                    return Invalid("value", $"A new credential has a value, unless a secret called '{name}' holds it already.");
                }
            }

            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.tool_credentials (workspace_id, name, kind, secret_name, public_fields, created_by, created_at, updated_at)
                VALUES (@w, @n, @k, @n, @fields, @by, @now, @now)
                ON CONFLICT (workspace_id, name) DO UPDATE SET kind = EXCLUDED.kind, public_fields = EXCLUDED.public_fields, updated_at = EXCLUDED.updated_at
                """);
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("n", name);
            upsert.Parameters.AddWithValue("k", kind);
            upsert.Parameters.Add(new NpgsqlParameter("fields", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(fields) });
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (body.Value is { } written)
        {
            await writer!.WriteAsync(principal.Workspace, name, written, ct);
        }

        await AuditAsync(body.Value is null ? "studio.catalogue.changed" : "studio.secret.set", name, ct);
        return (await ReadAsync(name, ct)).Single();
    }

    /// <summary>Deletes a credential and its value; refused while a tool reads it.</summary>
    public async Task<Result<bool>> DeleteAsync(string name, CancellationToken ct)
    {
        if (Administrator() is { } refused)
        {
            return refused;
        }

        if (await ReadAsync(name, ct) is not [var credential, ..])
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such credential.");
        }

        if (credential.UsedBy.Count > 0)
        {
            return StudioErrors.Create(StudioErrors.CatalogueInUse, $"Tools read the credential '{name}': {string.Join(", ", credential.UsedBy)}.") with
            {
                Details = new Dictionary<string, string> { ["credential"] = name, ["tools"] = string.Join(",", credential.UsedBy) },
            };
        }

        var ws = workspace.RequireWorkspace();
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using var delete = tx.Command("""
                DELETE FROM prism_studio.tool_credentials WHERE workspace_id = @w AND name = @n;
                DELETE FROM prism_studio.secrets WHERE workspace_id = @w AND name = @n;
                """);
            delete.Parameters.AddWithValue("w", ws.Value);
            delete.Parameters.AddWithValue("n", name);
            await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        foreach (var writer in writers.Where(w => w.CanWrite))
        {
            await writer.DeleteAsync(ws, name, ct);
        }

        await AuditAsync("studio.secret.deleted", name, ct);
        return true;
    }

    /// <summary>Tries a credential through a tool's source: the cheapest call the tool knows, with this credential.</summary>
    public async Task<Result<ToolTestView>> TestAsync(string name, ToolCredentialTestBody? body, CancellationToken ct)
    {
        if (Builder() is { } refused)
        {
            return refused;
        }

        if ((await ReadAsync(name, ct)).Count == 0)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such credential.");
        }

        return await tools.TestWithAsync(name, body?.Tool, ct);
    }

    private async Task<IReadOnlyList<ToolCredentialView>> ReadAsync(string? name, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT c.name, c.kind, c.public_fields, c.created_by, c.created_at, c.updated_at,
                   coalesce((SELECT array_agg(t.slug ORDER BY t.slug) FROM prism_studio.tools t WHERE t.workspace_id = c.workspace_id AND t.default_credential = c.name), '{}')
              FROM prism_studio.tool_credentials c
             WHERE c.workspace_id = prism_studio.current_workspace() AND (@name IS NULL OR c.name = @name)
             ORDER BY c.name
            """);
        read.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = (object?)name ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        var credentials = new List<ToolCredentialView>();
        while (await reader.ReadAsync(ct))
        {
            credentials.Add(new ToolCredentialView(reader.GetString(0), reader.GetString(1),
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(2)) ?? [], reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4))
            {
                UpdatedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
                UsedBy = reader.GetFieldValue<string[]>(6),
            });
        }

        return credentials;
    }

    private async Task AuditAsync(string action, string name, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, action.StartsWith("studio.secret", StringComparison.Ordinal) ? "secret" : "tool_credential", name,
            "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["name"] = name, ["credential"] = "tool" },
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    private Error? Builder() => workspace.Holds(Permission.Create) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner reads the tool credentials.");

    private Error? Administrator() => workspace.Holds(Permission.ManageCatalogue) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner sets or deletes a tool credential.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The routes of tool credentials (design 08, section 2.3).</summary>
public sealed class ToolCredentialEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var credentials = endpoints.MapWorkspaceGroup("tool-credentials", "Catalogue");
        credentials.MapGet("/", async (ToolCredentialService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListToolCredentials").WithSummary("The workspace's tool credentials: names, kinds and public fields, never values.").Produces<Page<ToolCredentialView>>();
        credentials.MapPut("/{name}", async (ToolCredentialService service, string name, [FromBody] ToolCredentialBody? body, CancellationToken ct) =>
                (await service.PutAsync(name, body, ct)).ToHttpResult())
            .WithName("PutToolCredential").WithSummary("Sets a tool credential; its value goes to the secret store and is never read back.")
            .Produces<ToolCredentialView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        credentials.MapDelete("/{name}", async (ToolCredentialService service, string name, CancellationToken ct) =>
                await service.DeleteAsync(name, ct) is { IsSuccess: false } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("DeleteToolCredential").WithSummary("Deletes a tool credential that no tool reads, and its value.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        credentials.MapPost("/{name}:test", async (ToolCredentialService service, string name, [FromBody] ToolCredentialTestBody? body, CancellationToken ct) =>
                (await service.TestAsync(name, body, ct)).ToHttpResult())
            .WithName("TestToolCredential").WithSummary("Tries a credential through a tool that reads it: the outcome and the status, never the value.")
            .Produces<ToolTestView>().ProducesProblem(StatusCodes.Status404NotFound);
    }
}
