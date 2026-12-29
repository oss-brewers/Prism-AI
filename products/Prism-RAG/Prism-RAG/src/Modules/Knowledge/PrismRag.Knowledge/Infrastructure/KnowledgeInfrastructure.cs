using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Infrastructure;

/// <summary>The persistence module of the knowledge: its history table is <c>__migrations_knowledge</c>.</summary>
internal sealed class KnowledgePersistence : IPersistenceModule
{
    public static string Name => "knowledge";
}

/// <summary>The knowledge tables of design document 02, section 4.3: <c>datasets</c> (WP-3.1), <c>blobs</c>, <c>documents</c> and <c>document_generations</c> (WP-3.2).</summary>
internal sealed class KnowledgeDbContext(DbContextOptions<KnowledgeDbContext> options) : ModuleDbContext<KnowledgePersistence>(options)
{
    public DbSet<Dataset> Datasets => Set<Dataset>();

    public DbSet<Blob> Blobs => Set<Blob>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentGeneration> DocumentGenerations => Set<DocumentGeneration>();

    public DbSet<Application.UploadSession> UploadSessions => Set<Application.UploadSession>();

    public DbSet<DatasetRowRecord> DatasetRows => Set<DatasetRowRecord>();

    public DbSet<ChunkOverride> ChunkOverrides => Set<ChunkOverride>();

    public DbSet<Folder> Folders => Set<Folder>();

    public DbSet<StoredFile> Files => Set<StoredFile>();

    public DbSet<QuarantinedUpload> QuarantinedUploads => Set<QuarantinedUpload>();

    public DbSet<DatasetTemplatePin> DatasetTemplatePins => Set<DatasetTemplatePin>();
}

/// <summary>The datasets that are not deleted. A deleted one is gone from every query but the purge job's.</summary>
internal static class LiveDatasets
{
    public static IQueryable<Dataset> Live(this IQueryable<Dataset> datasets) => datasets.Where(dataset => dataset.DeletedAt == null);
}

/// <summary>A value kept as JSON in a <c>jsonb</c> column, compared by its JSON so that a change inside it is saved.</summary>
internal static class JsonColumn
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>A record kept as JSON, or null; a record compares by its value, so a change to it is saved.</summary>
    public static PropertyBuilder<ParserSettings?> AsNullableJson(this PropertyBuilder<ParserSettings?> property) =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<ParserSettings>(text, _options));

    /// <summary>A document's access list kept as JSON, or null, compared by its JSON (FR-CON-011).</summary>
    public static PropertyBuilder<DocumentAcl?> AsNullableJson(this PropertyBuilder<DocumentAcl?> property) =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<DocumentAcl>(text, _options),
                new ValueComparer<DocumentAcl?>(
                    (left, right) => JsonSerializer.Serialize(left, _options) == JsonSerializer.Serialize(right, _options),
                    value => JsonSerializer.Serialize(value, _options).GetHashCode(StringComparison.Ordinal),
                    value => value == null ? null : JsonSerializer.Deserialize<DocumentAcl>(JsonSerializer.Serialize(value, _options), _options)));

    public static PropertyBuilder<T> AsJson<T>(this PropertyBuilder<T> property)
        where T : class =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<T>(text, _options)!,
                new ValueComparer<T>(
                    (left, right) => JsonSerializer.Serialize(left, _options) == JsonSerializer.Serialize(right, _options),
                    value => JsonSerializer.Serialize(value, _options).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, _options), _options)!));
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class DatasetTemplatePinConfiguration : IEntityTypeConfiguration<DatasetTemplatePin>
{
    public void Configure(EntityTypeBuilder<DatasetTemplatePin> builder)
    {
        builder.ToTable("dataset_templates");
        builder.HasKey(pin => pin.Id);
        builder.Property(pin => pin.Id).ValueGeneratedNever();
        builder.Property(pin => pin.TenantId).HasColumnName("tenant_id");
        builder.Property(pin => pin.Reference).HasMaxLength(200);
        builder.HasOne<Dataset>().WithMany().HasForeignKey(pin => pin.DatasetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(pin => new { pin.DatasetId, pin.Position }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class DatasetConfiguration : IEntityTypeConfiguration<Dataset>
{
    public void Configure(EntityTypeBuilder<Dataset> builder)
    {
        builder.ToTable("datasets");
        builder.HasKey(dataset => dataset.Id);
        builder.Property(dataset => dataset.Id).ValueGeneratedNever();
        builder.Ignore(dataset => dataset.DomainEvents);
        builder.Property(dataset => dataset.Name).HasMaxLength(Dataset.MaximumNameLength);
        builder.Property(dataset => dataset.NameKey).HasMaxLength(Dataset.MaximumNameLength);
        builder.Property(dataset => dataset.Description).HasMaxLength(Dataset.MaximumDescriptionLength);
        builder.Property(dataset => dataset.Language).HasMaxLength(35);
        builder.Property(dataset => dataset.SharingScope).HasMaxLength(20);
        builder.Property(dataset => dataset.EmbeddingModel).HasMaxLength(500);
        builder.Property(dataset => dataset.Settings).HasColumnName("settings").AsJson();
        builder.Property(dataset => dataset.Stats).AsJson();

        // A name is unique among the owner's datasets that are not deleted, whatever its case (FR-DS-001).
        builder.HasIndex(dataset => new { dataset.TenantId, dataset.OwnerSubject, dataset.NameKey }).IsUnique().HasFilter("deleted_at IS NULL").HasDatabaseName("ix_datasets_owner_name");
        builder.HasIndex(dataset => new { dataset.TenantId, dataset.DeletedAt });
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class BlobConfiguration : IEntityTypeConfiguration<Blob>
{
    public void Configure(EntityTypeBuilder<Blob> builder)
    {
        builder.ToTable("blobs");
        builder.HasKey(blob => blob.Id);
        builder.Property(blob => blob.Id).ValueGeneratedNever();
        builder.Property(blob => blob.Sha256).HasMaxLength(64).IsFixedLength();
        builder.Property(blob => blob.MediaType).HasMaxLength(200);
        builder.Property(blob => blob.StorageKey).HasMaxLength(1024);

        // Identical content is stored once per workspace (FR-FILE-004); the collector looks for the unreferenced.
        builder.HasIndex(blob => new { blob.TenantId, blob.Sha256 }).IsUnique();
        builder.HasIndex(blob => blob.UnreferencedSince).HasFilter("ref_count = 0");
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.ToTable("documents");
        builder.HasKey(document => document.Id);
        builder.Property(document => document.Id).ValueGeneratedNever();
        builder.Ignore(document => document.DomainEvents);
        builder.Property(document => document.Name).HasMaxLength(Document.MaximumNameLength);
        builder.Property(document => document.SourceUrl).HasMaxLength(Document.MaximumSourceUrlLength);
        builder.Property(document => document.MediaType).HasMaxLength(200);
        builder.Property(document => document.Status).HasMaxLength(20);
        builder.Property(document => document.Stats).AsJson();
        builder.Property(document => document.ThumbnailBlob).HasMaxLength(512);
        builder.Property(document => document.Overrides).AsNullableJson();
        builder.Property(document => document.Metadata).AsJson();
        builder.Property(document => document.Access).AsNullableJson();
        // A primitive collection, not a property: EF Core 11 translates no array operator over a column mapped with Property.
        builder.PrimitiveCollection(document => document.AccessPrincipals);
        builder.HasOne<Dataset>().WithMany().HasForeignKey(document => document.DatasetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Blob>().WithMany().HasForeignKey(document => document.BlobId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(document => new { document.DatasetId, document.CreatedAt });
        builder.HasOne<StoredFile>().WithMany().HasForeignKey(document => document.FileId).OnDelete(DeleteBehavior.SetNull);

        // The transition set: the documents whose new generation is being built (design document 02, section 5.3).
        builder.HasIndex(document => document.DatasetId).HasFilter("indexing_generation IS NOT NULL").HasDatabaseName("ix_documents_transition_set");
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class DocumentGenerationConfiguration : IEntityTypeConfiguration<DocumentGeneration>
{
    public void Configure(EntityTypeBuilder<DocumentGeneration> builder)
    {
        builder.ToTable("document_generations");
        builder.HasKey(generation => generation.Id);
        builder.Property(generation => generation.Id).ValueGeneratedNever();
        builder.Property(generation => generation.State).HasMaxLength(20);
        builder.Property(generation => generation.ConfigHash).HasMaxLength(64);
        builder.Property(generation => generation.ContentHash).HasMaxLength(64);
        builder.Property(generation => generation.StageResults).AsJson();
        builder.HasOne<Document>().WithMany().HasForeignKey(generation => generation.DocumentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(generation => new { generation.DocumentId, generation.Generation }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class UploadSessionConfiguration : IEntityTypeConfiguration<Application.UploadSession>
{
    public void Configure(EntityTypeBuilder<Application.UploadSession> builder)
    {
        builder.ToTable("upload_sessions");
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.FileName).HasMaxLength(Document.MaximumNameLength);
        builder.Property(session => session.Parts).AsJson();
        builder.HasOne<Dataset>().WithMany().HasForeignKey(session => session.DatasetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(session => session.ExpiresAt);
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class QuarantinedUploadConfiguration : IEntityTypeConfiguration<QuarantinedUpload>
{
    public void Configure(EntityTypeBuilder<QuarantinedUpload> builder)
    {
        builder.ToTable("quarantined_uploads");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).ValueGeneratedNever();
        builder.Property(record => record.FileName).HasMaxLength(Document.MaximumNameLength);
        builder.Property(record => record.MediaType).HasMaxLength(200);
        builder.Property(record => record.Sha256).HasMaxLength(64);
        builder.Property(record => record.Threat).HasMaxLength(QuarantinedUpload.MaximumThreatLength);
        builder.Property(record => record.Scanner).HasMaxLength(100);
        builder.Property(record => record.Source).HasMaxLength(20);
        builder.Property(record => record.StorageKey).HasMaxLength(1024);
        builder.HasIndex(record => new { record.TenantId, record.QuarantinedAt });
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class DatasetRowConfiguration : IEntityTypeConfiguration<DatasetRowRecord>
{
    public void Configure(EntityTypeBuilder<DatasetRowRecord> builder)
    {
        builder.ToTable("dataset_rows");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Fields).AsJson();
        builder.HasOne<Document>().WithMany().HasForeignKey(row => row.DocumentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(row => new { row.DocumentId, row.Generation, row.RowIndex }).IsUnique();
        builder.HasIndex(row => row.DatasetId);
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class ChunkOverrideConfiguration : IEntityTypeConfiguration<ChunkOverride>
{
    public void Configure(EntityTypeBuilder<ChunkOverride> builder)
    {
        builder.ToTable("chunk_overrides");
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedNever();
        builder.Property(change => change.ChunkId).HasMaxLength(64);
        builder.Property(change => change.Kind).HasMaxLength(10);
        builder.Property(change => change.Patch).AsJson();
        builder.HasOne<Document>().WithMany().HasForeignKey(change => change.DocumentId).OnDelete(DeleteBehavior.Cascade);

        // One change of each kind per chunk of a document: an edit merges into the edit it has.
        builder.HasIndex(change => new { change.DocumentId, change.ChunkId, change.Kind }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class FolderConfiguration : IEntityTypeConfiguration<Folder>
{
    public void Configure(EntityTypeBuilder<Folder> builder)
    {
        builder.ToTable("folders");
        builder.HasKey(folder => folder.Id);
        builder.Property(folder => folder.Id).ValueGeneratedNever();
        builder.Property(folder => folder.Name).HasMaxLength(ItemNames.MaximumLength);
        builder.Property(folder => folder.NameKey).HasMaxLength(ItemNames.MaximumLength);
        builder.Property(folder => folder.Path).HasMaxLength(4096);
        builder.HasOne<Folder>().WithMany().HasForeignKey(folder => folder.ParentId).OnDelete(DeleteBehavior.Restrict);

        // A name is unique in its folder whatever its case, the root counting as one folder.
        builder.HasIndex(folder => new { folder.TenantId, folder.ParentId, folder.NameKey }).IsUnique().AreNullsDistinct(false);
        builder.HasIndex(folder => folder.Path);
    }
}

[EntityConfigurationFor(typeof(KnowledgeDbContext))]
internal sealed class StoredFileConfiguration : IEntityTypeConfiguration<StoredFile>
{
    public void Configure(EntityTypeBuilder<StoredFile> builder)
    {
        builder.ToTable("files");
        builder.HasKey(file => file.Id);
        builder.Property(file => file.Id).ValueGeneratedNever();
        builder.Property(file => file.Name).HasMaxLength(ItemNames.MaximumLength);
        builder.Property(file => file.NameKey).HasMaxLength(ItemNames.MaximumLength);
        builder.Property(file => file.MediaType).HasMaxLength(200);
        builder.Property(file => file.Source).HasMaxLength(20);
        builder.Property(file => file.SourceUrl).HasMaxLength(2048);
        builder.HasOne<Folder>().WithMany().HasForeignKey(file => file.FolderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Blob>().WithMany().HasForeignKey(file => file.BlobId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(file => new { file.TenantId, file.FolderId, file.NameKey }).IsUnique().AreNullsDistinct(false);
    }
}

/// <summary>Finds the dataset a route names in <c>{datasetId}</c>, in the workspace the request acts in, for the permission filter.</summary>
internal sealed class DatasetRefResolver(KnowledgeDbContext context) : IResourceRefResolver
{
    /// <summary>The kind of resource a dataset is.</summary>
    public const string Kind = "dataset";

    /// <summary>The route value that names a dataset.</summary>
    public const string RouteValue = "datasetId";

    string IResourceRefResolver.Kind => Kind;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!DatasetId.TryParse(httpContext.Request.RouteValues[RouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.Datasets.Live().Where(dataset => dataset.Id == id)
            .Select(dataset => new { dataset.TenantId, dataset.OwnerSubject, dataset.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.TenantId, Kind, id.ToString(), found.OwnerSubject, found.SharingScope);
    }
}

/// <summary>
/// Finds the document a request names in <c>{documentId}</c>, in whichever workspace it is, for the routes of a document
/// by its id alone: the dataset's owner and sharing scope decide for members, and its uploader keeps read, update and
/// delete on it after losing access to the dataset or the workspace (FR-ID-022). The lookup crosses workspaces in a
/// system scope, as the caller may no longer belong to the document's; the permission service decides the rest.
/// </summary>
internal sealed class DocumentRefResolver(KnowledgeDbContext context, SystemScope system) : IResourceRefResolver
{
    /// <summary>The kind of resource a document is.</summary>
    public const string Kind = "document";

    /// <summary>The route value that names a document.</summary>
    public const string RouteValue = "documentId";

    string IResourceRefResolver.Kind => Kind;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!DocumentId.TryParse(httpContext.Request.RouteValues[RouteValue]?.ToString(), out var id))
        {
            return null;
        }

        using (system.Begin("Finding the workspace of a document named by its id, for its uploader (FR-ID-022)"))
        {
            var found = await (from document in context.Documents.AcrossWorkspaces()
                               join dataset in context.Datasets.AcrossWorkspaces() on document.DatasetId equals dataset.Id
                               where document.Id == id && dataset.DeletedAt == null
                               select new { dataset.TenantId, DatasetId = dataset.Id, dataset.OwnerSubject, dataset.SharingScope, document.UploadedBy })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                return null;
            }

            httpContext.Items[DatasetItem] = (found.TenantId, found.DatasetId);
            // The dataset's grants decide for its documents (FR-ID-024).
            return new ResourceRef(found.TenantId, Kind, id.ToString(), found.OwnerSubject, found.SharingScope)
            {
                Uploader = found.UploadedBy,
                GrantSource = new ResourceKey(DatasetRefResolver.Kind, found.DatasetId.ToString()),
            };
        }
    }

    /// <summary>The key under which the resolver leaves the document's workspace and dataset for the route's handler.</summary>
    public const string DatasetItem = "PrismRag.Knowledge.DocumentDataset";
}

/// <summary>
/// Runs the work of a route of a document by its id in the document's own workspace, which the caller's request may not
/// be in: the uploader's personal one, for an uploader who left (FR-ID-022). Only the workspace that
/// <see cref="DocumentRefResolver"/> found, and the permission filter has already admitted, is entered; endpoints
/// themselves never open the system scope (design document 02, section 7).
/// </summary>
internal sealed class DocumentWorkspace(SystemScope system)
{
    public async Task<IResult> RunAsync(HttpContext httpContext, Func<DatasetId, Task<IResult>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        if (httpContext.Items[DocumentRefResolver.DatasetItem] is not (TenantId workspace, DatasetId dataset))
        {
            return Application.Documents.NotFound.ToProblem();
        }

        var user = httpContext.User.FindFirst(PrismRagClaimTypes.Subject)?.Value;
        using (system.Begin("Acting on a document by its id in its own workspace (FR-ID-022)"))
        using (WorkspaceScope.Begin(workspace, user))
        {
            return await work(dataset).ConfigureAwait(false);
        }
    }
}

/// <summary>Turns the datasets' domain events into the integration events of the contracts.</summary>
internal sealed class KnowledgeEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case DatasetOpened opened:
                yield return OutgoingEvent.Of(new DatasetCreated(opened.Dataset, opened.Workspace, opened.Owner, opened.EmbeddingModel, opened.EmbeddingDimensions), opened.Workspace);
                break;
            case DatasetChanged changed:
                yield return OutgoingEvent.Of(new DatasetUpdated(changed.Dataset, changed.Workspace, changed.Scope, changed.SharingChanged, changed.SettingsChanged), changed.Workspace);
                break;
            case DatasetReapplyAsked asked:
                yield return OutgoingEvent.Of(new DatasetReapplyRequested(asked.Workspace, asked.Dataset), asked.Workspace);
                break;
            case DatasetRemoved removed:
                yield return OutgoingEvent.Of(new DatasetDeleted(removed.Dataset, removed.Workspace), removed.Workspace);
                break;
            case DocumentsAdded added:
                yield return OutgoingEvent.Of(new DocumentsUploaded(added.Workspace, added.Dataset, added.Documents, added.AutoParse), added.Workspace);
                break;
            case DocumentsRemoved gone:
                yield return OutgoingEvent.Of(new DocumentsDeleted(gone.Workspace, gone.Dataset, gone.Documents), gone.Workspace);
                break;
        }
    }
}
