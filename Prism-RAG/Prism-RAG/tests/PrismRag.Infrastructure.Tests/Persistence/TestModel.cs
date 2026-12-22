using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Persistence;

/// <summary>The module of the test model.</summary>
public sealed class TestPersistenceModule : IPersistenceModule
{
    public static string Name => "test";
}

/// <summary>A strongly typed id declared outside the shared kernel, as a module's would be.</summary>
public readonly record struct WidgetId(Guid Value) : IStronglyTypedId<WidgetId>
{
    public static string Prefix => "wid";

    public static WidgetId FromGuid(Guid value) => new(value);

    public static WidgetId New() => new(IdFactory.System.NewGuid());
}

public sealed record WidgetRenamed(string Name, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>The integration event a rename becomes.</summary>
public sealed record WidgetWasRenamed(string Name) : IIntegrationEventPayload
{
    public static string EventType => "test.widget_renamed";
}

/// <summary>Another integration event, which no test consumer subscribes to.</summary>
public sealed record WidgetWasAudited(string Name) : IIntegrationEventPayload
{
    public static string EventType => "test.widget_audited";
}

/// <summary>Maps every rename to an integration event, and a rename to "audited" to a second one as well.</summary>
public sealed class WidgetEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is WidgetRenamed renamed)
        {
            yield return OutgoingEvent.Of(new WidgetWasRenamed(renamed.Name));
            if (renamed.Name == "audited")
            {
                yield return OutgoingEvent.Of(new WidgetWasAudited(renamed.Name));
            }
        }
    }
}

public sealed class WidgetSettings : IVersionedDocument
{
    public int SchemaVersion { get; set; } = 2;

    public int MaxItems { get; set; }

    public string? DisplayColour { get; set; }

    public WidgetLimits? Limits { get; set; }
}

public sealed class WidgetLimits
{
    public int HardCap { get; set; }
}

/// <summary>An aggregate with every feature the conventions handle.</summary>
public sealed class Widget : AggregateRoot<WidgetId>, IAuditable
{
    public Widget(WidgetId id, string name)
        : base(id)
    {
        Name = name;
    }

    private Widget()
        : base(default)
    {
    }

    public string Name { get; private set; } = string.Empty;

    public WidgetId? ParentId { get; set; }

    public WorkspaceId Workspace { get; set; }

    public WidgetSettings? Settings { get; set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; private set; }

    public string UpdatedBy { get; private set; } = string.Empty;

    public void Rename(string name, DateTimeOffset at)
    {
        Name = name;
        AddDomainEvent(new WidgetRenamed(name, at));
    }
}

/// <summary>A workspace-owned entity, for the tenancy tests.</summary>
public sealed class Note(Guid id, string text) : IWorkspaceOwned
{
    public Guid Id { get; private set; } = id;

    public string Text { get; set; } = text;

    public WorkspaceId WorkspaceId { get; set; }
}

[EntityConfigurationFor(typeof(TestDbContext))]
internal sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder) => builder.HasKey(note => note.Id);
}

/// <summary>A row an event consumer writes, in the same transaction as its inbox record.</summary>
public sealed class WidgetLogEntry(Guid id, string text)
{
    public Guid Id { get; private set; } = id;

    public string Text { get; private set; } = text;
}

[EntityConfigurationFor(typeof(TestDbContext))]
internal sealed class WidgetConfiguration : IEntityTypeConfiguration<Widget>
{
    public void Configure(EntityTypeBuilder<Widget> builder)
    {
        builder.HasKey(widget => widget.Id);
        builder.Ignore(widget => widget.DomainEvents);
        builder.OwnsJson(widget => widget.Settings, settings => settings.OwnsOne(document => document.Limits));
    }
}

[EntityConfigurationFor(typeof(TestDbContext))]
internal sealed class WidgetLogEntryConfiguration : IEntityTypeConfiguration<WidgetLogEntry>
{
    public void Configure(EntityTypeBuilder<WidgetLogEntry> builder) => builder.HasKey(entry => entry.Id);
}

public sealed class TestDbContext(DbContextOptions<TestDbContext> options) : ModuleDbContext<TestPersistenceModule>(options)
{
    public DbSet<Widget> Widgets => Set<Widget>();

    public DbSet<WidgetLogEntry> Log => Set<WidgetLogEntry>();

    public DbSet<Note> Notes => Set<Note>();

    public static TestDbContext Create(string connectionString, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<TestDbContext>().UsePrismRagPostgres<TestDbContext>(connectionString);
        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new TestDbContext((DbContextOptions<TestDbContext>)builder.Options);
    }

    /// <summary>A context whose model can be inspected without a server: building a model does not connect.</summary>
    public static TestDbContext Offline() => Create("Host=localhost;Database=never_opened");
}

/// <summary>A context that maps an entity of another assembly, which a module's context must not.</summary>
public sealed class TrespassingDbContext(DbContextOptions<TrespassingDbContext> options) : ModuleDbContext<TestPersistenceModule>(options)
{
    public static TrespassingDbContext Offline() =>
        new((DbContextOptions<TrespassingDbContext>)new DbContextOptionsBuilder<TrespassingDbContext>()
            .UsePrismRagPostgres<TrespassingDbContext>("Host=localhost;Database=never_opened")
            .Options);

    protected override void ConfigureModule(ModelBuilder modelBuilder) => modelBuilder.Entity<SchemaInfoRecord>().HasKey(record => record.Component);
}

/// <summary>A PostgreSQL server for the persistence tests, shared by the classes of the collection.</summary>
[CollectionDefinition(Name)]
public sealed class PersistenceDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Persistence database";
}

/// <summary>A fresh database with the test model's tables and the platform's (the outbox and the inbox), for one test.</summary>
public static class TestDatabases
{
    public static async Task<string> CreateAsync(PostgresFixture server)
    {
        var connectionString = await server.CreateDatabaseAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using (var context = TestDbContext.Create(connectionString))
        {
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        await using var platform = new InfrastructureDbContext(
            (DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(connectionString).Options);
        await platform.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(TestContext.Current.CancellationToken);
        return connectionString;
    }
}

public sealed class FixedActor(string id) : ICurrentActor
{
    public string Id => id;
}
