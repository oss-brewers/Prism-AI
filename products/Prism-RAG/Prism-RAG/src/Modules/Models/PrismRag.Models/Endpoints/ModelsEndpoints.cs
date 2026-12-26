using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Usage;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Endpoints;

/// <summary>
/// The Models module's routes (FR-MOD-001…018): the provider catalogue, the workspace's provider instances with their
/// connection checks, models and balances, its default models, its model groups, the models a feature may choose, and
/// the playground. Owners and admins manage;
/// every member reads the catalogue, the defaults and the usable models. The workspace is the one the request acts in.
/// </summary>
internal sealed class ModelsEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var providers = endpoints.MapApiGroup("model-providers", "Models").Protected();
        providers.MapGet("/", ListProvidersAsync).WithName("ListModelProviders").Produces<IReadOnlyList<ModelProviderResponse>>().RequirePermission(Permission.Read);

        var instances = endpoints.MapApiGroup("provider-instances", "Models").Protected();
        instances.MapGet("/", ListInstancesAsync).WithName("ListProviderInstances").Produces<IReadOnlyList<ProviderInstanceResponse>>().RequirePermission(Permission.ManageIntegrations);
        instances.MapPost("/", CreateInstanceAsync).WithName("CreateProviderInstance").Produces<ProviderInstanceResponse>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("provider_instance.create", "provider_instance");
        instances.MapPost("/check", CheckUnsavedAsync).WithName("CheckProviderConfiguration").Produces<ConnectionCheckResponse>().RequirePermission(Permission.ManageIntegrations);
        instances.MapGet("/{instanceId:guid}", GetInstanceAsync).WithName("GetProviderInstance").Produces<ProviderInstanceResponse>().RequirePermission(Permission.ManageIntegrations);
        instances.MapPatch("/{instanceId:guid}", UpdateInstanceAsync).WithName("UpdateProviderInstance").Produces<ProviderInstanceResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("provider_instance.update", "provider_instance", "instanceId");
        instances.MapDelete("/{instanceId:guid}", DeleteInstanceAsync).WithName("DeleteProviderInstance").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("provider_instance.delete", "provider_instance", "instanceId");
        instances.MapPost("/{instanceId:guid}/check", CheckSavedAsync).WithName("CheckProviderInstance").Produces<ConnectionCheckResponse>().RequirePermission(Permission.ManageIntegrations);
        instances.MapGet("/{instanceId:guid}/models", ListModelsAsync).WithName("ListInstanceModels").Produces<IReadOnlyList<InstanceModelResponse>>().RequirePermission(Permission.ManageIntegrations);
        instances.MapPost("/{instanceId:guid}/models", AddManualModelAsync).WithName("AddManualModel").Produces<InstanceModelResponse>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("instance_model.add", "provider_instance", "instanceId");

        // A model's name may hold slashes, so the rest of the path is the name.
        instances.MapPatch("/{instanceId:guid}/models/{**model}", SetModelEnabledAsync).WithName("SetModelEnabled").Produces<InstanceModelResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("instance_model.enable", "provider_instance", "instanceId");
        instances.MapDelete("/{instanceId:guid}/models/{**model}", RemoveManualModelAsync).WithName("RemoveManualModel").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("instance_model.remove", "provider_instance", "instanceId");

        var defaults = endpoints.MapApiGroup("default-models", "Models").Protected();
        defaults.MapGet("/", GetDefaultsAsync).WithName("GetDefaultModels").Produces<IReadOnlyList<DefaultModelResponse>>().RequirePermission(Permission.Read);
        defaults.MapPut("/{capability}", SetDefaultAsync).WithName("SetDefaultModel").Produces<DefaultModelResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("default_model.set", "default_model", "capability");
        defaults.MapDelete("/{capability}", ResetDefaultAsync).WithName("ResetDefaultModel").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("default_model.reset", "default_model", "capability");

        var models = endpoints.MapApiGroup("models", "Models").Protected();
        models.MapGet("/", ListUsableAsync).WithName("ListUsableModels").Produces<IReadOnlyList<UsableModelResponse>>().RequirePermission(Permission.Read);

        // The playground (FR-MOD-018), for owners and admins: a test prompt, streamed back, or a test embedding.
        models.MapPost("/chat", ChatAsync).WithName("PlaygroundChat").Produces<PlaygroundChatEvent>(StatusCodes.Status200OK, "text/event-stream")
            .RequirePermission(Permission.ManageIntegrations);
        models.MapPost("/embed", EmbedAsync).WithName("PlaygroundEmbed").Produces<PlaygroundEmbedResponse>().RequirePermission(Permission.ManageIntegrations);
        models.MapPost("/rerank", RerankAsync).WithName("PlaygroundRerank").Produces<PlaygroundRerankResponse>().RequirePermission(Permission.ManageIntegrations);

        // What is left on an instance's account, where its provider says (FR-MOD-015).
        instances.MapGet("/{instanceId:guid}/balance", BalanceAsync).WithName("GetProviderInstanceBalance").Produces<AccountBalanceResponse>().RequirePermission(Permission.ManageIntegrations);

        // The workspace's model groups (FR-MOD-013): every member reads them, as a feature may name one; owners and admins manage them.
        var groups = endpoints.MapApiGroup("model-groups", "Models").Protected();
        groups.MapGet("/", ListGroupsAsync).WithName("ListModelGroups").Produces<IReadOnlyList<ModelGroupResponse>>().RequirePermission(Permission.Read);
        groups.MapPost("/", CreateGroupAsync).WithName("CreateModelGroup").Produces<ModelGroupResponse>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("model_group.create", "model_group");
        groups.MapGet("/{groupId:guid}", GetGroupAsync).WithName("GetModelGroup").Produces<ModelGroupResponse>().RequirePermission(Permission.Read);
        groups.MapPatch("/{groupId:guid}", UpdateGroupAsync).WithName("UpdateModelGroup").Produces<ModelGroupResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("model_group.update", "model_group", "groupId");
        groups.MapDelete("/{groupId:guid}", DeleteGroupAsync).WithName("DeleteModelGroup").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("model_group.delete", "model_group", "groupId");
        groups.MapPost("/{groupId:guid}/members", AddMemberAsync).WithName("AddModelGroupMember").Produces<ModelGroupResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("model_group.member_add", "model_group", "groupId");

        // A member's reference may hold slashes, so the rest of the path is the reference.
        groups.MapDelete("/{groupId:guid}/members/{**model}", RemoveMemberAsync).WithName("RemoveModelGroupMember").Produces<ModelGroupResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("model_group.member_remove", "model_group", "groupId");

        // The workspace's model use (FR-MOD-014), for owners and admins: by day, feature, model and user, or as CSV.
        var usage = endpoints.MapApiGroup("workspaces/{workspaceId}/usage", "Models").Protected();
        usage.MapGet("/", UsageAsync).WithName("GetWorkspaceUsage").Produces<UsageReportResponse>().RequirePermission(Permission.ViewUsage);
        usage.MapGet("/export", ExportUsageAsync).WithName("ExportWorkspaceUsage").Produces<string>(StatusCodes.Status200OK, "text/csv").RequirePermission(Permission.ViewUsage);
    }

    private static UsageReportQuery UsageQuery(string workspaceId, IWorkspaceContext workspace, TimeProvider timeProvider, DateOnly? from, DateOnly? to, string? feature, string? model)
    {
        // The last 30 days unless the request says otherwise.
        var last = to ?? DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        return new UsageReportQuery(workspace.Current ?? WorkspaceId.Parse(workspaceId), from ?? last.AddDays(-29), last, string.IsNullOrWhiteSpace(feature) ? null : feature, string.IsNullOrWhiteSpace(model) ? null : model);
    }

    private static async Task<IResult> UsageAsync(string workspaceId, DateOnly? from, DateOnly? to, string? feature, string? model, IDispatcher dispatcher, IWorkspaceContext workspace, TimeProvider timeProvider, HttpContext context) =>
        (await dispatcher.QueryAsync(UsageQuery(workspaceId, workspace, timeProvider, from, to, feature, model), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ExportUsageAsync(string workspaceId, DateOnly? from, DateOnly? to, string? feature, string? model, IDispatcher dispatcher, IWorkspaceContext workspace, TimeProvider timeProvider, HttpContext context)
    {
        var query = UsageQuery(workspaceId, workspace, timeProvider, from, to, feature, model);
        var report = await dispatcher.QueryAsync(query, context.RequestAborted).ConfigureAwait(false);
        return report.IsFailure
            ? report.Error.ToProblem()
            : Results.File(System.Text.Encoding.UTF8.GetBytes(UsageCsv.Write(report.Value)), "text/csv", $"usage-{query.From:yyyy-MM-dd}-{query.To:yyyy-MM-dd}.csv");
    }

    private static Task<IResult> ChatAsync(PlaygroundChatRequest request, ModelPlayground playground, HttpContext context) =>
        playground.ChatAsync(request, context.RequestAborted);

    private static Task<IResult> EmbedAsync(PlaygroundEmbedRequest request, ModelPlayground playground, HttpContext context) =>
        playground.EmbedAsync(request, context.RequestAborted);

    private static Task<IResult> RerankAsync(PlaygroundRerankRequest request, ModelPlayground playground, HttpContext context) =>
        playground.RerankAsync(request, context.RequestAborted);

    private static async Task<IResult> BalanceAsync(Guid instanceId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new AccountBalanceQuery(Workspace(workspace), instanceId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListGroupsAsync(IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListModelGroupsQuery(Workspace(workspace)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetGroupAsync(Guid groupId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetModelGroupQuery(Workspace(workspace), groupId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateGroupAsync(CreateModelGroupRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new CreateModelGroupCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Created(new Uri($"/api/v1/model-groups/{result.Value.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> UpdateGroupAsync(Guid groupId, UpdateModelGroupRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new UpdateModelGroupCommand(Workspace(workspace), groupId, request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteGroupAsync(Guid groupId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        NoContent(await dispatcher.SendAsync(new DeleteModelGroupCommand(Workspace(workspace), groupId), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> AddMemberAsync(Guid groupId, AddModelGroupMemberRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new AddModelGroupMemberCommand(Workspace(workspace), groupId, request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RemoveMemberAsync(Guid groupId, string model, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new RemoveModelGroupMemberCommand(Workspace(workspace), groupId, Uri.UnescapeDataString(model)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    // The permission filter has resolved the workspace the request acts in before a handler runs.
    private static WorkspaceId Workspace(IWorkspaceContext workspace) =>
        workspace.Current ?? throw new InvalidOperationException("A route that requires a permission runs in a workspace.");

    private static async Task<IResult> ListProvidersAsync(IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListProvidersQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListInstancesAsync(IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListInstancesQuery(Workspace(workspace)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetInstanceAsync(Guid instanceId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetInstanceQuery(Workspace(workspace), instanceId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateInstanceAsync(CreateProviderInstanceRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new CreateInstanceCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Created(new Uri($"/api/v1/provider-instances/{result.Value.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> UpdateInstanceAsync(Guid instanceId, UpdateProviderInstanceRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new UpdateInstanceCommand(Workspace(workspace), instanceId, request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteInstanceAsync(Guid instanceId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        NoContent(await dispatcher.SendAsync(new DeleteInstanceCommand(Workspace(workspace), instanceId), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CheckSavedAsync(Guid instanceId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new CheckSavedConnectionCommand(Workspace(workspace), instanceId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CheckUnsavedAsync(CheckConnectionRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new CheckUnsavedConnectionCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListModelsAsync(Guid instanceId, bool? refresh, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListInstanceModelsQuery(Workspace(workspace), instanceId, refresh ?? false), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> AddManualModelAsync(Guid instanceId, AddManualModelRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new AddManualModelCommand(Workspace(workspace), instanceId, request), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure
            ? result.Error.ToProblem()
            : Results.Created(new Uri($"/api/v1/provider-instances/{instanceId}/models/{Uri.EscapeDataString(result.Value.Name)}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> SetModelEnabledAsync(Guid instanceId, string model, SetModelEnabledRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new SetModelEnabledCommand(Workspace(workspace), instanceId, Uri.UnescapeDataString(model), request.Enabled), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RemoveManualModelAsync(Guid instanceId, string model, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        NoContent(await dispatcher.SendAsync(new RemoveManualModelCommand(Workspace(workspace), instanceId, Uri.UnescapeDataString(model)), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GetDefaultsAsync(IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetDefaultModelsQuery(Workspace(workspace)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SetDefaultAsync(string capability, SetDefaultModelRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new SetDefaultModelCommand(Workspace(workspace), capability, request.Model), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ResetDefaultAsync(string capability, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        NoContent(await dispatcher.SendAsync(new ResetDefaultModelCommand(Workspace(workspace), capability), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ListUsableAsync(string? capability, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListUsableModelsQuery(Workspace(workspace), capability), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static IResult NoContent(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
}
