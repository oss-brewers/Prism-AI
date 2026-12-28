using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// The Platform module's routes: <c>/rag/v1/operations/{id}</c> for a member of the operation's workspace,
/// <c>/rag/v1/admin/settings</c>, <c>/rag/v1/admin/status</c>, <c>/rag/v1/admin/plugins</c>
/// and <c>/rag/v1/admin/jobs</c> for platform administrators (FR-ADM-002, 003, 005, 008), and <c>/rag/v1/system/info</c>.
/// </summary>
internal sealed class PlatformEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapSystemEndpoints();
        endpoints.MapAdministration();

        var operations = endpoints.MapApiGroup("operations", "Operations").Protected();
        operations.MapGet("/{operationId:guid}", GetOperationAsync).WithName("GetOperation").Produces<OperationResponse>().RequirePermission(Permission.Read);

        var settings = endpoints.MapApiGroup("admin/settings", "Administration").Protected();
        settings.MapGet("/", ListSettingsAsync).WithName("ListSettings").Produces<IReadOnlyList<SettingResponse>>().RequirePlatformAdmin("The platform's runtime settings.");
        settings.MapPut("/{name}", SetSettingAsync).WithName("SetSetting").Produces(StatusCodes.Status204NoContent).RequirePlatformAdmin("Changes a runtime setting of the platform.").Audited("setting.change", "setting", "name");
        settings.MapDelete("/{name}", ResetSettingAsync).WithName("ResetSetting").Produces(StatusCodes.Status204NoContent).RequirePlatformAdmin("Returns a runtime setting of the platform to its default.").Audited("setting.reset", "setting", "name");

    }

    private static async Task<IResult> GetOperationAsync(Guid operationId, OperationTracker tracker, HttpContext context) =>
        await tracker.FindAsync(operationId, context.RequestAborted).ConfigureAwait(false) is { } operation
            ? Results.Ok(operation)
            : Error.NotFound(OperationErrorCodes.NotFound, "There is no operation with this id in this workspace.").ToProblem();

    private static async Task<IResult> ListSettingsAsync(RuntimeSettingsCatalog catalog, HttpContext context) =>
        Results.Ok(await catalog.ListAsync(context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ResetSettingAsync(string name, SettingsService settings, HttpContext context)
    {
        if (!settings.Keys.TryGetValue(name, out var key))
        {
            return Error.NotFound(SettingErrorCodes.Unknown, $"No setting is named {name}.").ToProblem();
        }

        var result = await settings.ResetAsync(key, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    private static async Task<IResult> SetSettingAsync(string name, SetSettingRequest request, SettingsService settings, HttpContext context)
    {
        if (!settings.Keys.TryGetValue(name, out var key))
        {
            return Error.NotFound(SettingErrorCodes.Unknown, $"No setting is named {name}.").ToProblem();
        }

        object? value;
        try
        {
            value = request.Value.Deserialize(key.ValueType);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // A value of another type, or none at all.
            value = null;
        }

        if (value is null)
        {
            return new ValidationError([new("value", $"The value of {name} must be a {key.ValueType.Name}.")], SettingErrorCodes.Invalid).ToProblem();
        }

        // The key is typed; its setter is called through the one generic method for its type.
        var set = typeof(SettingsService).GetMethod(nameof(SettingsService.SetAsync))!.MakeGenericMethod(key.ValueType);
        var result = await ((Task<Result>)set.Invoke(settings, [key, value, null, context.RequestAborted])!).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

}
