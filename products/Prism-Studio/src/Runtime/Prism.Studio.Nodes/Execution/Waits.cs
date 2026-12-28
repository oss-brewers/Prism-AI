using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// What a node that waits for something outside its run asks on its port <c>wait:&lt;node&gt;</c>, and what the runtime answers (T7.3; L05,
/// section 4.1). The question's data is <c>{ wait, … }</c>: <c>child</c> with the child's <c>instance</c>; <c>children</c> with the
/// <c>instances</c> of an iteration's items that run; <c>timer</c> with <c>due</c>; <c>event</c> with <c>topic</c>, <c>correlationKey</c> and
/// <c>expires</c>. The instance parks on the port without a lease, as on any request of Prism AI Workflow, until the runtime answers:
/// <c>{ status, result, reason }</c> for a child; <c>{ ended: [{ instance, status, result, reason }] }</c> for children, once one or more of
/// them have ended; <c>{ firedAt }</c> for a timer; and <c>{ event }</c> or <c>{ timeout: true }</c> for an event.
/// </summary>
public static class NodeWaits
{
    /// <summary>A child flow's end.</summary>
    public const string Child = "child";

    /// <summary>The end of one or more of the child flows of an iteration's items.</summary>
    public const string Children = "children";

    /// <summary>A time.</summary>
    public const string Timer = "timer";

    /// <summary>An event of a topic.</summary>
    public const string Event = "event";

    /// <summary>The code of a node whose child flow did not complete.</summary>
    public const string ChildFailedCode = "subflow.failed";

    /// <summary>The kind of wait a question asks for; null for a question that is not a wait's.</summary>
    public static string? KindOf(JsonElement question) =>
        Data(question) is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty("wait", out var wait) && wait.ValueKind == JsonValueKind.String ? wait.GetString() : null;

    /// <summary>The data of a node's question <c>{ kind, nodeId, data }</c>.</summary>
    public static JsonElement Data(JsonElement question) =>
        question.ValueKind == JsonValueKind.Object && question.TryGetProperty("data", out var data) ? data : default;

    /// <summary>The node a question is from.</summary>
    public static string? NodeOf(JsonElement question) =>
        question.ValueKind == JsonValueKind.Object && question.TryGetProperty("nodeId", out var node) && node.ValueKind == JsonValueKind.String ? node.GetString() : null;

    /// <summary>A text property of a wait's data.</summary>
    public static string? Text(JsonElement data, string property) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The texts of an array property of a wait's data; none when it is not one.</summary>
    public static IReadOnlyList<string> Texts(JsonElement data, string property) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : [];

    /// <summary>A time property of a wait's data.</summary>
    public static DateTimeOffset? Time(JsonElement data, string property) =>
        Text(data, property) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;

    /// <summary>The idempotency key of a node's child in a step: <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;</c>, or a digest of it past 128 characters.</summary>
    public static string ChildKey(RunId run, string nodeId, int step, int? index = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var key = string.Create(CultureInfo.InvariantCulture, $"{run.Value}/{nodeId}/{step}{(index is { } i ? "/" + i.ToString(CultureInfo.InvariantCulture) : string.Empty)}");
        return key.Length <= 128 ? key : "child_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
    }
}

/// <summary>Starts a flow as the child of a node, once for its key, in a host of Prism AI Workflow (T7.3).</summary>
public interface ISubflowLauncher
{
    /// <summary>Starts the child; the instance it started, or the one an earlier start with the same key did.</summary>
    /// <exception cref="NodeFailedException">The flow is not known or refuses the input.</exception>
    ValueTask<string> StartAsync(RunActivationContext parent, ArtefactRef flow, JsonElement input, string key, CancellationToken cancellationToken);
}

/// <summary>Schedules the time a node waits for: the runtime answers the node's wait when it comes (T7.3; STU-DEP-1).</summary>
public interface INodeTimers
{
    /// <summary>Schedules a node's timer for its step; scheduling the same step again changes nothing.</summary>
    ValueTask ScheduleAsync(RunActivationContext run, string nodeId, int step, DateTimeOffset due, CancellationToken cancellationToken);
}

/// <summary>The run limits of a flow plan, over the deployment's (L05, section 9).</summary>
public static class FlowLimits
{
    /// <summary>The limits a run of a plan runs under: the plan's where it sets them, the deployment's otherwise.</summary>
    public static RunLimits Of(LimitSettings? plan, RunLimits? deployment = null)
    {
        var limits = deployment ?? new RunLimits();
        if (plan is null)
        {
            return limits;
        }

        return limits with
        {
            MaximumSteps = plan.MaxSteps ?? limits.MaximumSteps,
            MaximumTokens = plan.MaxTokens ?? limits.MaximumTokens,
            MaximumCost = plan.MaxCost ?? limits.MaximumCost,
            MaximumDepth = plan.MaxDepth ?? limits.MaximumDepth,
        };
    }

    /// <summary>The depth of a child a node starts: its run's and one (L05, section 9).</summary>
    /// <exception cref="RunLimitExceededException">The child would be deeper than the limit: <c>run.depth_limit</c>.</exception>
    public static int ChildDepth(RunActivationContext? run, RunLimits limits, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var depth = (run?.Depth ?? 0) + 1;
        if (depth > limits.MaximumDepth)
        {
            throw new RunLimitExceededException(RunLimits.DepthLimitCode,
                $"The node '{nodeId}' would start a child at depth {depth}, deeper than the run's limit of {limits.MaximumDepth}.");
        }

        return depth;
    }
}
