using System.Diagnostics.CodeAnalysis;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// What an edge of a canvas carries (design document 04, section 5.1), and so what the executor of every node handles: which node finished, on which output port, and at which
/// step of the run. Data does not travel along edges; it lives in workflow state.
/// </summary>
/// <param name="FromNodeId">The node that finished.</param>
/// <param name="Port">The output port it chose.</param>
/// <param name="Step">How many nodes have run before the one it activates.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeActivation(string FromNodeId, string Port, int Step);
