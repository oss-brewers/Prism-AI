using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Application;

/// <summary>How many tests each tenant may start in a minute (L04, section 8).</summary>
internal sealed class TemplateTestLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(tenant =>
        RateLimitPartition.GetFixedWindowLimiter(tenant, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = TemplateTestLimits.PerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));

    /// <summary>Takes a permit for the tenant; false when it has used its minute's.</summary>
    public bool TryAcquire(string tenant)
    {
        using var lease = _limiter.AttemptAcquire(tenant);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Runs a test of a template (L04, section 8): resolves the template, stored or unsaved, hands it to the runner of its
/// kind, and returns the stages with what the request included. The prompts go only to a caller who may edit the
/// tenant's templates; the model use is recorded under a run <c>template-test:…</c>.
/// </summary>
internal sealed class TemplateTests(
    IEnumerable<ITemplateTrialRunner> runners,
    ITemplateResolver resolver,
    TemplateValidator validator,
    TemplateTestLimiter limiter,
    IKnowledgeContext caller,
    IKnowledgeAuthorizer authorizer)
{
    /// <summary>The prefix of a test's run identifier.</summary>
    public const string RunPrefix = "template-test:";

    /// <summary>Runs the test.</summary>
    public async Task<Result<TemplateTestResponse>> RunAsync(TemplateTestRequest request, string writeScope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Template is null || request.Sample is null)
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, "A test names its template and its sample.");
        }

        if (request.Include.FirstOrDefault(name => !TemplateTestIncludes.All.Contains(name, StringComparer.Ordinal)) is { } unknown)
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, $"'{unknown}' is not a result a test returns; they are {string.Join(", ", TemplateTestIncludes.All)}.");
        }

        var resolved = await ResolveAsync(request.Template, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        if (runners.FirstOrDefault(runner => runner.Kind == resolved.Value.Kind) is not { } chosen)
        {
            return Error.NotImplemented(TemplateTestErrorCodes.Unsupported, $"Testing a {resolved.Value.Kind.ToWire()} template is not supported in this host; ingestion, extraction, retrieval and compilation templates can be tested.");
        }

        var tenant = caller.Current?.ToString() ?? string.Empty;
        if (!limiter.TryAcquire(tenant))
        {
            return Error.RateLimited(TemplateTestErrorCodes.RateLimited, $"A tenant runs at most {TemplateTestLimits.PerMinute} tests a minute.");
        }

        var include = request.Include.ToFrozenSet(StringComparer.Ordinal);
        if (include.Contains(TemplateTestIncludes.Prompts) && !await MayEditAsync(writeScope, cancellationToken).ConfigureAwait(false))
        {
            // The prompts are the template's editors': another caller has the rest of the answer without them.
            include = include.Where(name => name != TemplateTestIncludes.Prompts).ToFrozenSet(StringComparer.Ordinal);
        }

        var trial = new TemplateTrial(resolved.Value, request.Sample, request.StopAfter, include, RunPrefix + Guid.CreateVersion7().ToString("N")) { Datasets = request.Datasets };
        return await chosen.RunAsync(trial, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ResolvedTemplate>> ResolveAsync(TemplateTestTarget target, CancellationToken cancellationToken)
    {
        if (target.Document is { ValueKind: JsonValueKind.Object } written)
        {
            var document = JsonNode.Parse(written.GetRawText())!.AsObject();
            if (new TemplateDocument(document).Kind is not { } kind)
            {
                return Error.Validation(TemplateTestErrorCodes.Invalid, $"The document's kind is one of {string.Join(", ", TemplateKinds.All.Select(k => k.ToWire()))}.");
            }

            var report = await validator.ValidateAsync(kind, name: null, document, ValidationStage.Publish, cancellationToken).ConfigureAwait(false);
            if (report.Resolved is null || report.Identity is null || report.Findings.Any(finding => finding.Severity == FindingSeverity.Error))
            {
                var first = report.Findings.FirstOrDefault(finding => finding.Severity == FindingSeverity.Error);
                return Error.Unprocessable(TemplateErrorCodes.Invalid, first is null ? "The document cannot be resolved." : $"The document is not valid: {first.Code} at {first.Pointer}: {first.Message}");
            }

            var name = target.Name ?? report.Resolved["name"]?.GetValue<string>() ?? "unsaved";
            return new ResolvedTemplate(new TemplateVersionId(Guid.Empty), kind, name, 0, report.Identity, JsonSerializer.SerializeToElement(report.Resolved));
        }

        if (string.IsNullOrWhiteSpace(target.Reference) || target.Kind is null || !TemplateKinds.TryParse(target.Kind, out var referenced))
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, "The template is a document, or a reference with its kind.");
        }

        return await resolver.ResolveAsync(referenced, target.Reference, forNewPin: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> MayEditAsync(string scope, CancellationToken cancellationToken) =>
        caller.Current is { } tenant
        && await authorizer.DecideAsync(Permission.Edit, ResourceRef.ForWorkspace(tenant), scope, cancellationToken).ConfigureAwait(false) == PermissionDecision.Allow;
}
