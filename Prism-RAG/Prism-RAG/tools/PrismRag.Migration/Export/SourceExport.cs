using System.Text.Json.Nodes;

namespace PrismRag.Migration.Export;

/// <summary>A user of the source deployment. Its password hash and access token are never read.</summary>
/// <param name="Id">The source's id.</param>
/// <param name="Email">The email address.</param>
/// <param name="Nickname">The name shown.</param>
/// <param name="Language">The language of the user interface, as the source names it.</param>
/// <param name="Active">Whether the account may sign in.</param>
/// <param name="Superuser">Whether the user administers the deployment.</param>
internal sealed record SourceUser(string Id, string Email, string Nickname, string? Language, bool Active, bool Superuser);

/// <summary>A tenant of the source deployment: a team, of which each user has one of their own.</summary>
/// <param name="Id">The source's id; a user's own tenant has the user's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Defaults">The tenant's default models, in the source schemas that keep them on the tenant.</param>
internal sealed record SourceTenant(string Id, string Name, SourceDefaults Defaults);

/// <summary>The default models of a tenant, as <c>model@factory</c> references; each may be missing.</summary>
internal sealed record SourceDefaults(string? Chat, string? Embedding, string? Rerank, string? Vision, string? SpeechToText, string? TextToSpeech)
{
    /// <summary>No defaults.</summary>
    public static SourceDefaults None { get; } = new(null, null, null, null, null, null);

    /// <summary>Whether any default is set.</summary>
    public bool Any => new[] { Chat, Embedding, Rerank, Vision, SpeechToText, TextToSpeech }.Any(value => !string.IsNullOrWhiteSpace(value));

    /// <summary>The defaults by Prism-RAG's capability name, those that are set.</summary>
    public IEnumerable<(string Capability, string Reference)> ByCapability()
    {
        foreach (var (capability, reference) in new[] { ("chat", Chat), ("embedding", Embedding), ("rerank", Rerank), ("vision", Vision), ("speech-to-text", SpeechToText), ("text-to-speech", TextToSpeech) })
        {
            if (!string.IsNullOrWhiteSpace(reference))
            {
                yield return (capability, reference);
            }
        }
    }
}

/// <summary>A user's membership of a tenant.</summary>
/// <param name="Id">The source's id.</param>
/// <param name="UserId">The member.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="Role">The source's role: <c>owner</c>, <c>admin</c>, <c>normal</c> or <c>invite</c>.</param>
/// <param name="Defaults">The default models the membership names, in the source schemas that keep them there.</param>
internal sealed record SourceMembership(string Id, string UserId, string TenantId, string Role, SourceDefaults Defaults);

/// <summary>A model a tenant configured. Its API key is never read.</summary>
/// <param name="Id">The source's id.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="Factory">The provider, as the source names it.</param>
/// <param name="ModelType">What it does, as the source names it: <c>chat</c>, <c>embedding</c>, <c>rerank</c>, <c>image2text</c>, <c>speech2text</c>, <c>tts</c>.</param>
/// <param name="Name">The model's name at the provider.</param>
/// <param name="BaseUrl">The provider's address, when it is not the provider's default.</param>
/// <param name="MaxTokens">The most tokens it reads.</param>
internal sealed record SourceModel(string Id, string TenantId, string Factory, string? ModelType, string Name, string? BaseUrl, int MaxTokens);

/// <summary>A dataset ("knowledge base") of the source.</summary>
internal sealed record SourceDataset(
    string Id,
    string TenantId,
    string Name,
    string? Description,
    string? Language,
    string Permission,
    string? EmbeddingModel,
    string Template,
    JsonObject Settings,
    double? SimilarityThreshold,
    double? VectorSimilarityWeight,
    int Priority,
    string CreatedBy);

/// <summary>A document of a dataset, with where its original file is in the exported object storage.</summary>
/// <param name="Id">The source's id.</param>
/// <param name="DatasetId">The dataset.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Template">The template the source chunked it with.</param>
/// <param name="Size">Its size in bytes, as the source recorded it.</param>
/// <param name="Bucket">The object storage bucket of its file.</param>
/// <param name="ObjectName">The object's name in the bucket.</param>
/// <param name="Path">The file in the export: <c>objects/&lt;bucket&gt;/&lt;object&gt;</c>, whether or not it is there.</param>
internal sealed record SourceDocument(string Id, string DatasetId, string Name, string Template, long Size, string Bucket, string ObjectName, string Path);

/// <summary>A chat assistant ("dialog") of the source.</summary>
internal sealed record SourceAssistant(
    string Id,
    string TenantId,
    string Name,
    string? Description,
    string? Language,
    string? ChatModel,
    JsonObject ModelSettings,
    JsonObject PromptSettings,
    double? SimilarityThreshold,
    double? VectorSimilarityWeight,
    int? TopN,
    int? TopK,
    string? RerankModel,
    IReadOnlyList<string> DatasetIds,
    bool MetadataFilter);

/// <summary>An agent definition ("canvas") of the source, with its graph as the source stores it.</summary>
/// <param name="Id">The source's id.</param>
/// <param name="OwnerUserId">The user who made it.</param>
/// <param name="TenantId">Its tenant; the owner's own when the source left it empty.</param>
/// <param name="Title">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Permission">Who saw it: <c>me</c> or <c>team</c>.</param>
/// <param name="Category">The source's kind: agents, or ingestion pipelines, which are not imported.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Definition">The graph.</param>
internal sealed record SourceAgent(string Id, string OwnerUserId, string TenantId, string Title, string? Description, string Permission, string Category, IReadOnlyList<string> Tags, JsonObject Definition);

/// <summary>What the export's manifest says about it.</summary>
/// <param name="MappingVersion">The version of the mapping the export was made for.</param>
/// <param name="SourceSchema">The source's schema generation, as the operator noted it; free text.</param>
/// <param name="ExportedAt">When it was made, as the operator noted it.</param>
internal sealed record ExportManifest(int MappingVersion, string? SourceSchema, string? ExportedAt);

/// <summary>Something the reader noticed: rows it skipped, secret columns it did not read.</summary>
/// <param name="Table">The table.</param>
/// <param name="Message">What it noticed.</param>
internal sealed record ExportNote(string Table, string Message);

/// <summary>Everything an export holds that the import uses.</summary>
internal sealed record SourceExport(
    string Directory,
    ExportManifest Manifest,
    IReadOnlyList<SourceUser> Users,
    IReadOnlyList<SourceTenant> Tenants,
    IReadOnlyList<SourceMembership> Memberships,
    IReadOnlyList<SourceModel> Models,
    IReadOnlyList<SourceDataset> Datasets,
    IReadOnlyList<SourceDocument> Documents,
    IReadOnlyList<SourceAssistant> Assistants,
    IReadOnlyList<SourceAgent> Agents,
    IReadOnlyList<ExportNote> Notes)
{
    /// <summary>The full path of a document's file in the export.</summary>
    public string PathOf(SourceDocument document) => System.IO.Path.Combine(Directory, document.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
}
