using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;

namespace PrismRag.Compilation.Tests;

/// <summary>The compiler kit on the stub document-scope compiler, which shows the kit's cases pass for a compiler that keeps to them.</summary>
public sealed class StubDocumentCompilerFixture : CompilerFixture
{
    public override IKnowledgeCompiler Compiler { get; } = new StubDocumentCompiler();
}

/// <summary>The compiler kit on the stub dataset-scope compiler.</summary>
public sealed class StubDatasetCompilerFixture : CompilerFixture
{
    public override IKnowledgeCompiler Compiler { get; } = new StubDatasetCompiler();
}

[Trait("Category", "Conformance")]
public sealed class StubDocumentCompilerConformance(StubDocumentCompilerFixture fixture)
    : CompilerConformanceTests<StubDocumentCompilerFixture>(fixture), IClassFixture<StubDocumentCompilerFixture>;

[Trait("Category", "Conformance")]
public sealed class StubDatasetCompilerConformance(StubDatasetCompilerFixture fixture)
    : CompilerConformanceTests<StubDatasetCompilerFixture>(fixture), IClassFixture<StubDatasetCompilerFixture>;
