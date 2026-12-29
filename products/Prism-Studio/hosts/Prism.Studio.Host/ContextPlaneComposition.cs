using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway.Hosting;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Runtime.Secrets;

namespace Prism.Studio.Host;

/// <summary>The context plane in the host (T10.1; L06, section 1), composed only when the deployment enables it. The host has no compile-time reference
/// to Prism.Studio.Planes.Context unless it is built with <c>-p:PrismStudioContext=true</c>: the package is found by name, in the host's dependencies
/// or beside its assembly, so that a host without a context layer carries nothing of it and one with the plane off loads nothing of it (STU-PLT-4;
/// <c>test-without-context</c>; T9's milestone, whose host folder holds nothing of the context packages).</summary>
internal static class ContextPlaneComposition
{
    /// <summary>The package's assembly.</summary>
    public const string AssemblyName = "Prism.Studio.Planes.Context";

    /// <summary>The context nodes' assembly (T10.5), which the runtime role loads with the plane.</summary>
    public const string NodesAssemblyName = "Prism.Studio.Nodes.Context";

    /// <summary>Registers the context plane, and a reader of bindings' credentials over the host's secret provider where it has one; for the runtime
    /// role, the context nodes too, so that an agent with knowledge or memory builds.</summary>
    public static void Add(WebApplicationBuilder builder, bool runtime = false)
    {
        var assembly = Load() ?? throw new StudioConfigurationException(
        [
            $"'Prism:Studio:Planes:Context:Enabled' is true, and the host has no context plane: build it with -p:PrismStudioContext=true, or put {AssemblyName}.dll beside it.",
        ]);
        var add = assembly.GetType("Prism.Studio.Planes.Context.ContextPlaneServiceCollectionExtensions", throwOnError: true)!
            .GetMethod("AddPrismStudioContextPlane", [typeof(IServiceCollection), typeof(IConfiguration)])
            ?? throw new StudioConfigurationException([$"{AssemblyName} has no AddPrismStudioContextPlane: it is not the version this host was built with."]);
        add.Invoke(null, [builder.Services, builder.Configuration]);
        builder.Services.TryAddSingleton<IWorkspaceSecretReader>(sp => new SecretProviderReader(sp.GetService<ISecretProvider>()));
        if (!runtime)
        {
            return;
        }

        var nodes = Load(NodesAssemblyName) ?? throw new StudioConfigurationException(
        [
            $"'Prism:Studio:Planes:Context:Enabled' is true, and the runtime has no context nodes: build the host with -p:PrismStudioContext=true, or put {NodesAssemblyName}.dll beside it.",
        ]);
        var addNodes = nodes.GetType("Prism.Studio.Nodes.Context.ContextNodesServiceCollectionExtensions", throwOnError: true)!
            .GetMethod("AddStudioContextNodes", [typeof(IServiceCollection)])
            ?? throw new StudioConfigurationException([$"{NodesAssemblyName} has no AddStudioContextNodes: it is not the version this host was built with."]);
        addNodes.Invoke(null, [builder.Services]);
    }

    private static Assembly? Load(string name = AssemblyName)
    {
        try
        {
            return Assembly.Load(new AssemblyName(name));
        }
        catch (FileNotFoundException)
        {
            var beside = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            return File.Exists(beside) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(beside) : null;
        }
    }

    /// <summary>Reads a binding's credential by its name at each call, as the runtime reads a tool's (L08, section 5).</summary>
    private sealed class SecretProviderReader(ISecretProvider? provider) : IWorkspaceSecretReader
    {
        public async ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct)
        {
            var secrets = provider ?? throw new Planes.PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "This host has no secret provider to read the binding's credential from."));
            return (await secrets.GetAsync(new SecretReference(SecretReader.ReferenceOf(workspace, name)), workspace.Value, ct)).Reveal();
        }
    }
}
