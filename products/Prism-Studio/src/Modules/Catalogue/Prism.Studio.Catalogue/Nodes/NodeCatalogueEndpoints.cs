using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Nodes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Nodes;

/// <summary>What a workspace may use of the capabilities a node type requires.</summary>
/// <param name="Context">A context plane, and a policy that allows context layers.</param>
/// <param name="Sandbox">Sandboxes, and a policy that allows them.</param>
/// <param name="Bindings">The workspace's context bindings.</param>
public sealed record CapabilitiesView(bool Context, bool Sandbox, IReadOnlyList<string> Bindings);

/// <summary>A category of the palette.</summary>
/// <param name="Id">Its id, which a descriptor's category names.</param>
/// <param name="Name">The name a person reads.</param>
public sealed record CategoryView(string Id, string Name);

/// <summary>A node type as the workspace's palette offers it: the descriptor (L01, section 3) and whether it is enabled.</summary>
public sealed record CatalogueNodeView
{
    /// <summary>The type's id.</summary>
    public required string TypeId { get; init; }

    /// <summary>Its version.</summary>
    public required string TypeVersion { get; init; }

    /// <summary>The name shown.</summary>
    public required string DisplayName { get; init; }

    /// <summary>What it does.</summary>
    public required string Description { get; init; }

    /// <summary>Its category's id.</summary>
    public required string Category { get; init; }

    /// <summary>The kinds it may be drawn in.</summary>
    public required IReadOnlyList<CanvasKind> Kinds { get; init; }

    /// <summary>What it is on its canvas.</summary>
    public required NodeRole Role { get; init; }

    /// <summary>Where it comes from.</summary>
    public required string Provider { get; init; }

    /// <summary>The schema of its configuration.</summary>
    public required JsonElement ConfigSchema { get; init; }

    /// <summary>Its input ports.</summary>
    public required IReadOnlyList<NodePort> Inputs { get; init; }

    /// <summary>Its output ports.</summary>
    public required IReadOnlyList<NodePort> Outputs { get; init; }

    /// <summary>The pointer into its configuration whose items add ports.</summary>
    public string? ConfiguredOutputs { get; init; }

    /// <summary>The values it writes.</summary>
    public required IReadOnlyList<NodeValue> OutputValues { get; init; }

    /// <summary>The pointer into its configuration whose items add values.</summary>
    public string? ConfiguredValues { get; init; }

    /// <summary>For a container, the scope of its body.</summary>
    public string? BodyScope { get; init; }

    /// <summary>The values a container gives its body.</summary>
    public required IReadOnlyList<NodeValue> BodyValues { get; init; }

    /// <summary>The kinds of request it may wait with.</summary>
    public required IReadOnlyList<string> RequestPorts { get; init; }

    /// <summary>The capabilities it requires.</summary>
    public required IReadOnlyList<string> Requires { get; init; }

    /// <summary>False when a document may have it once.</summary>
    public required bool Repeatable { get; init; }

    /// <summary>False when the workspace lacks a capability it requires.</summary>
    public required bool Enabled { get; init; }

    /// <summary>Why it is disabled, when it is.</summary>
    public string? DisabledReason { get; init; }

    /// <summary>Hints for the canvas and the kinds' rules.</summary>
    public required IReadOnlyDictionary<string, string> UiHints { get; init; }

    /// <summary>The view of a catalogue entry.</summary>
    public static CatalogueNodeView Of(CatalogueEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var d = entry.Descriptor;
        return new CatalogueNodeView
        {
            TypeId = d.TypeId,
            TypeVersion = d.TypeVersion,
            DisplayName = d.DisplayName,
            Description = d.Description ?? string.Empty,
            Category = d.Category,
            Kinds = d.Kinds,
            Role = d.Role,
            Provider = d.Provider,
            ConfigSchema = d.ConfigSchema,
            Inputs = d.Inputs,
            Outputs = d.Outputs,
            ConfiguredOutputs = d.ConfiguredOutputs,
            OutputValues = d.OutputValues,
            ConfiguredValues = d.ConfiguredValues,
            BodyScope = d.BodyScope,
            BodyValues = d.BodyValues,
            RequestPorts = d.RequestPorts,
            Requires = d.Requires,
            Repeatable = d.Repeatable,
            Enabled = entry.Enabled,
            DisabledReason = entry.DisabledReason,
            UiHints = d.UiHints,
        };
    }
}

/// <summary>The node catalogue of a workspace, for one kind or for every kind (design 08, section 2.3).</summary>
/// <param name="Etag">The entity tag of this answer, as the <c>ETag</c> header has it.</param>
/// <param name="Capabilities">What the workspace may use.</param>
/// <param name="Categories">The palette's categories.</param>
/// <param name="Nodes">The node types: present when the deployment has what they require, enabled when the workspace does.</param>
public sealed record NodeCatalogueView(string Etag, CapabilitiesView Capabilities, IReadOnlyList<CategoryView> Categories, IReadOnlyList<CatalogueNodeView> Nodes);

/// <summary>The routes of the node catalogue (T5.3): <c>GET /catalog/nodes?kind=&amp;binding=</c> with an entity tag, and <c>GET /catalog/capabilities</c>.</summary>
public sealed class NodeCatalogueEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var catalog = endpoints.MapWorkspaceGroup("catalog", "Catalogue");
        catalog.MapGet("/nodes", NodesAsync)
            .WithName("ListCatalogueNodes").WithSummary("The node types a workspace can draw, by kind: present when the deployment has what they require, disabled with the reason when the workspace does not. With a context binding, the context canvas's types offer what that binding's Prism-RAG offers.")
            .Produces<NodeCatalogueView>().Produces(StatusCodes.Status304NotModified).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        catalog.MapGet("/capabilities", async (ICapabilityReader capabilities, CancellationToken ct) => Results.Ok(View(await capabilities.ReadAsync(ct))))
            .WithName("GetCatalogueCapabilities").WithSummary("What the workspace may use of what node types require: a context plane, sandboxes, its bindings.")
            .Produces<CapabilitiesView>();
    }

    private static async Task<IResult> NodesAsync(HttpContext http, INodeCatalogueProvider provider, ICapabilityReader reader, IWorkspaceContext workspace, string? kind,
        string? binding, CancellationToken ct)
    {
        CanvasKind? only = null;
        if (kind is not null)
        {
            only = Enum.GetValues<CanvasKind>().Cast<CanvasKind?>().FirstOrDefault(k => CanvasSchema.Name(k!.Value) == kind);
            if (only is null)
            {
                return new Error("studio.validation", "The kind is one of agent, team, flow and context.", ErrorKind.Validation) { Fields = [new FieldError("kind", "invalid", "The kind is one of agent, team, flow and context.")] }.ToProblem();
            }
        }

        // A context binding makes the context canvas's types from its Prism-RAG's catalogue (T10.2); an unknown binding is not found, and a
        // Prism-RAG that does not answer is studio.context.unavailable.
        var capabilities = await reader.ReadAsync(ct);
        var catalogue = string.IsNullOrEmpty(binding) ? provider.Catalogue : await provider.CatalogueForAsync(workspace.RequirePrincipal(), binding, ct);
        var etag = catalogue.ETagFor(only, capabilities.Deployment, capabilities.Workspace);
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Any(value => value == etag || value == "*"))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        http.Response.Headers.CacheControl = "private, no-cache";
        var nodes = catalogue.For(only, capabilities.Deployment, capabilities.Workspace).Select(CatalogueNodeView.Of).ToList();
        return Results.Ok(new NodeCatalogueView(etag, View(capabilities), [.. NodeCategories.All.Select(c => new CategoryView(c.Id, c.Name))], nodes));
    }

    private static CapabilitiesView View(CapabilitySet capabilities) =>
        new(capabilities.Workspace.Contains(NodeCapabilities.Context), capabilities.Workspace.Contains(NodeCapabilities.Sandbox), capabilities.Bindings);
}
