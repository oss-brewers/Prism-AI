using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator.Tests.MySql;

/// <summary>
/// The MySQL migrations are generated from the same model as PostgreSQL's, adapted by <see cref="MySqlModelCustomizer"/>:
/// nothing differs between each module's model and its MySQL snapshot, and the adaptation leaves nothing of PostgreSQL's.
/// Building a model and comparing it with the snapshot needs no server.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MySqlModelTests
{
    private const string DesignTime = InfrastructureDesignTimeFactory.DesignTimeConnectionString;

    public static TheoryData<string> Modules => [.. MySqlModuleContexts.All.Select(module => module.Module)];

    [Theory]
    [MemberData(nameof(Modules))]
    public void Migrations__every_module__match_its_model_with_nothing_pending(string module)
    {
        using var context = Create(module);

        context.Database.HasPendingModelChanges().Should().BeFalse($"the MySQL migrations of '{module}' are generated from its current model: add a migration to PrismRag.Infrastructure.Migrations.MySql with dotnet ef");
        context.Database.GetMigrations().Should().NotBeEmpty();
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Model__every_module__keeps_nothing_of_postgresql(string module)
    {
        using var context = Create(module);
        var model = context.GetService<IDesignTimeModel>().Model;

        var annotations = model.GetAnnotations()
            .Concat(model.GetEntityTypes().SelectMany(type => type.GetAnnotations()
                .Concat(type.GetProperties().SelectMany(property => property.GetAnnotations()))
                .Concat(type.GetIndexes().SelectMany(index => index.GetAnnotations()))));
        var columnTypes = model.GetEntityTypes().SelectMany(type => type.GetProperties()).Select(property => property.GetColumnType());

        annotations.Should().NotContain(annotation => annotation.Name.StartsWith("Npgsql:", StringComparison.Ordinal));
        columnTypes.Should().NotContain(type => type == "jsonb" || type == "citext" || type == "xid" || type.EndsWith("[]", StringComparison.Ordinal));
        model.GetSequences().Should().BeEmpty();
        model.GetEntityTypes().SelectMany(type => type.GetIndexes()).Should().OnlyContain(index => index.GetFilter() == null);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void RowVersion__every_entity_with_one__keeps_it_in_row_version_written_by_the_application(string module)
    {
        using var context = Create(module);

        var versions = context.Model.GetEntityTypes().Select(type => type.FindProperty(ConcurrencyToken.PropertyName)).OfType<IProperty>().ToList();

        versions.Should().NotBeEmpty();
        versions.Should().OnlyContain(property => property.IsConcurrencyToken && property.ValueGenerated == ValueGenerated.Never && property.GetColumnName() == "row_version");
    }

    [Fact]
    public void Model__unique_indexes_mysql_cannot_say__are_listed_for_the_migrations()
    {
        var listed = MySqlModuleContexts.All
            .Select(module => { using var context = Create(module.Module); return context.GetService<IDesignTimeModel>().Model.FindAnnotation(MySqlModelCustomizer.FilteredUniqueIndexesAnnotation)?.Value as string; })
            .OfType<string>()
            .SelectMany(value => value.Split("; "))
            .Order(StringComparer.Ordinal)
            .ToList();

        listed.Should().Equal(
            "artifacts.ix_artifacts_dataset_id_kind_document_id_slug (dataset_id, kind, document_id, slug) NULLS NOT DISTINCT (document_id)",
            "compile_backlog.ix_compile_backlog_dataset_id_kind_document_id (dataset_id, kind, document_id) NULLS NOT DISTINCT (document_id)",
            "datasets.ix_datasets_owner_name (workspace_id, owner_user_id, name_key) WHERE deleted_at IS NULL",
            "files.ix_files_workspace_id_folder_id_name_key (workspace_id, folder_id, name_key) NULLS NOT DISTINCT (folder_id)",
            "folders.ix_folders_workspace_id_parent_id_name_key (workspace_id, parent_id, name_key) NULLS NOT DISTINCT (parent_id)",
            "ingestion_runs.ix_ingestion_runs_active_document (document_id) WHERE status IN ('queued', 'running')",
            "sync_runs.ix_sync_runs_one_running_per_link (link_id) WHERE status = 'running'",
            "workspaces.ix_workspaces_personal_owner (owner_user_id) WHERE is_personal AND deleted_at IS NULL");
    }

    [Fact]
    public void Model__strings__compare_byte_for_byte_but_the_case_insensitive_ones_of_postgresql()
    {
        using var identity = Create("identity");

        var users = identity.GetService<IDesignTimeModel>().Model.GetEntityTypes().Single(type => !type.IsOwned() && type.GetTableName() == "users");
        var email = users.FindProperty("Email")!;
        var name = users.FindProperty("DisplayName")!;

        email.GetCollation().Should().Be(MySqlModelCustomizer.CaseInsensitiveCollation);
        name.GetCollation().Should().Be(MySqlModelCustomizer.BinaryCollation);
    }

    private static DbContext Create(string module) =>
        MySqlModuleContexts.All.Single(entry => entry.Module == module).Create(DesignTime);
}
