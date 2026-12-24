using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Planning;

/// <summary>The kinds of resource a plan makes, in the order they are made.</summary>
internal static class StepKinds
{
    public const string User = "user";
    public const string Workspace = "workspace";
    public const string Member = "member";
    public const string Provider = "provider-instance";
    public const string Model = "model";
    public const string DefaultModel = "default-model";
    public const string Dataset = "dataset";
    public const string Document = "document";
    public const string Assistant = "assistant";
    public const string Agent = "agent";
}

/// <summary>
/// One resource to make in Prism-RAG, keyed by the source's id (<c>dataset:&lt;source id&gt;</c>), with the steps it needs
/// first. Its fingerprint is a hash of what it would send, so that a second run sees whether the source changed.
/// </summary>
/// <param name="Key">The step's key: its kind and the source's id; the import ledger records it.</param>
/// <param name="Title">The resource as a person reads it, with the source's id.</param>
/// <param name="DependsOn">The keys of the steps whose resources it needs.</param>
internal abstract record PlanStep(string Key, string Title, IReadOnlyList<string> DependsOn)
{
    /// <summary>The kind of resource, one of <see cref="StepKinds"/>.</summary>
    public abstract string Kind { get; }

    /// <summary>A hash of what the step would send, without any secret.</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Content().ToJsonString())));

    /// <summary>What defines the step's resource, for its fingerprint.</summary>
    protected abstract JsonNode Content();
}

/// <summary>A user, made by an administrator with a password nobody knows; the user sets their own.</summary>
internal sealed record UserStep(string Key, string Title, string Email, string DisplayName, bool PlatformAdmin, bool Active)
    : PlanStep(Key, Title, [])
{
    public override string Kind => StepKinds.User;

    protected override JsonNode Content() => new JsonObject { ["email"] = Email, ["displayName"] = DisplayName, ["admin"] = PlatformAdmin, ["active"] = Active };
}

/// <summary>A workspace for a tenant of the source, owned by the account that runs the import.</summary>
internal sealed record WorkspaceStep(string Key, string Title, string Name)
    : PlanStep(Key, Title, [])
{
    public override string Kind => StepKinds.Workspace;

    protected override JsonNode Content() => new JsonObject { ["name"] = Name };
}

/// <summary>A member of a workspace: an invitation with the role the source's role maps to.</summary>
internal sealed record MemberStep(string Key, string Title, string WorkspaceKey, string UserKey, string Email, string Role)
    : PlanStep(Key, Title, [WorkspaceKey, UserKey])
{
    public override string Kind => StepKinds.Member;

    protected override JsonNode Content() => new JsonObject { ["email"] = Email, ["role"] = Role };
}

/// <summary>A provider instance of a workspace, without its credential unless the operator supplies one at run time.</summary>
internal sealed record ProviderStep(string Key, string Title, string WorkspaceKey, string ProviderId, string Name, string? BaseUrl, string SourceFactory)
    : PlanStep(Key, Title, [WorkspaceKey])
{
    public override string Kind => StepKinds.Provider;

    protected override JsonNode Content() => new JsonObject { ["providerId"] = ProviderId, ["name"] = Name, ["baseUrl"] = BaseUrl };
}

/// <summary>A model of a provider instance: one the provider lists, or one added by hand.</summary>
internal sealed record ModelStep(string Key, string Title, string WorkspaceKey, string ProviderKey, string Name, IReadOnlyList<string> Capabilities, int ContextWindow)
    : PlanStep(Key, Title, [ProviderKey])
{
    public override string Kind => StepKinds.Model;

    protected override JsonNode Content() => new JsonObject { ["name"] = Name, ["capabilities"] = new JsonArray([.. Capabilities.Select(value => (JsonNode)value)]), ["contextWindow"] = ContextWindow };
}

/// <summary>A default model of a workspace for a capability, as <c>model@instance@provider</c>.</summary>
internal sealed record DefaultModelStep(string Key, string Title, string WorkspaceKey, string Capability, string ModelKey, string Reference)
    : PlanStep(Key, Title, [WorkspaceKey, ModelKey])
{
    public override string Kind => StepKinds.DefaultModel;

    protected override JsonNode Content() => new JsonObject { ["capability"] = Capability, ["model"] = Reference };
}

/// <summary>
/// A field of a request that names a model another step imports: it is sent when that step completed, and left out
/// (with a warning) when it did not, so that a model the deployment refused does not hold back what would use it.
/// </summary>
/// <param name="Field">The field, as a dotted path in the request, such as <c>retrieval.rerankModel</c>.</param>
/// <param name="Key">The key of the model's step.</param>
internal sealed record SoftReference(string Field, string Key);

/// <summary>A dataset, with the request that makes it: its template and its mapped settings.</summary>
internal sealed record DatasetStep(string Key, string Title, string WorkspaceKey, string Name, JsonObject Request, IReadOnlyList<SoftReference> Uses)
    : PlanStep(Key, Title, [WorkspaceKey])
{
    public override string Kind => StepKinds.Dataset;

    protected override JsonNode Content() => Request.DeepClone();
}

/// <summary>A document: its original file, uploaded to its dataset and queued for ingestion.</summary>
internal sealed record DocumentStep(string Key, string Title, string WorkspaceKey, string DatasetKey, string FileName, string FilePath, long Size)
    : PlanStep(Key, Title, [DatasetKey])
{
    public override string Kind => StepKinds.Document;

    protected override JsonNode Content() => new JsonObject { ["name"] = FileName, ["size"] = Size };
}

/// <summary>A chat assistant, with the request that makes it; its datasets are named by their steps' keys until the run resolves them.</summary>
internal sealed record AssistantStep(string Key, string Title, string WorkspaceKey, JsonObject Request, IReadOnlyList<string> DatasetKeys, IReadOnlyList<SoftReference> Uses)
    : PlanStep(Key, Title, [WorkspaceKey, .. DatasetKeys])
{
    public override string Kind => StepKinds.Assistant;

    protected override JsonNode Content() => new JsonObject { ["request"] = Request.DeepClone(), ["datasets"] = new JsonArray([.. DatasetKeys.Select(key => (JsonNode)key)]) };
}

/// <summary>An agent: the converted canvas, whose dataset references are the datasets' step keys until the run resolves them.</summary>
internal sealed record AgentStep(string Key, string Title, string WorkspaceKey, string Name, string? Description, IReadOnlyList<string> Tags, JsonObject Canvas, IReadOnlyList<string> DatasetKeys)
    : PlanStep(Key, Title, [WorkspaceKey, .. DatasetKeys])
{
    public override string Kind => StepKinds.Agent;

    protected override JsonNode Content() => new JsonObject
    {
        ["name"] = Name,
        ["description"] = Description,
        ["tags"] = new JsonArray([.. Tags.Select(tag => (JsonNode)tag)]),
        ["canvas"] = Canvas.DeepClone(),
    };
}

/// <summary>The planned steps in the order they run, and the report of what the planning found.</summary>
/// <param name="Steps">The steps; each comes after the steps it needs.</param>
/// <param name="Report">What the planning found: unmapped settings, nodes and tools; what to do afterwards.</param>
internal sealed record ImportPlan(IReadOnlyList<PlanStep> Steps, MigrationReport Report)
{
    /// <summary>The step with a key, or null.</summary>
    public PlanStep? Find(string key) => Steps.FirstOrDefault(step => step.Key == key);
}
