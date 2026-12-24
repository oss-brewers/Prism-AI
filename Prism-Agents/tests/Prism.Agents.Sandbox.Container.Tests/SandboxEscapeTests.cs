using Prism.Agents.Conformance.Sandbox;

namespace Prism.Agents.Sandbox.Container.Tests;

// WP-6.2 lifted Prism-RAG's escape set into this project; WP-6.9 moved it into the conformance package (SandboxEscapeTests<TFixture>), with the
// cases it adds, so that every provider runs the same set. What changed from Prism-RAG's, and why, is in the base class and the extraction
// record: the time limit and the cut of the output are named by the result's flags, the result has no Succeeded, and the list of variables is
// the fixture's.

/// <summary>WP-6.9: the sandbox escape set on the container provider, with the runtime and engine of this cell of the matrix
/// (<see cref="ContainerFixture"/>).</summary>
[Trait("Category", "Security")]
public sealed class ContainerSandboxEscapeTests(ContainerFixture fixture) : SandboxEscapeTests<ContainerFixture>(fixture), IClassFixture<ContainerFixture>;
