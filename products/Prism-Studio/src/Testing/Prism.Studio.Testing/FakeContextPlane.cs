using Prism.Studio.Canvas.Validation;
using Prism.Studio.Planes;
using Prism.Studio.Plans;

namespace Prism.Studio.Testing;

/// <summary>A context plane in memory, for the tests of a deployment that has Prism-RAG: the bindings of each workspace, a catalogue, and the
/// calls it was given. It answers what the test sets; the null plane stands for a deployment without Prism-RAG.</summary>
public sealed class FakeContextPlane : FakePlane, IContextPlane
{
    private readonly Dictionary<WorkspaceId, List<string>> _bindings = [];
    private readonly List<(string Member, Principal By, string Binding)> _calls = [];
    private readonly HashSet<(WorkspaceId Workspace, string Binding)> _tenants = [];

    /// <inheritdoc />
    public override string Component => "prism-rag";

    /// <summary>The catalogue every binding answers.</summary>
    public ContextCatalogue Catalogue { get; set; } = new();

    /// <summary>The findings template validation answers.</summary>
    public IReadOnlyList<Finding> Findings { get; set; } = [];

    /// <summary>What a template's trial answers, from its request; no stage when unset.</summary>
    public Func<TemplateTestRequest, TemplateTestResult>? TestResult { get; set; }

    /// <summary>The trials asked for, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<TemplateTestRequest> Tests { get; } = new();

    /// <summary>The calls made: the member, the principal and the binding.</summary>
    public IReadOnlyList<(string Member, Principal By, string Binding)> Calls
    {
        get
        {
            lock (Gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>The tenants each binding holds: made by <see cref="EnsureTenantAsync"/>, removed by <see cref="EraseTenantAsync"/>.</summary>
    public IReadOnlyList<(WorkspaceId Workspace, string Binding)> Tenants
    {
        get
        {
            lock (Gate)
            {
                return [.. _tenants];
            }
        }
    }

    /// <summary>Gives a workspace a binding.</summary>
    public FakeContextPlane Bind(WorkspaceId workspace, string binding)
    {
        lock (Gate)
        {
            if (!_bindings.TryGetValue(workspace, out var bindings))
            {
                _bindings[workspace] = bindings = [];
            }

            bindings.Add(binding);
        }

        return this;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Bindings(WorkspaceId workspace)
    {
        lock (Gate)
        {
            return _bindings.TryGetValue(workspace, out var bindings) ? [.. bindings] : [];
        }
    }

    private void Call(string member, Principal by, string binding)
    {
        Enter(by, null);
        lock (Gate)
        {
            if (!(_bindings.GetValueOrDefault(by.Workspace)?.Contains(binding) ?? false))
            {
                throw NotFound("context binding");
            }

            _calls.Add((member, by, binding));
        }
    }

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct)
    {
        Call(nameof(CheckBindingAsync), by, binding);
        return ValueTask.FromResult(Health);
    }

    /// <inheritdoc />
    public ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct)
    {
        Call(nameof(GetCatalogueAsync), by, binding);
        return ValueTask.FromResult(Catalogue);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct)
    {
        Call(nameof(ValidateTemplatesAsync), by, binding);
        return ValueTask.FromResult(Findings);
    }

    /// <inheritdoc />
    public ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct)
    {
        Call(nameof(TestTemplateAsync), by, binding);
        if (request is not null)
        {
            Tests.Enqueue(request);
        }

        return ValueTask.FromResult(TestResult?.Invoke(request!) ?? new TemplateTestResult([]));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TemplateIdentity>> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct)
    {
        Call(nameof(PublishAsync), by, binding);
        return ValueTask.FromResult<IReadOnlyList<TemplateIdentity>>([]);
    }

    /// <inheritdoc />
    public ValueTask ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct)
    {
        Call(nameof(ActivateAsync), by, binding);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct)
    {
        Call(nameof(AttributeCitationsAsync), by, binding);
        return ValueTask.FromResult(new CitationResult(Plans.PlanJson.EmptyObject, Plans.PlanJson.EmptyObject));
    }

    /// <inheritdoc />
    public ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct)
    {
        Call(nameof(EnsureTenantAsync), by, binding);
        lock (Gate)
        {
            _tenants.Add((by.Workspace, binding));
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct)
    {
        Call(nameof(EraseTenantAsync), by, binding);
        lock (Gate)
        {
            _tenants.Remove((by.Workspace, binding));
        }

        return ValueTask.FromResult(new ErasureReport(Component));
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct)
    {
        Call(nameof(ForgetUserAsync), by, binding);
        return ValueTask.FromResult(new ErasureReport(Component));
    }

    /// <inheritdoc />
    public ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct)
    {
        Call(nameof(ForwardAsync), by, binding);
        return ValueTask.FromResult(new ForwardedResponse(404));
    }
}
