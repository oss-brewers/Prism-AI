using System.Text.Json;
using NSubstitute;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Templates.Contracts;

namespace PrismRag.Compilation.Tests;

/// <summary>
/// A compilation template as compiling reads it (C7.1): its compilers in the order of the artifact kinds, each with the
/// settings of its entry and nothing of the template's own keys, its model, and a warning for a compiler this host does not
/// have. Compilation template groups were replaced by these templates.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CompilationTemplatePlanTests
{
    private static readonly CompilationTemplates _templates = new(Substitute.For<ITemplateResolver>(), new CompilerRegistry([new StubDatasetCompiler(), new StubDocumentCompiler()]));

    private static ResolvedTemplate Template(object document) =>
        new(new TemplateVersionId(Guid.CreateVersion7()), TemplateKind.Compilation, "contracts-graph", 2, new string('a', 64), JsonSerializer.SerializeToElement(document));

    [Fact]
    public void The_compilers__come_in_the_order_of_their_kinds__with_their_settings__and_the_templates_model()
    {
        var template = Template(new
        {
            template = "prism.rag/1.0",
            kind = "compilation",
            model = "route:compilation",
            compilers = new object[]
            {
                new { compiler = "stub.wiki", scope = "dataset", ontology = "builtin/legal@1" },
                new { compiler = "stub.page_index", depth = 3, globalRules = "Be brief." },
            },
        });

        var plan = _templates.Plan(template);

        plan.TemplateVersion.Should().Be(template.Id.Value);
        plan.Model.Should().Be("route:compilation");
        plan.Entries.Select(entry => entry.Kind).Should().Equal(ArtifactKinds.PageIndex, ArtifactKinds.Wiki);
        plan.Of(ArtifactKinds.PageIndex)!.Settings.GetRawText().Should().Be("""{"depth":3,"globalRules":"Be brief."}""");
        plan.Of(ArtifactKinds.Wiki)!.Settings.GetRawText().Should().Be("""{"ontology":"builtin/legal@1"}""", "the compiler and its scope are the template's, not the compiler's settings");
        plan.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void A_compiler_this_host_does_not_have__is_left_out_with_a_warning__and_no_model_is_the_default()
    {
        var plan = _templates.Plan(Template(new { template = "prism.rag/1.0", kind = "compilation", compilers = new object[] { new { compiler = "compilation.timeline" }, new { compiler = "stub.page_index" } } }));

        plan.Model.Should().BeNull();
        plan.Entries.Select(entry => entry.Compiler.Descriptor.Id).Should().Equal("stub.page_index");
        plan.Of(ArtifactKinds.Timeline).Should().BeNull();
        plan.Warnings.Should().ContainSingle().Which.Code.Should().Be("compilation.compiler_missing");
    }
}
