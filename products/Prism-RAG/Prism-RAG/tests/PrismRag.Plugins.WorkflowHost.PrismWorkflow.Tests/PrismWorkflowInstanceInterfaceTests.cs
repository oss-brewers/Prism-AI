using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Infrastructure.Api;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

/// <summary>
/// Prism Workflow's instance interface (FR-EXT-010): mapped only when it is switched on, under <c>/internal/prism-workflow</c>, for
/// platform administrators, left out of the API description, and with every route's parameters bound from the runtime's
/// own container. The host declares <see cref="WorkflowHostCapabilities.ExternalOperations"/> only then.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PrismWorkflowInstanceInterfaceTests
{
    [Fact]
    public async Task Switched_off__nothing_is_mapped__and_the_host_offers_no_operations_interface()
    {
        await using var host = Host(instanceInterface: false);
        await using var app = App(host);

        new PrismWorkflowInstanceInterface().MapEndpoints(app);

        Endpoints(app).Should().BeEmpty();
        host.Descriptor.Capabilities.Should().NotHaveFlag(WorkflowHostCapabilities.ExternalOperations);
    }

    [Fact]
    public async Task Switched_on__Prism_Workflow_s_routes_are_mapped_under_internal_prism_workflow__for_platform_administrators_alone()
    {
        await using var host = Host(instanceInterface: true);
        await using var app = App(host);

        new PrismWorkflowInstanceInterface().MapEndpoints(app);

        // Reading the endpoints builds every route's delegate, which fails for a parameter the runtime's container cannot bind.
        var endpoints = Endpoints(app);
        endpoints.Should().Contain(endpoint => endpoint.RoutePattern.RawText == "/internal/prism-workflow/instances")
            .And.Contain(endpoint => endpoint.RoutePattern.RawText == "/internal/prism-workflow/instances/{id}");
        endpoints.Should().OnlyContain(endpoint => endpoint.RoutePattern.RawText!.StartsWith(PrismWorkflowInstanceInterface.Prefix + "/", StringComparison.Ordinal));
        endpoints.Should().OnlyContain(endpoint => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == PlatformAdminEndpoint.Policy));
        endpoints.Should().OnlyContain(endpoint => endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>() != null);
        host.Descriptor.Capabilities.Should().HaveFlag(WorkflowHostCapabilities.ExternalOperations);
    }

    [Fact]
    public async Task Another_workflow_host_selected__nothing_is_mapped()
    {
        var builder = WebApplication.CreateSlimBuilder();
        await using var app = builder.Build();

        new PrismWorkflowInstanceInterface().MapEndpoints(app);

        Endpoints(app).Should().BeEmpty();
    }

    private static PrismWorkflowHost Host(bool instanceInterface) => new(
        PrismWorkflowRuntime.Create(new PrismWorkflowRuntimeParts
        {
            Options = new PrismWorkflowHostOptions { Replica = "unit", InstanceInterface = instanceInterface },

            // Nothing connects: the interface is only mapped, never called.
            Database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions { ConnectionString = "Host=localhost;Database=unused" }),
            Workflows = new KitWorkflows(),
            Checkpoints = new Prism.Workflows.Persistence.OverflowCheckpointStore(),
            RunsRole = false,
        }),
        ownsRuntime: true);

    private static WebApplication App(PrismWorkflowHost host)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IWorkflowHost>(host);
        return builder.Build();
    }

    private static List<RouteEndpoint> Endpoints(IEndpointRouteBuilder app) =>
        [.. app.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()];
}
