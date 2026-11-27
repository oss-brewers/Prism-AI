using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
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

/// <summary>The knowledge tables of design document 02, section 4.3; WP-3.1 brings <c>datasets</c>.</summary>
internal sealed class KnowledgeDbContext(DbContextOptions<KnowledgeDbContext> options) : ModuleDbContext<KnowledgePersistence>(options)
{
    public DbSet<Dataset> Datasets => Set<Dataset>();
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
        builder.Property(dataset => dataset.SharingScope).HasConversion<string>().HasMaxLength(20);
        builder.Property(dataset => dataset.EmbeddingModel).HasMaxLength(500);
        builder.Property(dataset => dataset.ParsingMode).AsJson();
        builder.Property(dataset => dataset.Stats).AsJson();

        // A name is unique among the owner's datasets that are not deleted, whatever its case (FR-DS-001).
        builder.HasIndex(dataset => new { dataset.WorkspaceId, dataset.OwnerUserId, dataset.NameKey }).IsUnique().HasFilter("deleted_at IS NULL").HasDatabaseName("ix_datasets_owner_name");
        builder.HasIndex(dataset => new { dataset.WorkspaceId, dataset.DeletedAt });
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
            .Select(dataset => new { dataset.WorkspaceId, dataset.OwnerUserId, dataset.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.WorkspaceId, Kind, id.ToString(), found.OwnerUserId, found.SharingScope);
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
                yield return OutgoingEvent.Of(new DatasetUpdated(changed.Dataset, changed.Workspace, changed.Scope, changed.SharingChanged, changed.ParsingChanged), changed.Workspace);
                break;
            case DatasetRemoved removed:
                yield return OutgoingEvent.Of(new DatasetDeleted(removed.Dataset, removed.Workspace), removed.Workspace);
                break;
        }
    }
}
