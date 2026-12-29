using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Endpoints;

// Received from Prism-RAG C3.5 (2026-12-27): the audit views and export of the Platform module (admin/audit), taken out of
// Endpoints/PlatformEndpoints.cs.
internal static class AuditEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var audit = endpoints.MapApiGroup("admin/audit", "Administration").Protected();
        audit.MapGet("/", ListAuditAsync).WithName("ListAuditEvents").Produces<IReadOnlyList<AuditEventResponse>>().RequirePlatformAdmin("The audit log of the platform.");
        audit.MapGet("/export", ExportAuditAsync).WithName("ExportAuditEvents").Produces(StatusCodes.Status200OK, contentType: "application/x-ndjson").RequirePlatformAdmin("The audit log of the platform, as JSON lines.");
        audit.MapGet("/verify", VerifyAuditAsync).WithName("VerifyAuditLog").Produces<AuditVerification>().RequirePlatformAdmin("Checks the hash chain of the audit log.");
    }

    private static async Task<IResult> ListAuditAsync(AuditLogReader reader, HttpContext context, string? action = null, string? workspace = null, DateTimeOffset? from = null, DateTimeOffset? to = null, long? before = null, int limit = 50) =>
        Results.Ok(await reader.ListAsync(action, WorkspaceId.TryParse(workspace, out var named) ? named : null, from, to, before, limit, context.RequestAborted).ConfigureAwait(false));

    private static async Task ExportAuditAsync(AuditLogReader reader, HttpContext context, string? action = null, string? workspace = null, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        context.Response.ContentType = "application/x-ndjson";
        await foreach (var record in reader.ExportAsync(action, WorkspaceId.TryParse(workspace, out var named) ? named : null, from, to, context.RequestAborted).ConfigureAwait(false))
        {
            await context.Response.WriteAsync(JsonSerializer.Serialize(record, JsonSerializerOptions.Web) + "\n", context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> VerifyAuditAsync(AuditLogReader reader, HttpContext context) =>
        Results.Ok(await reader.VerifyAsync(context.RequestAborted).ConfigureAwait(false));
}
