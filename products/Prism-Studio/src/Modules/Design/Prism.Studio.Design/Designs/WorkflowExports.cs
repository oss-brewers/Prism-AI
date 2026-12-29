using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>The body of <c>POST …/designs/{design}:export-workflow</c>.</summary>
public sealed record WorkflowExportBody
{
    /// <summary>The version to export; the draft when absent.</summary>
    public int? Version { get; init; }
}

/// <summary>A node that keeps a flow from being a Prism AI Workflow document, and why.</summary>
/// <param name="Node">The node's id; absent when the reason is the flow's as a whole.</param>
/// <param name="Reason">What the document's format lacks.</param>
public sealed record WorkflowExportBlockerView(string? Node, string Reason);

/// <summary>A flow's export as a Prism AI Workflow document (STU-FLW-9): the document and its file name when the flow uses only what the format
/// expresses, and otherwise every node that prevents it, with the reason.</summary>
/// <param name="Exportable">True when the document was written.</param>
/// <param name="Version">The document's version: <c>&lt;number&gt;.0.0</c> for a version, <c>0.0.0-draft.&lt;hash&gt;</c> for the draft.</param>
/// <param name="Blockers">What prevents the export; empty when it succeeds.</param>
public sealed record WorkflowExportView(bool Exportable, string Version, IReadOnlyList<WorkflowExportBlockerView> Blockers)
{
    /// <summary>The file's name, <c>&lt;design&gt;.workflow.json</c>, when the document was written.</summary>
    public string? FileName { get; init; }

    /// <summary>The document, <c>prism.workflow/1.0</c>, when it was written.</summary>
    public JsonElement? Document { get; init; }
}

/// <summary>Exports a flow's draft or one of its versions as a Prism AI Workflow document (T12.1; design 04, section 10), for a team that runs a
/// simple flow on Prism AI Workflow alone. Any member who may read the design may export it; a written document is recorded as
/// <c>studio.design.exported</c> with its hash.</summary>
public sealed class WorkflowExports(SolutionService solutions, DraftService drafts, VersionService versions, IWorkspaceContext workspace, IStudioAuditor audit, TimeProvider time)
{
    /// <summary>Exports a design.</summary>
    public async Task<Result<WorkflowExportView>> ExportAsync(string solution, string design, WorkflowExportBody? body, CancellationToken ct)
    {
        if (workspace.Principal is null || workspace.IsEmbed)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member of the workspace exports its designs.");
        }

        var view = await solutions.GetDesignAsync(solution, design, ct);
        if (!view.IsSuccess)
        {
            return view.Error;
        }

        JsonElement source;
        string version;
        if (body?.Version is { } number)
        {
            var read = await versions.GetAsync(solution, design, number, ct);
            if (!read.IsSuccess)
            {
                return read.Error;
            }

            (source, version) = (read.Value.Document!.Value, $"{number}.0.0");
        }
        else
        {
            var read = await drafts.GetAsync(solution, design, ct);
            if (!read.IsSuccess)
            {
                return read.Error;
            }

            (source, version) = (read.Value.Document, WorkflowDocumentExporter.DraftVersion(read.Value.DocumentHash));
        }

        var reading = CanvasReader.Read(JsonNode.Parse(source.GetRawText()));
        if (!reading.IsReadable)
        {
            return new Error(StudioErrors.DesignUnreadable, reading.Problem.Message, ErrorKind.Unprocessable);
        }

        var export = WorkflowDocumentExporter.Export(reading.Document, view.Value.Slug, version, view.Value.Description);
        var blockers = export.Blockers.Select(b => new WorkflowExportBlockerView(b.Node, b.Reason)).ToList();
        if (!export.IsExportable)
        {
            return new WorkflowExportView(false, version, blockers);
        }

        var text = export.Text!;
        var principal = workspace.RequirePrincipal();
        var (actorKind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actor, "studio.design.exported", DesignResources.Design, view.Value.Id.ToString(), "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string>
            {
                ["format"] = WorkflowDocumentExporter.Format,
                ["version"] = version,
                ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))),
            },
        }, ct);
        return new WorkflowExportView(true, version, blockers)
        {
            FileName = view.Value.Slug + WorkflowDocumentExporter.FileSuffix,
            Document = JsonElement.Parse(text),
        };
    }
}

/// <summary>The route of a flow's export as a Prism AI Workflow document: <c>POST /solutions/{solution}/designs/{design}:export-workflow</c>. It
/// answers <c>200</c> with the document, or with the nodes that prevent it and why; the command line's <c>flow export --format prism-workflow</c>
/// calls it.</summary>
public sealed class WorkflowExportEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var solutions = endpoints.MapWorkspaceGroup("solutions", "Design");
        solutions.MapPost("/{solution}/designs/{design}:export-workflow", async (WorkflowExports exports, string solution, string design, [FromBody] WorkflowExportBody? body, CancellationToken ct) =>
                (await exports.ExportAsync(solution, design, body, ct)).ToHttpResult())
            .WithName("ExportDesignAsWorkflow")
            .WithSummary("Writes a flow's draft, or a version, as a Prism AI Workflow document, or names each node that prevents it and why.")
            .Produces<WorkflowExportView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
