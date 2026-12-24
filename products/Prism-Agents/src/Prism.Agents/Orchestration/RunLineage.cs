using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Orchestration;

/// <summary>Where a run stands in its tree (design 04, section 10.1; ORC-4 to ORC-6): its root, its parent and the parent's call that started
/// it, its depth, and the tenant and user it inherits. A child has its root's tenant and its parent's user, and so its root's: a child never
/// acts for another tenant or another user than the run that started the tree.</summary>
/// <param name="Tenant">The tree's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Root">The root of the tree; the run itself for a root run.</param>
/// <param name="Parent">The run that started this one; null for a root run.</param>
/// <param name="ParentCallId">The parent's tool call that started this run; null for a root run.</param>
/// <param name="Depth">The level of delegation: 0 for a root run.</param>
/// <param name="User">The end user the tree acts for.</param>
internal sealed record RunLineage(TenantId Tenant, RunId Run, RunId Root, RunId? Parent, string? ParentCallId, int Depth, UserId? User)
{
    /// <summary>Whether the run is the root of its tree.</summary>
    public bool IsRoot => Parent is null;

    /// <summary>The lineage of a run, as its record keeps it.</summary>
    /// <param name="run">The run's record.</param>
    /// <returns>The lineage.</returns>
    public static RunLineage Of(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new RunLineage(run.Tenant, run.Id, run.RootRun, run.ParentRun, run.ParentCallId, run.Depth, run.User);
    }

    /// <summary>The lineage of a child that this run starts with a tool call: the same tenant, root and user, one level deeper.</summary>
    /// <param name="child">The child's identifier, from <see cref="ChildId"/>.</param>
    /// <param name="callId">The call that starts it.</param>
    /// <returns>The child's lineage.</returns>
    public RunLineage Child(RunId child, string callId)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);
        return new RunLineage(Tenant, child, Root, Run, callId, Depth + 1, User);
    }

    /// <summary>The identifier of the child that a parent's call starts, derived from the parent's run, the step and the call (design 04,
    /// section 10.1): a parent step that is replayed finds the child it started, with the child's journal, and never starts a second. The
    /// identifier is a UUID in its lower-case form, from the SHA-256 of the three, with the version 8 of RFC 9562.</summary>
    /// <param name="parent">The parent run.</param>
    /// <param name="step">The parent's step.</param>
    /// <param name="callId">The parent's call.</param>
    /// <returns>The child's identifier.</returns>
    public static RunId ChildId(RunId parent, int step, string callId)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{parent}\n{step}\n{callId}")), hash);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        var hex = Convert.ToHexStringLower(bytes);
        return new RunId($"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}");
    }
}
