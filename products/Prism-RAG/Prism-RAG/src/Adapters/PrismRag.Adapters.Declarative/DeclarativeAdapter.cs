using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Plugins;
using PrismRag.Adapters.Declarative;
using PrismRag.AI.Canvas;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Plugins.Sdk;
using PrismRag.SharedKernel;

[assembly: PrismRagPlugin(typeof(DeclarativeAdapterPlugin))]

namespace PrismRag.Adapters.Declarative;

/// <summary>
/// The declarative-workflow adapter (ADR-010): converts an agent canvas to the framework's declarative workflow format
/// and back, at <c>POST /api/v1/agents/declarative:export</c> and <c>POST /api/v1/agents/declarative:import</c>. Both
/// only convert: an imported canvas becomes an agent through the agent routes (create, then save the draft), and an
/// exported one is read from them first. Each answer lists what the conversion left out.
/// </summary>
public sealed class DeclarativeAdapterPlugin() : PrismRagPluginBase(PluginId, "Declarative workflow import and export", PortId.ProtocolAdapter)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "adapters.declarative";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddEndpointModule<DeclarativeEndpoints>();
    }
}

/// <summary>A declarative workflow to convert to a canvas.</summary>
/// <param name="Yaml">The workflow, in the framework's YAML.</param>
public sealed record DeclarativeImportRequest(string Yaml);

/// <summary>A canvas made from a declarative workflow.</summary>
/// <param name="Canvas">The canvas document.</param>
/// <param name="Issues">What the conversion left out.</param>
public sealed record DeclarativeImportResponse(JsonElement Canvas, IReadOnlyList<DeclarativeIssue> Issues);

/// <summary>A canvas to convert to a declarative workflow.</summary>
/// <param name="Canvas">The canvas document, as an agent's draft or version holds it.</param>
public sealed record DeclarativeExportRequest(JsonElement Canvas);

/// <summary>The error codes of the declarative-workflow adapter.</summary>
public static class DeclarativeErrorCodes
{
    /// <summary>The document is not a declarative workflow, or the canvas cannot be read.</summary>
    public const string Invalid = "agent.declarative_invalid";
}

/// <summary>The routes of the adapter.</summary>
internal sealed class DeclarativeEndpoints : IEndpointModule
{
    /// <summary>The largest workflow document taken, in characters.</summary>
    public const int MaximumYamlLength = 1024 * 1024;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapApiGroup("agents", "Agent protocols").Protected();
        group.ExcludeFromDescription();
        group.MapPost("/declarative:import", Import).WithName("ImportDeclarativeWorkflow").RequirePermission(Permission.Read, AdapterRoutes.Scope);
        group.MapPost("/declarative:export", Export).WithName("ExportDeclarativeWorkflow").RequirePermission(Permission.Read, AdapterRoutes.Scope);
    }

    private static IResult Import(DeclarativeImportRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Yaml) || request.Yaml.Length > MaximumYamlLength)
        {
            return Error.Validation(DeclarativeErrorCodes.Invalid, $"Give the workflow's YAML, at most {MaximumYamlLength} characters.").ToProblem();
        }

        var imported = DeclarativeInterop.Import(request.Yaml);
        if (imported.Canvas is not { } canvas)
        {
            return Error.Validation(DeclarativeErrorCodes.Invalid, (imported.Issues.Count > 0 ? imported.Issues[0].Message : null) ?? "The document is not a declarative workflow.").ToProblem();
        }

        return Results.Ok(new DeclarativeImportResponse(JsonDocument.Parse(CanvasSerializer.Serialize(canvas)).RootElement.Clone(), imported.Issues));
    }

    private static IResult Export(DeclarativeExportRequest request)
    {
        CanvasDocument canvas;
        try
        {
            canvas = CanvasSerializer.Deserialize(request.Canvas.GetRawText());
        }
        catch (Exception exception) when (exception is JsonException or CanvasFormatException or InvalidOperationException or NotSupportedException)
        {
            return Error.Validation(DeclarativeErrorCodes.Invalid, $"The canvas cannot be read: {exception.Message}").ToProblem();
        }

        return Results.Ok(DeclarativeInterop.Export(canvas));
    }
}
