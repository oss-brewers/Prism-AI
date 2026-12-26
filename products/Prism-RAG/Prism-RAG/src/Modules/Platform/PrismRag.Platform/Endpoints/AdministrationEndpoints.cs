using PrismRag.Abstractions.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Platform.Administration;
using PrismRag.SharedKernel;

namespace PrismRag.Platform.Endpoints;

/// <summary>The dead letters of the job queue, as the administration console lists them.</summary>
/// <param name="Supported">False when the selected queue keeps no dead letters an operator can reach.</param>
/// <param name="Items">The dead letters, newest first.</param>
/// <param name="NextCursor">What to pass as <c>after</c> for the next page; null on the last.</param>
internal sealed record DeadLetterPage(bool Supported, IReadOnlyList<DeadLetterResponse> Items, string? NextCursor);

/// <summary>One dead letter, with its error and a summary of its payload (FR-ADM-002, NFR-AVAIL-009).</summary>
/// <param name="Id">Its id, which re-driving or discarding it names.</param>
/// <param name="Queue">The queue it was in.</param>
/// <param name="JobType">The kind of job.</param>
/// <param name="JobId">The id of the job's record.</param>
/// <param name="Workspace">The workspace it belongs to, when it belongs to one.</param>
/// <param name="Attempts">How many times it was tried.</param>
/// <param name="Error">Why it was set aside.</param>
/// <param name="PayloadSummary">What it was about: its routing values, the trace context left out, shortened; for an unreadable payload, <see cref="AdministrationEndpoints.UnreadableSummary"/>.</param>
/// <param name="EnqueuedAt">When it was first enqueued.</param>
/// <param name="DeadAt">When it was set aside.</param>
/// <param name="PayloadUnreadable">True when its stored payload is not a job envelope: the queue, job type, job id and workspace come from what the queue keeps beside it, and a re-drive would only set it aside again.</param>
internal sealed record DeadLetterResponse(string Id, string Queue, string JobType, string JobId, string? Workspace, int Attempts, string Error, string PayloadSummary, DateTimeOffset EnqueuedAt, DateTimeOffset DeadAt, bool PayloadUnreadable);

/// <summary>
/// The platform administration routes of the Platform module (FR-ADM-002, 003, 005, NFR-AVAIL-009): the system status,
/// the plugin inventory, the dead letters of the job queue and the rotation of the secret store's keys, for platform administrators only.
/// </summary>
internal static class AdministrationEndpoints
{
    /// <summary>The longest error and payload summary a dead letter shows.</summary>
    public const int SummaryLength = 500;

    /// <summary>The payload summary of a dead letter whose payload is not a job envelope.</summary>
    public const string UnreadableSummary = "unreadable payload";

    public static IEndpointRouteBuilder MapAdministration(this IEndpointRouteBuilder endpoints)
    {
        var status = endpoints.MapApiGroup("admin/status", "Administration").Protected();
        status.MapGet("/", GetStatusAsync).WithName("GetSystemStatus").Produces<SystemStatusResponse>()
            .RequirePlatformAdmin("The health of the deployment's dependencies, its hosts, queues and work in flight.");

        var plugins = endpoints.MapApiGroup("admin/plugins", "Administration").Protected();
        plugins.MapGet("/", ListPlugins).WithName("ListPlugins").Produces<IReadOnlyList<PluginInventoryEntry>>()
            .RequirePlatformAdmin("The plugins of the host, with their health and the state of their settings.");

        var jobs = endpoints.MapApiGroup("admin/jobs", "Administration").Protected();
        jobs.MapGet("/dead-letters", ListDeadLettersAsync).WithName("ListDeadLetters").Produces<DeadLetterPage>()
            .RequirePlatformAdmin("The jobs the queue gave up on, with their errors.");
        jobs.MapPost("/dead-letters/{deadLetterId}/redrive", RedriveAsync).WithName("RedriveDeadLetter").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Puts a job the queue gave up on back on its queue.").Audited("job.redrive", "dead_letter", "deadLetterId");
        jobs.MapDelete("/dead-letters/{deadLetterId}", DiscardAsync).WithName("DiscardDeadLetter").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Removes a job the queue gave up on for good.").Audited("job.discard", "dead_letter", "deadLetterId");

        // The secret store's keys (design document 07, section 4): a new key at once, every stored secret encrypted again with it (WP-9.4).
        var secrets = endpoints.MapApiGroup("admin/secrets", "Administration").Protected();
        secrets.MapPost("/rotate", RotateSecretsAsync).WithName("RotateSecretKeys").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Rotates the keys of the secret store and encrypts every stored secret again with the new one.").Audited("secrets.rotate");
        return endpoints;
    }

    private static async Task<IResult> GetStatusAsync(SystemStatusService status, HttpContext context) =>
        Results.Ok(await status.GetAsync(context.RequestAborted).ConfigureAwait(false));

    private static IResult ListPlugins(PluginInventory inventory) => Results.Ok(inventory.List());

    private static async Task<IResult> RotateSecretsAsync(ISecretStore secrets, HttpContext context)
    {
        await secrets.RotateKeysAsync(context.RequestAborted).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> ListDeadLettersAsync(HttpContext context, string? queue = null, string? after = null, int limit = 50)
    {
        if (SystemStatusService.SelectedQueue(context.RequestServices) is not IDeadLetterQueue letters)
        {
            return Results.Ok(new DeadLetterPage(false, [], null));
        }

        var size = Math.Clamp(limit, 1, 200);
        var page = await letters.ListDeadLettersAsync(string.IsNullOrWhiteSpace(queue) ? null : queue, after, size, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new DeadLetterPage(true, [.. page.Select(Response)], page.Count == size ? page[^1].Id : null));
    }

    private static async Task<IResult> RedriveAsync(string deadLetterId, HttpContext context) =>
        SystemStatusService.SelectedQueue(context.RequestServices) is IDeadLetterQueue letters
        && await letters.RedriveAsync(deadLetterId, context.RequestAborted).ConfigureAwait(false) is not null
            ? Results.NoContent()
            : NotFound();

    private static async Task<IResult> DiscardAsync(string deadLetterId, HttpContext context) =>
        SystemStatusService.SelectedQueue(context.RequestServices) is IDeadLetterQueue letters
        && await letters.DiscardAsync(deadLetterId, context.RequestAborted).ConfigureAwait(false)
            ? Results.NoContent()
            : NotFound();

    private static IResult NotFound() =>
        Error.NotFound(AdministrationErrorCodes.DeadLetterNotFound, "There is no dead letter with this id.").ToProblem();

    /// <summary>A dead letter as the console shows it: the error and the routing values, shortened.</summary>
    internal static DeadLetterResponse Response(DeadLetter letter)
    {
        ArgumentNullException.ThrowIfNull(letter);
        var routing = letter.Job.Routing
            .Where(entry => entry.Key != JobRouting.TraceParent)
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}={entry.Value}");
        return new DeadLetterResponse(
            letter.Id,
            letter.Job.Queue,
            letter.Job.JobType,
            letter.Job.JobId,
            letter.Job.Workspace?.ToString(),
            letter.Attempts,
            Shorten(letter.Reason),
            letter.PayloadUnreadable ? UnreadableSummary : Shorten(string.Join(", ", routing)),
            letter.EnqueuedAt,
            letter.DeadAt,
            letter.PayloadUnreadable);
    }

    private static string Shorten(string text) => text.Length <= SummaryLength ? text : string.Concat(text.AsSpan(0, SummaryLength - 1), "…");
}
