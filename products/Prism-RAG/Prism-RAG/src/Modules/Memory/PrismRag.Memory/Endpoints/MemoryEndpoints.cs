using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Memory.Endpoints;

/// <summary>
/// The Memory module's routes (FR-MEM-001, FR-MEM-006, FR-MEM-008): memories, their messages and their items. Every member
/// reads and searches the memories they can see; editors and above create memories; a memory's settings, messages and
/// items are changed by its owner, or by editors and above when it is shared; deleting it or changing its sharing is its
/// owner's or the workspace's owners' and admins'. A key reads and writes messages with <c>agents:run</c> and changes a
/// memory with <c>admin</c>, as for agents.
/// </summary>
internal sealed class MemoryEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read and search memories, and to write messages to them.</summary>
    public const string UseScope = "agents:run";

    /// <summary>The scope a key needs to create, change and delete memories and their items.</summary>
    public const string ManageScope = "admin";

    private const string Kind = MemoryResources.Memory;

    private const string RouteValue = MemoryResources.RouteValue;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var memories = endpoints.MapApiGroup("memories", "Memory").Protected();
        memories.MapDelete("/users/{subject}", ForgetUserAsync).WithName("ForgetMemoryUser").WithSummary("Forgets an end user across every memory of the tenant: their messages and items, and their messages among other users' sources. The user themselves, or a tenant administrator.")
            .Produces<UserForgetReport>().RequirePermission(Permission.Read, UseScope);
        memories.MapGet("/", ListAsync).WithName("ListMemories").Produces<IReadOnlyList<MemoryDto>>().RequirePermission(Permission.Read, UseScope);
        memories.MapPost("/", CreateAsync).WithName("CreateMemory").Produces<MemoryDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Create, ManageScope).RequireQuota(PrismRag.Abstractions.Operations.QuotaAdmissionPoint.MemoryCreate).Audited("memory.create");
        memories.MapGet("/{memoryId:guid}", GetAsync).WithName("GetMemory").Produces<MemoryDto>().RequirePermission(Permission.Read, UseScope, Kind);
        memories.MapPut("/{memoryId:guid}", UpdateAsync).WithName("UpdateMemory").Produces<MemoryDto>()
            .RequirePermission(Permission.Edit, ManageScope, Kind).Audited("memory.update", Kind, RouteValue);
        memories.MapDelete("/{memoryId:guid}", DeleteAsync).WithName("DeleteMemory").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, ManageScope, Kind).Audited("memory.delete", Kind, RouteValue);

        memories.MapGet("/{memoryId:guid}/messages", MessagesAsync).WithName("ListMemoryMessages").Produces<Page<MemoryMessageDto>>().RequirePermission(Permission.Read, UseScope, Kind);
        memories.MapPost("/{memoryId:guid}/messages", WriteAsync).WithName("WriteMemoryMessages").Produces<MemoryWriteReceipt>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Edit, UseScope, Kind);

        memories.MapGet("/{memoryId:guid}/items", ItemsAsync).WithName("ListMemoryItems").Produces<Page<MemoryItemDto>>().RequirePermission(Permission.Read, UseScope, Kind);
        memories.MapPost("/{memoryId:guid}/items/search", SearchAsync).WithName("SearchMemoryItems").Produces<IReadOnlyList<MemoryItemDto>>().RequirePermission(Permission.Read, UseScope, Kind);
        memories.MapPatch("/{memoryId:guid}/items/{itemId:guid}", UpdateItemAsync).WithName("UpdateMemoryItem").Produces<MemoryItemDto>()
            .RequirePermission(Permission.Edit, ManageScope, Kind).Audited("memory.item_update", Kind, RouteValue);
        memories.MapPost("/{memoryId:guid}/items/{itemId:guid}/forget", ForgetAsync).WithName("ForgetMemoryItem").Produces<MemoryItemDto>()
            .RequirePermission(Permission.Edit, ManageScope, Kind).Audited("memory.item_forget", Kind, RouteValue);
        memories.MapDelete("/{memoryId:guid}/items/{itemId:guid}", DeleteItemAsync).WithName("DeleteMemoryItem").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, ManageScope, Kind).Audited("memory.item_delete", Kind, RouteValue);
        memories.MapGet("/{memoryId:guid}/items/{itemId:guid}/source", SourceAsync).WithName("GetMemoryItemSource").Produces<MemoryItemSourceDto>().RequirePermission(Permission.Read, UseScope, Kind);
    }

    private static async Task<IResult> ListAsync(Memories memories, HttpContext context) =>
        (await memories.ListAsync(context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(MemoryRequest request, Memories memories, HttpContext context)
    {
        var result = await memories.CreateAsync(request, context.RequestAborted).ConfigureAwait(false);
        return result.Match(memory => Results.Created(new Uri($"/rag/v1/memories/{memory.Id}", UriKind.Relative), memory), error => error.ToProblem());
    }

    private static async Task<IResult> GetAsync(Guid memoryId, Memories memories, HttpContext context) =>
        (await memories.GetAsync(memoryId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateAsync(Guid memoryId, MemoryRequest request, Memories memories, HttpContext context) =>
        (await memories.UpdateAsync(memoryId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAsync(Guid memoryId, Memories memories, HttpContext context)
    {
        var result = await memories.DeleteAsync(memoryId, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
    }

    private static async Task<IResult> MessagesAsync(Guid memoryId, PageRequest page, Memories memories, HttpContext context) =>
        (await memories.MessagesAsync(memoryId, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> WriteAsync(Guid memoryId, WriteMemoryRequest request, Memories memories, HttpContext context)
    {
        var result = await memories.WriteAsync(memoryId, request, context.RequestAborted).ConfigureAwait(false);
        return result.Match(receipt => Results.Accepted(value: receipt), error => error.ToProblem());
    }

    private static async Task<IResult> ItemsAsync(Guid memoryId, PageRequest page, string? type, bool? forgotten, Memories memories, HttpContext context) =>
        (await memories.ItemsAsync(memoryId, type, forgotten, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SearchAsync(Guid memoryId, MemorySearchRequest request, Memories memories, HttpContext context) =>
        (await memories.SearchAsync(memoryId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateItemAsync(Guid memoryId, Guid itemId, UpdateMemoryItemRequest request, Memories memories, HttpContext context) =>
        (await memories.UpdateItemAsync(memoryId, itemId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ForgetAsync(Guid memoryId, Guid itemId, Memories memories, HttpContext context) =>
        (await memories.UpdateItemAsync(memoryId, itemId, new UpdateMemoryItemRequest(Forgotten: true), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteItemAsync(Guid memoryId, Guid itemId, Memories memories, HttpContext context)
    {
        var result = await memories.DeleteItemAsync(memoryId, itemId, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
    }

    private static async Task<IResult> SourceAsync(Guid memoryId, Guid itemId, Memories memories, HttpContext context) =>
        (await memories.SourceAsync(memoryId, itemId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ForgetUserAsync(string subject, IMemoryService memories, HttpContext context) =>
        (await memories.ForgetUserAsync(Uri.UnescapeDataString(subject ?? string.Empty), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
