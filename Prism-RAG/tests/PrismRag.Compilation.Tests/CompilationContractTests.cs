using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Testing.ApiHost;

namespace PrismRag.Compilation.Tests;

/// <summary>The module's database model against its migrations: every table, column, length and index.</summary>
[Trait("Category", "Unit")]
public sealed class CompilationModelTests
{
    [Fact]
    public async Task The_model__matches_its_last_migration()
    {
        await using var context = ModuleContexts.Compilation("Host=localhost;Database=never_opened");

        context.Database.HasPendingModelChanges().Should().BeFalse("a change of the model needs a migration");
    }
}

/// <summary>The module's routes as the API description has them, and the audit of its changes.</summary>
[Trait("Category", "Component")]
public sealed class CompilationContractTests(CompilationApiHost host) : IClassFixture<CompilationApiHost>
{
    [Fact]
    public void The_routes__are_those_of_the_api_description()
    {
        ModuleRoutes.Mapped(host.Host, "Compilation").Should().HaveCount(18).And.Equal(ModuleRoutes.Described("Compilation"));
    }

    [Fact]
    public void Every_change__is_audited_under_a_name_of_its_own()
    {
        ModuleRoutes.Audited(host.Host, "Compilation").Should().Equal(
            "CreateCompilationTemplateGroup: compilation.template_group_create of ",
            "DeleteArtifact: compilation.artifact_delete of dataset",
            "DeleteCompilationTemplateGroup: compilation.template_group_delete of compilation_template_group",
            "RegenerateArtifacts: compilation.regenerate of dataset",
            "UpdateArtifact: compilation.artifact_update of dataset",
            "UpdateCompilationTemplateGroup: compilation.template_group_update of compilation_template_group");
    }
}
