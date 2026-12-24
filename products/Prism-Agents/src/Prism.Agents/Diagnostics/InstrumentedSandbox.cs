using System.Diagnostics;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>A sandbox as the policy hands it out (design 11, sections 2 and 3; WP-8.1): each execution has the span
/// <c>prism.agents.sandbox.execute</c>, with the provider, the isolation level as established and the exit status, and is counted with its
/// outcome and duration. The program, its input and its output never reach the span. Everything else is the sandbox's own.</summary>
/// <param name="inner">The provider's sandbox.</param>
/// <param name="provider">The provider's id.</param>
/// <param name="tenant">The tenant the sandbox belongs to.</param>
/// <param name="metrics">The host's metrics.</param>
/// <param name="time">The host's clock.</param>
internal sealed class InstrumentedSandbox(ISandbox inner, string provider, TenantId tenant, AgentMetrics metrics, TimeProvider time) : ISandbox
{
    /// <summary>The provider's sandbox.</summary>
    public ISandbox Inner => inner;

    public string Id => inner.Id;

    public SandboxIsolation Isolation => inner.Isolation;

    public string ImageDigest => inner.ImageDigest;

    public bool IsNew => inner.IsNew;

    public ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct) => inner.CopyInAsync(name, content, length, ct);

    public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        using var span = AgentSpans.Source.StartActivity(Spans.SandboxExecute, ActivityKind.Internal);
        span?.SetTag(Attributes.TenantId, tenant.Value);
        span?.SetTag(Attributes.SandboxProvider, provider);
        span?.SetTag(Attributes.SandboxIsolation, Isolation.ToString());
        var started = time.GetTimestamp();
        var outcome = "failed";
        try
        {
            var execution = await inner.ExecuteAsync(request, ct);
            outcome = execution.TimedOut ? "timed_out" : execution.ExitCode == 0 ? "succeeded" : "failed";
            span?.SetTag(Attributes.SandboxExitCode, execution.ExitCode);
            span?.SetTag(Attributes.SandboxOutcome, outcome);
            if (outcome != "succeeded")
            {
                span?.SetStatus(ActivityStatusCode.Error, outcome);
            }

            return execution;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentSpans.Fail(span, (exception as AgentException)?.Error.Code ?? AgentErrorCodes.SandboxUnavailable, exception.GetType().Name);
            throw;
        }
        finally
        {
            metrics.SandboxExecuted(tenant, provider, Isolation.ToString(), outcome, time.GetElapsedTime(started));
        }
    }

    public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct) => inner.ListOutputAsync(ct);

    public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct) => inner.CopyOutAsync(name, ct);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
