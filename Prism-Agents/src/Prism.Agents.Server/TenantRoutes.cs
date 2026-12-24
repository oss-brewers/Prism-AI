using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Server;

/// <summary>The routes of a tenant's administration (design 09, sections 2, 3 and 5; design 11, section 9): the caller's own tenant's settings,
/// approval policy and quotas, and the deletion of its data; and, for an operator, the tenants of the deployment and the runs across them. Each is
/// one call of <see cref="ITenantAdministration"/> or <see cref="IRunReader"/>, which demand their permission in the tenant they act on, and in the
/// system scope for a read across tenants.</summary>
internal static class TenantRoutes
{
    public static void Map(RouteGroupBuilder group, ServerContext server)
    {
        // The caller's own tenant.
        group.MapGet("/tenant/settings", async (HttpContext http, string? version) =>
            {
                var asked = Version(version);
                var read = await Admin(http).ReadSettingsAsync(http.User, http.Tenant(), asked, http.RequestAborted);
                return read is not null ? Results.Json(read, ServerJson.Options)
                    : asked is null ? Results.Json(new { tenant = http.Tenant(), version = 0, settings = new TenantSettings() }, ServerJson.Options) // none written: the deployment's
                    : ServerProblems.From(http, AgentErrorCodes.TenantNotFound, $"The tenant has no version {asked} of its settings.");
            })
            .WithName("ReadTenantSettings").WithTags("Tenant").WithSummary("A version of the caller's tenant's settings, the current one by default. Needs settings.read.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/tenant/settings", async Task<IResult> (HttpContext http) =>
            {
                var body = await ServerRequest.ReadObjectAsync(http, server);
                var expected = body.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n
                    : throw ServerRequest.Invalid("'version' is required: the version of the settings that were read.");
                var settings = body.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object
                    ? s.Deserialize<TenantSettings>(ServerJson.Options) ?? throw ServerRequest.Invalid("'settings' is required.")
                    : throw ServerRequest.Invalid("'settings' is required.");
                return Results.Json(await Admin(http).UpdateSettingsAsync(http.User, http.Tenant(), settings, expected, http.RequestAborted), ServerJson.Options);
            })
            .WithName("UpdateTenantSettings").WithTags("Tenant")
            .WithSummary("Writes a new version of the caller's tenant's settings over the version read; a setting that would widen the deployment's is refused. Needs settings.write, and policy.write for a change of the approval policy.")
            .Accepts<SettingsBody>("application/json").Produces(StatusCodes.Status200OK, contentType: "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapPut("/tenant/approval-policy", async Task<IResult> (HttpContext http) =>
            {
                var body = await ServerRequest.ReadObjectAsync(http, server);
                var policy = body.Deserialize<TenantApprovalPolicy>(ServerJson.Options) ?? throw ServerRequest.Invalid("The body must be an approval policy.");
                return Results.Json(await Admin(http).UpdateApprovalPolicyAsync(http.User, http.Tenant(), policy, http.RequestAborted), ServerJson.Options);
            })
            .WithName("UpdateTenantApprovalPolicy").WithTags("Tenant")
            .WithSummary("Replaces the caller's tenant's approval policy for its tools and risk classes; a rule the deployment or an author locked cannot be relaxed. Needs policy.write.")
            .Accepts<JsonElement>("application/json").Produces(StatusCodes.Status200OK, contentType: "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/tenant/quotas", async Task<IResult> (HttpContext http) =>
                Results.Json(new { items = await Admin(http).ReadQuotasAsync(http.User, http.Tenant(), http.RequestAborted) }, ServerJson.Options))
            .WithName("ReadTenantQuotas").WithTags("Tenant").WithSummary("The caller's tenant's own quota limits. Needs settings.read.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/tenant/quotas", async Task<IResult> (HttpContext http) =>
            {
                var body = await ServerRequest.ReadObjectAsync(http, server);
                var items = body.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array
                    ? i.Deserialize<List<QuotaLimit>>(ServerJson.Options) ?? []
                    : throw ServerRequest.Invalid("'items' is required: a list of quota limits.");
                await Admin(http).UpdateQuotasAsync(http.User, http.Tenant(), items, http.RequestAborted);
                return Results.NoContent();
            })
            .WithName("UpdateTenantQuotas").WithTags("Tenant").WithSummary("Sets the caller's tenant's quota limits. Needs settings.write.")
            .Accepts<QuotasBody>("application/json").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        // The caller's tenant's data (MEM-6, TEN-8).
        group.MapDelete("/runs/{runId}", async (HttpContext http, string runId) =>
            {
                await Admin(http).DeleteRunAsync(http.User, http.Tenant(), ServerRequest.RunOf(runId), http.RequestAborted);
                return Results.NoContent();
            })
            .WithName("DeleteRun").WithTags("Data").WithSummary("Deletes a run with the runs it started, their journals, context items and files. Needs data.delete.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/sessions/{sessionId}", async (HttpContext http, string sessionId) =>
                Operation(await Admin(http).DeleteSessionAsync(http.User, http.Tenant(),
                    SessionId.TryParse(sessionId, out var session) ? session : throw ServerRequest.Invalid("The session is not a valid session identifier."), http.RequestAborted)))
            .WithName("DeleteSession").WithTags("Data").WithSummary("Deletes a session, its messages, state and runs. Needs data.delete.")
            .Produces<OperationStarted>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapDelete("/users/{userId}/data", async (HttpContext http, string userId) =>
                Operation(await Admin(http).DeleteUserDataAsync(http.User, http.Tenant(), User(userId), http.RequestAborted)))
            .WithName("DeleteUserData").WithTags("Data").WithSummary("Deletes what Prism-Agents holds of a user of the caller's tenant. Needs data.delete.")
            .Produces<OperationStarted>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/users/{userId}/memory", async (HttpContext http, string userId) =>
                Operation(await Admin(http).DeleteUserMemoryAsync(http.User, http.Tenant(), User(userId), http.RequestAborted)))
            .WithName("DeleteUserMemory").WithTags("Data").WithSummary("Deletes a user's long-term memory. Needs data.delete.")
            .Produces<OperationStarted>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden);

        // The operator's routes: the tenant is named in the route, and the permission is asked in that tenant, or in the system scope for a read
        // across tenants (TEN-14).
        group.MapGet("/admin/tenants", async (HttpContext http, string? status, string? limit, string? cursor) =>
                Results.Json(await Admin(http).ListTenantsAsync(http.User, new TenantQuery
                {
                    Status = status is null ? null : Enum.TryParse<TenantStatus>(status, ignoreCase: true, out var st) && Enum.IsDefined(st) ? st : throw ServerRequest.Invalid("'status' is not a tenant status."),
                    Limit = RunRoutes.Limit(limit),
                    Cursor = cursor,
                }, http.RequestAborted), ServerJson.Options))
            .WithName("ListTenants").WithTags("Administration").WithSummary("The tenants of the deployment. Needs runs.read_all_tenants in the system scope; audited.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/admin/runs", async (HttpContext http, string? tenant, string? status, string? agent, string? inFlight, string? limit, string? cursor) =>
                Results.Json(await http.RequestServices.GetRequiredService<IRunReader>().ListAcrossTenantsAsync(http.User, new ManagementRunQuery
                {
                    Tenant = tenant is null ? null : Tenant(tenant),
                    Status = status is null ? null : Enum.TryParse<Runs.RunStatus>(status, ignoreCase: true, out var st) && Enum.IsDefined(st) ? st : throw ServerRequest.Invalid("'status' is not a run status."),
                    Agent = agent,
                    InFlight = inFlight is "true",
                    Limit = RunRoutes.Limit(limit),
                    Cursor = cursor,
                }, http.RequestAborted), ServerJson.Options))
            .WithName("ListRunsAcrossTenants").WithTags("Administration")
            .WithSummary("Runs of every tenant, newest first, without content. Needs runs.read_all_tenants in the system scope; audited.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/admin/tenants/{tenant}", async (HttpContext http, string tenant) =>
            {
                var body = await ServerRequest.ReadOptionalObjectAsync(http, server);
                var time = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                var created = await Admin(http).CreateAsync(http.User, Tenant(tenant),
                    new NewTenant { DisplayName = ServerRequest.String(body, "displayName"), CreatedAt = time.GetUtcNow() }, http.RequestAborted);
                return Results.Json(created, ServerJson.Options);
            })
            .WithName("CreateTenant").WithTags("Administration").WithSummary("Creates a tenant, or returns it when it exists. Needs tenants.manage in that tenant.")
            .Accepts<TenantBody>("application/json").Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/admin/tenants/{tenant}/suspend", async (HttpContext http, string tenant) =>
            {
                var body = await ServerRequest.ReadOptionalObjectAsync(http, server);
                await Admin(http).SuspendAsync(http.User, Tenant(tenant), ServerRequest.String(body, "reason") ?? "Suspended by an operator.", http.RequestAborted);
                return Results.Accepted();
            })
            .WithName("SuspendTenant").WithTags("Administration").WithSummary("Suspends a tenant: new runs are refused and its runs are suspended. Needs tenants.manage.")
            .Accepts<ReasonBody>("application/json").Produces(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/admin/tenants/{tenant}/resume", async (HttpContext http, string tenant) =>
            {
                await Admin(http).ResumeAsync(http.User, Tenant(tenant), http.RequestAborted);
                return Results.Accepted();
            })
            .WithName("ResumeTenant").WithTags("Administration").WithSummary("Lifts a tenant's suspension and resumes its suspended runs. Needs tenants.manage.")
            .Produces(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/admin/tenants/{tenant}/deletion", async (HttpContext http, string tenant) =>
                Operation(await Admin(http).RequestDeletionAsync(http.User, Tenant(tenant), http.RequestAborted)))
            .WithName("RequestTenantDeletion").WithTags("Administration")
            .WithSummary("Requests the deletion of a tenant and all its data after the grace period. Needs tenants.manage.")
            .Produces<OperationStarted>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/admin/tenants/{tenant}/deletion", async (HttpContext http, string tenant) =>
            {
                await Admin(http).WithdrawDeletionAsync(http.User, Tenant(tenant), http.RequestAborted);
                return Results.NoContent();
            })
            .WithName("WithdrawTenantDeletion").WithTags("Administration").WithSummary("Withdraws a deletion whose grace period has not passed. Needs tenants.manage.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/admin/tenants/{tenant}/operations/{operationId}", async (HttpContext http, string tenant, string operationId) =>
            {
                var id = OperationId.TryParse(operationId, out var op) ? op : throw ServerRequest.Invalid("The operation is not a valid operation identifier.");
                var operation = await Admin(http).GetOperationAsync(http.User, Tenant(tenant), id, http.RequestAborted);
                return operation is null ? ServerProblems.From(http, AgentErrorCodes.TenantNotFound, $"The tenant has no operation '{id}'.") : Results.Json(operation, ServerJson.Options);
            })
            .WithName("GetTenantOperation").WithTags("Administration").WithSummary("A tenant's operation, with its progress and whether it is overdue. Needs tenants.manage.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/admin/tenants/{tenant}/export", async (HttpContext http, string tenant) =>
            {
                // Written to a buffer first, so that a refusal or a failure is problem details and not half an archive.
                var archive = new MemoryStream();
                var operation = await Admin(http).ExportAsync(http.User, Tenant(tenant), archive, http.RequestAborted);
                archive.Position = 0;
                http.Response.Headers["Prism-Operation"] = operation.Value;
                return Results.Stream(archive, "application/zip", string.Create(CultureInfo.InvariantCulture, $"{tenant}.zip"));
            })
            .WithName("ExportTenant").WithTags("Administration").WithSummary("One zip archive of the tenant's data, with a manifest. Needs tenants.export.")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static ITenantAdministration Admin(HttpContext http) => http.RequestServices.GetRequiredService<ITenantAdministration>();

    private static IResult Operation(OperationId operation) => Results.Json(new OperationStarted(operation.Value), ServerJson.Options, statusCode: StatusCodes.Status202Accepted);

    private static int? Version(string? version) => version is null ? null
        : int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value
        : throw ServerRequest.Invalid("'version' must be a positive whole number.");

    private static TenantId Tenant(string value) => TenantId.TryParse(value, out var tenant) ? tenant : throw ServerRequest.Invalid("The tenant is not a valid tenant identifier.");

    private static UserId User(string value) => UserId.TryParse(value, out var user) ? user : throw ServerRequest.Invalid("The user is not a valid user identifier.");
}

/// <summary>A new version of settings over the version read.</summary>
/// <param name="Version">The version that was read.</param>
/// <param name="Settings">The settings.</param>
internal sealed record SettingsBody(int Version, JsonElement Settings);

/// <summary>Quota limits.</summary>
/// <param name="Items">Each kind and its limit.</param>
internal sealed record QuotasBody(IReadOnlyList<QuotaLimit> Items);

/// <summary>A tenant's values at its creation.</summary>
/// <param name="DisplayName">Its display name.</param>
internal sealed record TenantBody(string? DisplayName);

/// <summary>An operation that was started and goes on in the background.</summary>
/// <param name="Operation">The operation, to read its progress.</param>
internal sealed record OperationStarted(string Operation);
