using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Gateway;

/// <summary>How the gateway behaves, under <c>Prism:Rag:Models:Gateway</c>.</summary>
internal sealed class GatewayOptions
{
    public const string Section = "Prism:Rag:Models:Gateway";

    /// <summary>
    /// The deployment's switch for recording prompts and completions in telemetry. Content is recorded only where a
    /// workspace has also opted in (design document 07, section 7.2); it is off by default.
    /// </summary>
    public bool CaptureContent { get; init; }

    /// <summary>The most round trips the tool loop makes for one request.</summary>
    public int MaxToolIterations { get; init; } = 10;

    /// <summary>How long an interactive use waits for its instance's rate limit before it fails.</summary>
    public TimeSpan InteractiveMaxWait { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How many usage records wait for the sink before the oldest are dropped.</summary>
    public int UsageCapacity { get; init; } = 10_000;

    /// <summary>How many usage records are written in one batch.</summary>
    public int UsageBatchSize { get; init; } = 100;

    /// <summary>How long a usage record waits for its batch to fill before the batch is written.</summary>
    public TimeSpan UsageFlushInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How many times a batch the sink refused is tried again before it is dropped.</summary>
    public int UsageSinkRetries { get; init; } = 3;

    /// <summary>How many batches of one embedding request run at once.</summary>
    public int EmbeddingConcurrency { get; init; } = 4;
}

/// <summary>Stops the host at start-up when a gateway option is out of range.</summary>
internal sealed class GatewayOptionsValidator : IValidateOptions<GatewayOptions>
{
    public ValidateOptionsResult Validate(string? name, GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        Check(options.MaxToolIterations is >= 1 and <= 100, "MaxToolIterations must be from 1 to 100.");
        Check(options.InteractiveMaxWait >= TimeSpan.Zero, "InteractiveMaxWait cannot be negative.");
        Check(options.UsageCapacity >= 1, "UsageCapacity must be at least 1.");
        Check(options.UsageBatchSize >= 1, "UsageBatchSize must be at least 1.");
        Check(options.UsageFlushInterval > TimeSpan.Zero, "UsageFlushInterval must be longer than zero.");
        Check(options.UsageSinkRetries >= 0, "UsageSinkRetries cannot be negative.");
        Check(options.EmbeddingConcurrency >= 1, "EmbeddingConcurrency must be at least 1.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);

        void Check(bool valid, string failure)
        {
            if (!valid)
            {
                failures.Add($"{GatewayOptions.Section}: {failure}");
            }
        }
    }
}

/// <summary>Who makes a model call, for what, and with which model: what the metering records and the limits apply to.</summary>
/// <param name="Workspace">The workspace the call is made in.</param>
/// <param name="User">The user it is made for, when there is one.</param>
/// <param name="Model">The model, as it was resolved.</param>
/// <param name="Instance">The provider instance's id.</param>
/// <param name="Descriptor">What the model is and can do.</param>
/// <param name="Use">The feature and resource it is used for, and its lane.</param>
internal sealed record ModelCallContext(WorkspaceId Workspace, UserId? User, ModelRef Model, Guid Instance, ModelDescriptor Descriptor, ModelUse Use);

/// <summary>
/// The tokens of a text, for rate limiting and batching before the provider counts them: by the model's counter where
/// the pipeline has one (WP-2.4), otherwise a cautious estimate of a token for every three characters, rounded up.
/// </summary>
internal static class TokenEstimate
{
    public static int Of(string? text) => string.IsNullOrEmpty(text) ? 0 : (text.Length + 2) / 3;

    public static int Of(IEnumerable<ChatMessage> messages) => messages.Sum(message => Of(message.Text) + 4);

    public static int Of(string? text, ITokenCounter? counter) => counter is null ? Of(text) : counter.Count(text ?? string.Empty);

    public static int Of(IEnumerable<ChatMessage> messages, ITokenCounter? counter) => counter is null ? Of(messages) : counter.Count(messages);
}

/// <summary>
/// Whether a model call's content is recorded in its span (design document 07, section 7.2): only when the deployment
/// allows it (<see cref="GatewayOptions.CaptureContent"/>) and the workspace has opted in (<see cref="WorkspaceOptIn"/>).
/// What is recorded is what is sent, after redaction.
/// </summary>
internal sealed class TelemetryContentPolicy(IOptions<GatewayOptions> options, ISettings settings)
{
    /// <summary>The workspace's opt-in to recording model content in telemetry, for debugging.</summary>
    public static readonly SettingKey<bool> WorkspaceOptIn = new(
        "telemetry.capture_model_content",
        false,
        SettingScope.Workspace,
        "Records the prompts and completions of the workspace's model calls in telemetry, after redaction, where the deployment allows it.");

    public async ValueTask<bool> CaptureAsync(WorkspaceId workspace, CancellationToken cancellationToken) =>
        options.Value.CaptureContent && await settings.GetAsync(WorkspaceOptIn, workspace, cancellationToken).ConfigureAwait(false);
}
