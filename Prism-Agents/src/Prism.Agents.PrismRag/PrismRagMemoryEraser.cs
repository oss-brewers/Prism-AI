using Prism.Agents.Memory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.PrismRag;

/// <summary>Deletes what Prism-RAG's memories hold of a user or of a tenant (design 07, sections 6.7 and 7; MEM-6), registered by
/// <c>AddPrismRag</c> as an <see cref="IUserDataEraser"/>, so that <c>ITenantAdministration.DeleteUserMemoryAsync</c> and the deletion of a tenant
/// reach it. It acts as the tenant, with its API key, since an erasure belongs to no run. Prism-RAG has no route that deletes a user's items at
/// once, so it reads every memory of the workspace and deletes each item about the user (an interim measure: STATUS.md, section 2,
/// <c>RAG-FORGET</c>). A tenant with no connection holds nothing there; one with a connection and no credential cannot be erased, and the erasure
/// fails rather than reporting success.</summary>
public sealed class PrismRagMemoryEraser : IUserDataEraser
{
    // The most pages of items read from one memory in one erasure.
    private const int MaxPages = 1_000;

    private readonly PrismRagRuntime _runtime;

    internal PrismRagMemoryEraser(PrismRagRuntime runtime) => _runtime = runtime;

    /// <inheritdoc />
    public ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct) =>
        EraseWhereAsync(tenant, item => string.Equals(item.EndUser, user.Value, StringComparison.Ordinal), ct);

    /// <inheritdoc />
    /// <remarks>Deletes every item that a run of an agent wrote, which carries the agent; what Prism-RAG's own users wrote stays with its
    /// workspace.</remarks>
    public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct) => EraseWhereAsync(tenant, item => item.AgentId is not null, ct);

    private async ValueTask EraseWhereAsync(TenantId tenant, Func<MemoryItemRow, bool> match, CancellationToken ct)
    {
        if (await _runtime.ConnectionAsync(tenant, ct) is not { } connection)
        {
            return;
        }

        using var call = await _runtime.OpenAsTenantAsync(connection, ct);
        foreach (var memory in await call.Api.ListMemoriesAsync(ct))
        {
            var doomed = new List<Guid>();
            string? cursor = null;
            for (var page = 0; page < MaxPages; page++)
            {
                var items = await call.Api.ListMemoryItemsAsync(memory.Id, cursor, ct);
                doomed.AddRange(items.Items.Where(match).Select(i => i.Id));
                if ((cursor = items.NextCursor) is null)
                {
                    break;
                }
            }

            foreach (var item in doomed)
            {
                await call.Api.DeleteMemoryItemAsync(memory.Id, item, ct);
            }
        }
    }
}
