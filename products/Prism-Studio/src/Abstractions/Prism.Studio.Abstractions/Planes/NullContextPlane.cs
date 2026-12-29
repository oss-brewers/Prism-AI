using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Planes;

/// <summary>The context plane of a deployment without Prism-RAG (L06, section 7; STU-CTX-1): not available, no bindings, and every other
/// member the error <c>studio.context.not_installed</c>. Its health is reachable, so that the absence of an optional component never makes a
/// host unready.</summary>
public sealed class NullContextPlane : IContextPlane
{
    /// <summary>The one instance.</summary>
    public static NullContextPlane Instance { get; } = new();

    /// <inheritdoc />
    public string Component => "prism-rag";

    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) =>
        ValueTask.FromResult(new PlaneHealth(Reachable: true, Version: null, Supported: true) { Detail = "Prism-RAG is not installed." });

    /// <inheritdoc />
    public IReadOnlyList<string> Bindings(WorkspaceId workspace) => [];

    private static PlaneException NotInstalled() =>
        new(StudioErrors.Create(StudioErrors.ContextNotInstalled, "This deployment has no context layer: Prism-RAG is not installed."));

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ContextRetrieval> RetrieveAsync(Principal by, string binding, ContextRetrievalRequest request, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ContextMemoryItem>> SearchMemoryAsync(Principal by, string binding, string memory, ContextMemoryQuery query, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, string? idempotencyKey, CancellationToken ct) =>
        throw NotInstalled();

    /// <inheritdoc />
    public IAsyncEnumerable<ContextAnswerEvent> AnswerAsync(Principal by, string binding, ContextAnswerRequest request, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct) => throw NotInstalled();

    /// <inheritdoc />
    public ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct) => throw NotInstalled();
}
