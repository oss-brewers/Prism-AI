using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>What the tests of WP-1.8 and WP-1.9 share: the in-process host of a rig, its states, and waiting with a real-time limit.</summary>
internal static class Hosts
{
    public static InProcessRunHost InProcess(this Rig rig) => (InProcessRunHost)rig.Host.Services.GetRequiredService<IRunHost>();

    public static IRunHost RunHost(this Rig rig) => rig.Host.Services.GetRequiredService<IRunHost>();

    public static async Task<RunHostState> StateAsync(this Rig rig, RunHandle handle, Func<RunHostState, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        RunHostState? last = null;
        try
        {
            while (true)
            {
                if ((last = await rig.RunHost().GetStateAsync(handle.Tenant, handle.Id, patience.Token)) is { } state && until(state))
                {
                    return state;
                }

                await Task.Delay(5, patience.Token);
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            var record = await rig.Runs.GetAsync(handle.Tenant, handle.Id, Ct);
            throw new TimeoutException($"The run '{handle.Id}' did not reach the state waited for within 20 seconds: the host's state is {last?.Status.ToString() ?? "unknown"} "
                + $"with {last?.Pending.Count ?? 0} request(s); its record is {record?.Status} ({record?.EndReason}, {record?.Error?.Code}: {record?.Error?.Message}).");
        }
    }

    public static Task<RunHostState> StatusAsync(this Rig rig, RunHandle handle, RunStatus status) => rig.StateAsync(handle, s => s.Status == status);

    public static async Task<RunRecord> RecordAsync(this Rig rig, RunHandle handle) => (await rig.Runs.GetAsync(handle.Tenant, handle.Id, Ct))!;

    /// <summary>The run's record once it shows a status: the host sets its own status first and projects it onto the record after (ADR-018), so
    /// a record read just after the host's state may still lag it.</summary>
    public static async Task<RunRecord> RecordAsync(this Rig rig, RunHandle handle, RunStatus status)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var record = (await rig.Runs.GetAsync(handle.Tenant, handle.Id, patience.Token))!;
            if (record.Status == status)
            {
                return record;
            }

            await Task.Delay(5, patience.Token);
        }
    }

    public static RunRequest Request(string text = "Where is my order 42?") => new() { Agent = "support", Input = [Steppers.Ask(text)] };

    public static async Task<List<T>> CollectAsync<T>(this IAsyncEnumerable<T> items, CancellationToken ct = default)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct == default ? Ct : ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        var list = new List<T>();
        await foreach (var item in items.WithCancellation(patience.Token))
        {
            list.Add(item);
        }

        return list;
    }
}
