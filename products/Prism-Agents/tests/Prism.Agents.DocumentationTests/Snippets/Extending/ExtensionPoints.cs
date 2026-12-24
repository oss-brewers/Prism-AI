using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Prism.Agents.Diagnostics;
using Prism.Agents.Guardrails;
using Prism.Agents.Hosting;
using Prism.Agents.Memory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DocumentationTests.Snippets.Extending;

// The worked examples of docs/extending/README.md. Each region is shown on the page.
internal static class ExtensionPoints
{
    #region lifecycle-handler
    // Told of each lifecycle event of every run: started, suspended, resumed, completed, failed, cancelled, approval requested and decided.
    // A handler that fails does not fail the run; the run host retries it, and DeliveryId lets the receiver drop a repeat.
    public sealed class RunNotifier(ILogger<RunNotifier> logger) : IRunLifecycleHandler
    {
        public ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
        {
            if (lifecycleEvent.Kind is RunLifecycleKind.Failed or RunLifecycleKind.ApprovalRequested)
            {
                logger.LogInformation("Run {Run} of {Tenant}: {Kind} (delivery {Delivery})", lifecycleEvent.Run, lifecycleEvent.Tenant, lifecycleEvent.Kind, lifecycleEvent.DeliveryId);
            }

            return ValueTask.CompletedTask;
        }
    }
    #endregion

    #region health-check
    // A component's check, added to the host's health checks by AddPrismAgentsHealthChecks with a time limit. Required checks are tagged
    // "ready"; optional ones "optional", and are never worse than degraded.
    public sealed class CrmHealthCheck(HttpClient crm) : IComponentHealthCheck
    {
        public string Name => "my-crm";

        public bool Required => false;

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            using var response = await crm.GetAsync(new Uri("health", UriKind.Relative), cancellationToken);
            return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded("The CRM does not answer.");
        }
    }
    #endregion

    #region guardrail
    // An input guardrail: blocks a request that carries what looks like a card number, before the model sees it.
    public sealed class CardNumberGuardrail : IInputGuardrail
    {
        public string Id => "no-card-numbers";

        public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) =>
            ValueTask.FromResult(System.Text.RegularExpressions.Regex.IsMatch(context.Text, @"\b(?:\d[ -]?){13,19}\b")
                ? new GuardrailVerdict.Block("The request holds what looks like a card number.")
                : GuardrailVerdict.Allowed);
    }
    #endregion

    #region eraser
    // What your own store keeps of a user, erased when the user's data or memory is deleted, or the tenant is.
    public sealed class ProfileEraser(IProfileStore profiles) : IUserDataEraser
    {
        public ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct) => profiles.DeleteAsync(tenant.Value, user.Value, ct);

        public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct) => profiles.DeleteTenantAsync(tenant.Value, ct);
    }

    public interface IProfileStore
    {
        public ValueTask DeleteAsync(string tenant, string user, CancellationToken ct);

        public ValueTask DeleteTenantAsync(string tenant, CancellationToken ct);
    }
    #endregion

    public static void Register(IServiceCollection services, IProfileStore profiles)
    {
        #region register
        services.AddSingleton<IRunLifecycleHandler, RunNotifier>();
        services.AddHttpClient<CrmHealthCheck>(c => c.BaseAddress = new Uri("https://crm.example/"));
        services.AddSingleton<IComponentHealthCheck>(sp => sp.GetRequiredService<CrmHealthCheck>());
        services.AddPrismAgents()
            .AddGuardrail(new CardNumberGuardrail())
            .AddUserDataEraser(new ProfileEraser(profiles));
        #endregion
    }
}
