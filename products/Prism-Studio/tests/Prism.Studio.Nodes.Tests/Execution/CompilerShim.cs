using Prism.Studio.Canvas;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Tests;

/// <summary>The moved tests' name for the wiring: the received compiler's methods, over <see cref="FlowWiring"/>.</summary>
internal sealed class CanvasCompiler(NodeFactories factories)
{
    public CompiledWorkflow Compile(CanvasDocument document, WorkspaceId workspace, IServiceProvider services) =>
        new FlowWiring(factories).Wire(document, "test", workspace, services, run: null, forRun: false);

    public CompiledWorkflow CompileForRun(CanvasDocument document, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run = null) =>
        new FlowWiring(factories).Wire(document, "test", workspace, services, run);

    public CompiledWorkflow CompileItemBody(CanvasDocument document, string containerId, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run = null) =>
        new FlowWiring(factories).WireItemBody(document, "test", containerId, workspace, services, run);
}
