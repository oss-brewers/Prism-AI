using System.Text.Json.Nodes;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Execution;

/// <summary>
/// Where an import makes its resources: Prism-RAG's public API (<see cref="ApiImportTarget"/>), or a fake in the tests.
/// It makes one step's resource at a time; the executor decides which, from the plan and the ledger.
/// </summary>
internal interface IImportTarget
{
    /// <summary>Makes the step's resource, or finds the one that already holds it (a user with the same email address).</summary>
    /// <param name="step">The step.</param>
    /// <param name="context">The Prism-RAG ids of the steps it needs, the credentials and the report.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>The resource's Prism-RAG id.</returns>
    /// <exception cref="ImportTargetException">The deployment refused the step.</exception>
    Task<string> CreateAsync(PlanStep step, StepContext context, CancellationToken cancellationToken);

    /// <summary>Brings a resource an earlier run made up to date with the step.</summary>
    /// <param name="step">The step, whose source changed since the resource was made.</param>
    /// <param name="target">The resource's Prism-RAG id.</param>
    /// <param name="context">The Prism-RAG ids of the steps it needs, the credentials and the report.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>False when the kind of resource is not updated by an import, such as a document.</returns>
    /// <exception cref="ImportTargetException">The deployment refused the step.</exception>
    Task<bool> UpdateAsync(PlanStep step, string target, StepContext context, CancellationToken cancellationToken);
}

/// <summary>What a step runs with: the Prism-RAG ids of the steps before it, the plan, the operator's options and the report.</summary>
internal sealed class StepContext(ImportPlan plan, ImportLedger ledger, ImportOptions options, MigrationReport report)
{
    /// <summary>The plan.</summary>
    public ImportPlan Plan { get; } = plan;

    /// <summary>The operator's options, with the credentials for provider instances.</summary>
    public ImportOptions Options { get; } = options;

    /// <summary>The report.</summary>
    public MigrationReport Report { get; } = report;

    /// <summary>The Prism-RAG id a completed step made.</summary>
    /// <exception cref="InvalidOperationException">The step has not completed.</exception>
    public string Resolve(string key) => ledger.Find(key)?.Target ?? throw new InvalidOperationException($"The step {key} has not completed.");

    /// <summary>The Prism-RAG id a step made, or null when it has not completed.</summary>
    public string? TryResolve(string key) => ledger.Find(key)?.Target;

    /// <summary>The name of a planned dataset, for a canvas that names its datasets by name.</summary>
    public string DatasetName(string key) => Plan.Find(key) is DatasetStep dataset ? dataset.Name : key;

    /// <summary>
    /// A copy of a step's request with the fields that name models of steps that did not complete left out, each with a
    /// warning in the report.
    /// </summary>
    public JsonObject WithoutMissingModels(PlanStep step, JsonObject request, IReadOnlyList<SoftReference> uses)
    {
        ArgumentNullException.ThrowIfNull(step);
        var copy = (JsonObject)request.DeepClone();
        foreach (var use in uses)
        {
            if (TryResolve(use.Key) is not null)
            {
                continue;
            }

            var path = use.Field.Split('.');
            var parent = copy;
            for (var index = 0; index < path.Length - 1 && parent is not null; index++)
            {
                parent = parent[path[index]] as JsonObject;
            }

            if (parent?.Remove(path[^1]) == true)
            {
                Report.Add(FindingKind.Warning, step.Kind, step.Title, $"Its {use.Field} was left out, because the model's import did not complete; it uses the workspace's default.");
            }
        }

        return copy;
    }
}

/// <summary>The deployment refused a step, or the step could not be sent.</summary>
internal sealed class ImportTargetException : Exception
{
    public ImportTargetException()
    {
    }

    public ImportTargetException(string message)
        : base(message)
    {
    }

    public ImportTargetException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ImportTargetException(int status, string? code, string message)
        : base(message)
    {
        Status = status;
        Code = code;
    }

    /// <summary>The HTTP status the deployment answered with; 0 when it did not answer.</summary>
    public int Status { get; }

    /// <summary>The problem's stable code, when it had one.</summary>
    public string? Code { get; }
}
