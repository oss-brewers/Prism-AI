using System.Globalization;
using System.Text.Json;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>What a node does once its retries are spent (FR-AGT-047).</summary>
public enum ErrorAction
{
    /// <summary>The run fails.</summary>
    Fail = 0,

    /// <summary>The node finishes on its default port with the outputs its policy gives.</summary>
    Default = 1,

    /// <summary>The node finishes on its <c>error</c> port, with the error as its output.</summary>
    Branch = 2,
}

/// <summary>
/// The error policy of a node (FR-AGT-047), read from the <c>onError</c> property of its configuration:
/// <c>{ "retries": 2, "delayMs": 500, "action": "fail" | "default" | "branch", "default": { … } }</c>.
/// </summary>
/// <param name="Retries">How many times the work is tried again after it fails, from 0 to <see cref="MaximumRetries"/>.</param>
/// <param name="Delay">How long to wait before each retry.</param>
/// <param name="Action">What happens when the retries are spent.</param>
/// <param name="DefaultOutputs">The outputs of <see cref="ErrorAction.Default"/>.</param>
public sealed record ErrorPolicy(int Retries = 0, TimeSpan Delay = default, ErrorAction Action = ErrorAction.Fail, JsonElement? DefaultOutputs = null)
{
    /// <summary>The property of a node's configuration that holds its policy.</summary>
    public const string ConfigProperty = "onError";

    /// <summary>The port a node takes under <see cref="ErrorAction.Branch"/>.</summary>
    public const string ErrorPort = "error";

    /// <summary>The most retries a policy may ask for.</summary>
    public const int MaximumRetries = 10;

    /// <summary>The longest delay a policy may ask for.</summary>
    public static TimeSpan MaximumDelay { get; } = TimeSpan.FromMinutes(5);

    /// <summary>No retry, and the run fails.</summary>
    public static ErrorPolicy None { get; } = new();

    /// <summary>The policy of a node's configuration; <see cref="None"/> when it has none.</summary>
    /// <exception cref="FormatException">The policy is malformed.</exception>
    public static ErrorPolicy FromConfig(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(ConfigProperty, out var policy) || policy.ValueKind == JsonValueKind.Null)
        {
            return None;
        }

        var faults = Check(policy);
        if (faults.Count > 0)
        {
            throw new FormatException(string.Join(" ", faults));
        }

        var retries = policy.TryGetProperty("retries", out var count) ? count.GetInt32() : 0;
        var delay = policy.TryGetProperty("delayMs", out var milliseconds) ? TimeSpan.FromMilliseconds(milliseconds.GetInt32()) : TimeSpan.Zero;
        var action = policy.TryGetProperty("action", out var name) ? Parse(name.GetString()) : ErrorAction.Fail;
        JsonElement? outputs = policy.TryGetProperty("default", out var value) ? value.Clone() : null;
        return new ErrorPolicy(retries, delay, action!.Value, outputs);
    }

    /// <summary>The faults of a policy as configured; none when it is well formed.</summary>
    public static IReadOnlyList<string> Check(JsonElement policy)
    {
        var faults = new List<string>();
        if (policy.ValueKind != JsonValueKind.Object)
        {
            return ["The error policy is an object."];
        }

        foreach (var property in policy.EnumerateObject())
        {
            switch (property.Name)
            {
                case "retries" when !(property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var retries) && retries is >= 0 and <= MaximumRetries):
                    faults.Add($"The error policy's retries are a whole number from 0 to {MaximumRetries}.");
                    break;
                case "delayMs" when !(property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var delay) && delay >= 0 && delay <= MaximumDelay.TotalMilliseconds):
                    faults.Add($"The error policy's delay is a whole number of milliseconds from 0 to {MaximumDelay.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)}.");
                    break;
                case "action" when property.Value.ValueKind != JsonValueKind.String || Parse(property.Value.GetString()) is null:
                    faults.Add("The error policy's action is 'fail', 'default' or 'branch'.");
                    break;
                case "default" when property.Value.ValueKind != JsonValueKind.Object:
                    faults.Add("The error policy's default outputs are an object of named values.");
                    break;
                case "retries" or "delayMs" or "action" or "default":
                    break;
                default:
                    faults.Add($"The error policy has no property '{property.Name}'.");
                    break;
            }
        }

        return faults;
    }

    /// <summary>The configuration without its error policy, as the node type's schema and the node itself see it.</summary>
    public static JsonElement WithoutPolicy(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(ConfigProperty, out _))
        {
            return config;
        }

        var rest = config.EnumerateObject().Where(property => property.Name != ConfigProperty).ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        return JsonSerializer.SerializeToElement(rest);
    }

    private static ErrorAction? Parse(string? action) => action switch
    {
        "fail" => ErrorAction.Fail,
        "default" => ErrorAction.Default,
        "branch" => ErrorAction.Branch,
        _ => null,
    };
}

/// <summary>How a node's work ended under its error policy.</summary>
/// <param name="Result">The port to continue on and the outputs to write.</param>
/// <param name="Attempts">How many times the work ran.</param>
/// <param name="Error">The failure the policy handled, or null when the work succeeded.</param>
public sealed record ErrorPolicyOutcome(NodeResult Result, int Attempts, Exception? Error = null)
{
    /// <summary>True when the work failed and the policy chose a port in its place.</summary>
    public bool Handled => Error is not null;
}

/// <summary>
/// Runs a node's work under its error policy: it tries the work again after a failure, waiting the policy's delay on the
/// given clock, up to the policy's retries; then it rethrows, or finishes with the default outputs or on the error port.
/// A cancellation and a run limit are never retried or handled; an effect that may have happened (<see cref="NodeEffects.UncertainCode"/>) is
/// handled but never retried.
/// </summary>
/// <param name="policy">The policy.</param>
/// <param name="timeProvider">The clock the delays are measured on.</param>
public sealed class ErrorPolicyExecutor(ErrorPolicy policy, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Runs the work; it is given the attempt, from 1.</summary>
    /// <exception cref="Exception">The work's last failure, when the policy's action is <see cref="ErrorAction.Fail"/>.</exception>
    public async ValueTask<ErrorPolicyOutcome> ExecuteAsync(Func<int, CancellationToken, ValueTask<NodeResult>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(policy);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new ErrorPolicyOutcome(await work(attempt, cancellationToken).ConfigureAwait(false), attempt);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not RunLimitExceededException)
            {
                // An effect that may have happened is never tried again (T7.5); the action still applies.
                if (attempt <= policy.Retries && NodeExecutor.CodeOf(exception) != NodeEffects.UncertainCode)
                {
                    if (policy.Delay > TimeSpan.Zero)
                    {
                        await Task.Delay(policy.Delay, _time, cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                switch (policy.Action)
                {
                    case ErrorAction.Default:
                        return new ErrorPolicyOutcome(NodeResult.Default with { Outputs = policy.DefaultOutputs }, attempt, exception);
                    case ErrorAction.Branch:
                        var outputs = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                        {
                            ["error"] = new Dictionary<string, object?> { ["code"] = NodeExecutor.CodeOf(exception), ["message"] = exception.Message, ["attempts"] = attempt },
                        });
                        return new ErrorPolicyOutcome(new NodeResult(ErrorPolicy.ErrorPort) { Outputs = outputs }, attempt, exception);
                    default:
                        throw;
                }
            }
        }
    }
}
