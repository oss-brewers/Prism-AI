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

    /// <summary>What a forwarded request answers, by its binding and the request; without it, or when it answers null, Prism-RAG has no such
    /// route (404).</summary>
    public Func<string, ForwardedRequest, ForwardedResponse?>? Forwarded { get; set; }

    /// <summary>The catalogue every binding answers.</summary>
    public ContextCatalogue Catalogue { get; set; } = new();

    /// <summary>The findings template validation answers.</summary>
    public IReadOnlyList<Finding> Findings { get; set; } = [];

    /// <summary>What a template's trial answers, from its request; no stage when unset.</summary>
    public Func<TemplateTestRequest, TemplateTestResult>? TestResult { get; set; }

    /// <summary>The plans published, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<ContextPlan> Published { get; } = new();

    /// <summary>The activations asked for, in order: the pins and the re-ingestion.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(IReadOnlyList<DatasetPin> Pins, ReapplyMode Reapply)> Activations { get; } = new();

    /// <summary>What a publication answers, from its plan; by default each template's identity is the hash of its body, each dataset's and memory's
    /// identifier its name with a prefix, and the pins by those.</summary>
    public Func<ContextPlan, ContextPublication>? PublishResult { get; set; }

    /// <summary>Runs before a publication or an activation answers, by member: a test throws from it to fail the call.</summary>
    public Action<string>? Before { get; set; }

    /// <summary>The documents each dataset holds, by identifier, for a preview of an activation.</summary>
    public Dictionary<string, long> Documents { get; } = new(StringComparer.Ordinal);

    /// <summary>What a plan stores, as a publication of it answers by default.</summary>
    public static ContextPublication Stored(ContextPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var templates = plan.Templates.Select(t => new TemplateIdentity(t.Kind, t.Name,
            "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(t.Body.GetRawText()))))).ToList();
        var references = templates.Where(t => t.Kind == "ingestion").ToDictionary(t => t.Name, t => t.Reference, StringComparer.Ordinal);
        var datasets = plan.Datasets.ToDictionary(d => d.Name, d => d.Existing ?? ("ds_" + d.Name), StringComparer.Ordinal);
        return new ContextPublication
        {
            Templates = templates,
            Datasets = datasets,
            Memories = plan.Memories.ToDictionary(m => m.Name, m => "mem_" + m.Name, StringComparer.Ordinal),
            Skills = plan.Skills.ToDictionary(s => s.Name, s => s.Version, StringComparer.Ordinal),
            Pins = [.. plan.Pins.Select(p => new DatasetPin(datasets.GetValueOrDefault(p.Dataset) ?? p.Dataset) { Templates = [.. p.Templates.Select(t => references.GetValueOrDefault(t) ?? t)] })],
        };
    }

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
    public ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Call(nameof(PublishAsync), by, binding);
        Before?.Invoke(nameof(PublishAsync));
        Published.Enqueue(plan);
        return ValueTask.FromResult(PublishResult?.Invoke(plan) ?? Stored(plan));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pins);
        Call(nameof(PreviewActivationAsync), by, binding);
        IReadOnlyList<DatasetActivation> preview = [.. pins.Select(p => new DatasetActivation(p.Dataset) { Documents = Documents.GetValueOrDefault(p.Dataset), Affected = Documents.GetValueOrDefault(p.Dataset) })];
        return ValueTask.FromResult(preview);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pins);
        Call(nameof(ActivateAsync), by, binding);
        Before?.Invoke(nameof(ActivateAsync));
        Activations.Enqueue((pins, reapply));
        IReadOnlyList<DatasetActivation> activated = [.. pins.Select(p => new DatasetActivation(p.Dataset)
        {
            Affected = Documents.GetValueOrDefault(p.Dataset),
            Reingesting = reapply == ReapplyMode.AllDocuments ? (int)Documents.GetValueOrDefault(p.Dataset) : 0,
        })];
        return ValueTask.FromResult(activated);
    }

    /// <inheritdoc />
    public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct)
    {
        Call(nameof(AttributeCitationsAsync), by, binding);
        Before?.Invoke(nameof(AttributeCitationsAsync));
        if (request is null)
        {
            return ValueTask.FromResult(new CitationResult(Plans.PlanJson.EmptyObject, Plans.PlanJson.EmptyObject));
        }

        Attributions.Enqueue(request);
        return ValueTask.FromResult(Attribution?.Invoke(request) ?? new CitationResult(Plans.PlanJson.EmptyObject, Plans.PlanJson.EmptyObject));
    }

    /// <summary>What an attribution answers, from its request; empty citations and sources when unset.</summary>
    public Func<CitationRequest, CitationResult>? Attribution { get; set; }

    /// <summary>The attributions asked for, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<CitationRequest> Attributions { get; } = new();

    /// <summary>The passages each dataset holds, by Prism-RAG's identifier: a retrieval answers those of the datasets it names, in order, whose text
    /// shares a word of four letters or more with the question.</summary>
    public Dictionary<string, List<ContextPassage>> Passages { get; } = new(StringComparer.Ordinal);

    /// <summary>The datasets each subject may read, where a test narrows them: a retrieval as another subject reads every dataset it names.</summary>
    public Dictionary<string, HashSet<string>> Grants { get; } = new(StringComparer.Ordinal);

    /// <summary>A refusal of a retrieval, from its principal and request, as Prism-RAG refuses one that names a dataset the principal cannot see;
    /// null to answer it.</summary>
    public Func<Principal, ContextRetrievalRequest, Exception?>? RefuseRetrieval { get; set; }

    /// <summary>The retrievals asked for, in order, with the principal.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(Principal By, ContextRetrievalRequest Request)> Retrievals { get; } = new();

    /// <summary>The items each memory holds, by its identifier or name.</summary>
    public Dictionary<string, List<ContextMemoryItem>> Memories { get; } = new(StringComparer.Ordinal);

    /// <summary>The messages written to memories, in order: the memory and the messages.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Memory, IReadOnlyList<ContextMemoryMessage> Messages)> MemoryWrites { get; } = new();

    /// <inheritdoc />
    public ValueTask<ContextRetrieval> RetrieveAsync(Principal by, string binding, ContextRetrievalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        Call(nameof(RetrieveAsync), by, binding);
        Before?.Invoke(nameof(RetrieveAsync));
        if (RefuseRetrieval?.Invoke(by, request) is { } refusal)
        {
            throw refusal;
        }

        Retrievals.Enqueue((by, request));
        var words = Words(request.Question);
        var readable = Grants.TryGetValue(by.Subject, out var granted) ? granted : null;
        var found = request.Datasets.Where(d => readable is null || readable.Contains(d))
            .SelectMany(d => Passages.GetValueOrDefault(d) ?? [])
            .Where(p => Words(p.Text).Overlaps(words))
            .Where(p => request.Documents is null || request.Documents.Contains(p.Document, StringComparer.Ordinal))
            .Skip(request.Offset ?? 0)
            .Take(request.TopN ?? 8)
            .ToList();
        return ValueTask.FromResult(new ContextRetrieval(found) { Strategy = "hybrid" });
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ContextMemoryItem>> SearchMemoryAsync(Principal by, string binding, string memory, ContextMemoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        Call(nameof(SearchMemoryAsync), by, binding);
        Before?.Invoke(nameof(SearchMemoryAsync));
        IReadOnlyList<ContextMemoryItem> items = [.. (Memories.GetValueOrDefault(memory) ?? []).Take(query.TopN ?? 5)];
        return ValueTask.FromResult(items);
    }

    /// <inheritdoc />
    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct) =>
        WriteMemoryAsync(by, binding, memory, messages, null, ct);

    /// <summary>The idempotency keys memory writes were sent with, in order; a write without one is not listed.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> MemoryWriteKeys { get; } = new();

    /// <inheritdoc />
    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        Call(nameof(WriteMemoryAsync), by, binding);
        Before?.Invoke(nameof(WriteMemoryAsync));
        MemoryWrites.Enqueue((memory, messages));
        if (idempotencyKey is not null)
        {
            MemoryWriteKeys.Enqueue(idempotencyKey);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>The answers asked for, in order, with the principal.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(Principal By, ContextAnswerRequest Request)> Answers { get; } = new();

    /// <summary>What an answer streams, from its request and the passages a retrieval of the same question finds; by default the passages' texts,
    /// joined, each sentence cited by the passage's number, as two deltas and a completed answer.</summary>
    public Func<ContextAnswerRequest, IReadOnlyList<ContextPassage>, IReadOnlyList<ContextAnswerEvent>>? Answer { get; set; }

    /// <inheritdoc />
    public async IAsyncEnumerable<ContextAnswerEvent> AnswerAsync(Principal by, string binding, ContextAnswerRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Call(nameof(AnswerAsync), by, binding);
        Before?.Invoke(nameof(AnswerAsync));
        Answers.Enqueue((by, request));
        var found = await RetrieveAsync(by, binding, new ContextRetrievalRequest(request.Question, request.Datasets) { Template = request.Template, TopN = request.TopN }, ct);
        foreach (var e in Answer?.Invoke(request, found.Passages) ?? Answered(found.Passages))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return e;
        }
    }

    /// <summary>The default answer of <see cref="AnswerAsync"/>: each passage's text as a cited sentence, or a refusal without sources when none was
    /// found.</summary>
    public static IReadOnlyList<ContextAnswerEvent> Answered(IReadOnlyList<ContextPassage> passages)
    {
        ArgumentNullException.ThrowIfNull(passages);
        var sources = passages.Select((p, i) => new
        {
            id = i + 1,
            kind = "corpus",
            chunkId = p.Chunk,
            document = p.Document,
            documentName = p.DocumentName ?? p.Document,
            dataset = p.Dataset,
            pages = p.Pages,
            positions = p.Positions,
            score = p.Score,
            sourceUrl = p.Url,
            text = p.Text,
        }).ToList();
        if (sources.Count == 0)
        {
            const string none = "The documents do not answer this question.";
            return
            [
                Event(ContextAnswerEvents.RetrievalCompleted, new { strategy = "hybrid", sources = Array.Empty<object>() }),
                Event(ContextAnswerEvents.ContentDelta, new { text = none }),
                Event(ContextAnswerEvents.Completed, new { text = none, citations = Array.Empty<object>(), sources = Array.Empty<object>(), unsupported = Array.Empty<object>(), finishReason = "stop" }),
            ];
        }

        var text = new System.Text.StringBuilder();
        var citations = new List<object>();
        foreach (var source in sources)
        {
            var start = text.Length;
            text.Append(source.text.TrimEnd()).Append(' ');
            citations.Add(new { start, end = text.Length - 1, sources = new[] { source.id } });
        }

        var answer = text.ToString().TrimEnd();
        var half = answer.Length / 2;
        return
        [
            Event(ContextAnswerEvents.RetrievalCompleted, new { strategy = "hybrid", sources }),
            Event(ContextAnswerEvents.ContentDelta, new { text = answer[..half] }),
            Event(ContextAnswerEvents.ContentDelta, new { text = answer[half..] }),
            Event(ContextAnswerEvents.Citations, new { citations }),
            Event(ContextAnswerEvents.Completed, new { text = answer, citations, sources, unsupported = Array.Empty<object>(), finishReason = "stop" }),
        ];

        static ContextAnswerEvent Event(string type, object data) => new(type, System.Text.Json.JsonSerializer.SerializeToElement(data, System.Text.Json.JsonSerializerOptions.Web));
    }

    private static HashSet<string> Words(string text) =>
        [.. text.Split([' ', ',', '.', '?', '!', ';', ':', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4).Select(w => w.ToLowerInvariant())];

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
        return ValueTask.FromResult(Forwarded?.Invoke(binding, request) ?? new ForwardedResponse(404));
    }
}
