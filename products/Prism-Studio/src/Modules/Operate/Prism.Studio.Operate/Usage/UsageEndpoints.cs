using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Operate.Usage;

/// <summary>The usage routes (T11.3; design 08, section 2.5; L09, section 3): a workspace's over time and summed, and the operator's across
/// workspaces. The sums and the operator's view are also given as CSV, with <c>format=csv</c>.</summary>
public sealed class UsageEndpoints : IEndpointModule
{
    private const string Csv = "text/csv";

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var usage = endpoints.MapWorkspaceGroup("usage", "Operate");
        usage.MapGet("/", async (UsageService service, string? from, string? to, string? by, string? mode, string? cursor, int? limit, CancellationToken ct) =>
                (await service.SeriesAsync(new UsageQuery { From = from, To = to, By = by, Mode = mode, Cursor = cursor, Limit = limit }, ct)).ToHttpResult())
            .WithName("GetUsage")
            .WithSummary("The workspace's model usage from Prism Gateway's ledger, by day unless grouped otherwise (day, model, connection, feature, kind, outcome, user, session, run, agent, app, design), with the part of tests apart.")
            .Produces<Page<UsageSumView>>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        usage.MapGet("/sums", async (UsageService service, string? from, string? to, string? by, string? mode, string? format, CancellationToken ct) =>
            {
                var sums = await service.SumsAsync(new UsageQuery { From = from, To = to, By = by, Mode = mode }, ct);
                if (sums.IsFailure)
                {
                    return sums.Error!.ToProblem();
                }

                return format == "csv"
                    ? Results.Text(UsageService.Csv(sums.Value.Rows, sums.Value.Total, sums.Value.Currency), Csv)
                    : Results.Ok(sums.Value);
            })
            .WithName("GetUsageSums")
            .WithSummary("The workspace's model usage summed by model unless grouped otherwise, by app and by design and version among them, with the total, the part of tests and the quotas beside it. An unknown cost is null, never zero.")
            .Produces<UsageSumsView>().Produces(StatusCodes.Status200OK, contentType: Csv)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        var admin = endpoints.MapApiGroup("admin/usage", "Administration").Protected().AddEndpointFilter(OperatorOnlyAsync);
        admin.MapGet("/", async (UsageService service, HttpContext http, string? from, string? to, string? by, string? mode, string? cursor, int? limit, string? format,
                CancellationToken ct) =>
            {
                var query = new UsageQuery { From = from, To = to, By = by, Mode = mode, Cursor = cursor, Limit = format == "csv" ? 1000 : limit };
                var across = await service.AcrossAsync(OperatorOf(http.User)!.Value, query, ct);
                if (across.IsFailure)
                {
                    return across.Error!.ToProblem();
                }

                return format == "csv"
                    ? Results.Text(UsageService.Csv(across.Value.Items, null, across.Value.Items.Select(i => i.Currency).FirstOrDefault(c => c is not null) ?? string.Empty), Csv)
                    : Results.Ok(across.Value);
            })
            .WithName("AdminGetUsage")
            .WithSummary("Model usage across every workspace, for the deployment's operator: by workspace unless grouped otherwise (workspace, day, model, connection, feature, kind, outcome).")
            .Produces<Page<UsageSumView>>().Produces(StatusCodes.Status200OK, contentType: Csv)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }

    // The deployment's operator, signed in with a session (L08, section 2); a key, a provisioning token or a member is refused.
    private static async ValueTask<object?> OperatorOnlyAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var user = invocation.HttpContext.User;
        if (!SignedIn(user))
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first.").ToProblem();
        }

        return OperatorOf(user) is not null
            ? await next(invocation)
            : StudioErrors.Create(StudioErrors.AuthForbidden, "Only the deployment's operator may do this.").ToProblem();
    }

    private static bool SignedIn(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true && user.HasClaim(IdentityClaimTypes.Credential, CredentialKinds.Session);

    private static Guid? OperatorOf(ClaimsPrincipal user) =>
        SignedIn(user) && user.HasClaim(IdentityClaimTypes.Operator, "true") && Kernel.Ids.UserId.TryParse(user.FindFirst(IdentityClaimTypes.UserId)?.Value, out var id) ? id.Value : null;
}
