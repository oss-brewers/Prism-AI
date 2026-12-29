using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Design.Packages;

/// <summary>The routes of packages (T12.1; design 08, section 2.2: <c>POST /solutions/{solution}:export</c> and <c>POST /solutions:import</c>), and
/// of the workspace's own package for moving a workspace between deployments (<c>POST /package:export</c>, <c>POST /package:import</c>). Each
/// finishes within its request and answers <c>202</c> with the operation done: an export's file is in its result, as the web client reads it.</summary>
public sealed class PackageEndpoints : IEndpointModule
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapWorkspaceGroup(string.Empty, "Design");
        group.MapPost("/solutions/{solution}:export", async (SolutionPackages packages, string solution, [FromBody] ExportBody? body, CancellationToken ct) =>
                Operation("solution-export", await packages.ExportSolutionAsync(solution, body, ct)))
            .WithName("ExportSolution").WithSummary("Exports a solution as a package: its designs' drafts, the catalogue items they use without any secret, and what a target needs.")
            .Produces<PackageOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/solutions:import", async (SolutionPackages packages, [FromBody] ImportBody? body, CancellationToken ct) =>
                Operation("solution-import", await packages.ImportSolutionAsync(body, ct)))
            .WithName("ImportSolution").WithSummary("Imports a solution's package as drafts, with what the package names mapped to what the workspace has.")
            .Produces<PackageOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        group.MapPost("/package:export", async (SolutionPackages packages, CancellationToken ct) => Operation("workspace-export", await packages.ExportWorkspaceAsync(ct)))
            .WithName("ExportWorkspace").WithSummary("Exports the workspace as a package: its solutions, its catalogue without any secret, its policy and its retention.")
            .Produces<PackageOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapPost("/package:import", async (SolutionPackages packages, [FromBody] ImportBody? body, CancellationToken ct) =>
                Operation("workspace-import", await packages.ImportWorkspaceAsync(body, ct)))
            .WithName("ImportWorkspace").WithSummary("Imports a workspace's package into this workspace: settings, catalogue and solutions, the designs as drafts.")
            .Produces<PackageOperationView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Operation<T>(string kind, Result<T> result) where T : notnull =>
        result.IsSuccess
            ? Results.Json(new PackageOperationView($"op_{Guid.CreateVersion7():N}", kind, "succeeded", result.Value), Web, statusCode: StatusCodes.Status202Accepted)
            : result.Error.ToProblem();
}
