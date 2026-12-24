using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Infrastructure;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// The sandbox configuration (FR-ADM-004), the platform administrators': <c>/api/v1/admin/sandbox</c> (the selection and
/// its settings), <c>/providers</c> (each provider and its settings schema) and <c>/api/v1/admin/sandbox:test</c>.
/// </summary>
internal sealed class SandboxEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var sandbox = endpoints.MapApiGroup("admin/sandbox", "Administration").Protected();
        sandbox.MapGet("/providers", async (SandboxAdministration administration, HttpContext context) => Results.Ok(await administration.ProvidersAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListSandboxProviders").Produces<IReadOnlyList<SandboxProviderResponse>>().RequirePlatformAdmin("The code sandbox providers and their settings.");
        sandbox.MapGet("/", async (SandboxAdministration administration, HttpContext context) => Results.Ok(await administration.GetAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("GetSandboxConfiguration").Produces<SandboxConfigurationResponse>().RequirePlatformAdmin("The code sandbox that runs code, and its settings.");
        sandbox.MapPut("/", async (SaveSandboxConfigurationRequest request, SandboxAdministration administration, HttpContext context) =>
                (await administration.SaveAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SaveSandboxConfiguration").Produces<SandboxConfigurationResponse>().RequirePlatformAdmin("Selects the code sandbox and saves its settings.").Audited("sandbox.configure");

        var test = endpoints.MapApiGroup("admin/sandbox:test", "Administration").Protected();
        test.MapPost("/", async (TestSandboxRequest request, SandboxAdministration administration, HttpContext context) =>
                (await administration.TestAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("TestSandbox").Produces<SandboxTestResponse>().RequirePlatformAdmin("Runs a trivial script in a code sandbox.");
    }
}
