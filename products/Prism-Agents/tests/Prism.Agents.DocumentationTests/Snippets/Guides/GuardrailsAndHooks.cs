using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Agents.Guardrails;
using Prism.Agents.Hooks;
using Prism.Agents.Runs;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/guardrails-and-hooks.md.
internal static partial class GuardrailsAndHooks
{
    #region input-guardrail
    // Blocks input that carries something shaped like a card number before any model sees it.
    internal sealed partial class NoCardNumbers : IInputGuardrail
    {
        public string Id => "no-card-numbers";

        public ValueTask<GuardrailVerdict> CheckAsync(InputGuardrailContext context, CancellationToken ct) =>
            ValueTask.FromResult<GuardrailVerdict>(CardNumber().IsMatch(context.Text)
                ? new GuardrailVerdict.Block("The message contains a card number. Remove it and try again.")
                : GuardrailVerdict.Allowed);

        [GeneratedRegex(@"\b(?:\d[ -]?){13,19}\b")]
        private static partial Regex CardNumber();
    }
    #endregion

    #region tool-guardrail
    // Sends large refunds to a person instead of letting the model decide.
    internal sealed class LargeRefunds : IToolCallGuardrail
    {
        public string Id => "large-refunds";

        public ValueTask<GuardrailVerdict> CheckAsync(ToolCallGuardrailContext context, CancellationToken ct)
        {
            if (context.Tool.Name == "refund_order"
                && context.Arguments.TryGetProperty("amount", out var amount)
                && amount.GetDecimal() > 500m)
            {
                return ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Escalate("A refund above 500 needs a person."));
            }

            return ValueTask.FromResult(GuardrailVerdict.Allowed);
        }
    }
    #endregion

    #region output-guardrail
    // Replaces an internal host name in the answer.
    internal sealed class NoInternalHosts : IOutputGuardrail
    {
        public string Id => "no-internal-hosts";

        public ValueTask<GuardrailVerdict> CheckAsync(OutputGuardrailContext context, CancellationToken ct) =>
            ValueTask.FromResult<GuardrailVerdict>(context.Output?.Contains("intranet.corp", StringComparison.OrdinalIgnoreCase) == true
                ? new GuardrailVerdict.Change(JsonSerializer.SerializeToElement(context.Output.Replace("intranet.corp", "[internal]", StringComparison.OrdinalIgnoreCase)), "Internal host name removed.")
                : GuardrailVerdict.Allowed);
    }
    #endregion

    public static void Register(PrismAgentsBuilder agents)
    {
        #region register-guardrails
        // For every agent of the deployment:
        agents.AddGuardrail(new NoCardNumbers());

        // For one agent:
        agents.AddAgent("support", agent => agent
            .WithInstructions("You help customers with their orders.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTool(ToolFunctions.Create(Tools.RefundOrder, "refund_order"), ToolRisk.StateChanging)
            .AddGuardrail(new LargeRefunds(), escalateTo: rule => rule.AssignTo("group:refund-leads"))
            .AddGuardrail(new NoInternalHosts())
            .ReleaseOutput(OutputRelease.AfterGuardrails));
        #endregion
    }

    #region hook
    // Adds the customer's tier to every run's input, and records each refund call.
    internal sealed class SupportHooks : IRunHook, IToolCallHook
    {
        public ValueTask<HookDecision<RunEdit>> BeforeRunAsync(RunHookContext context, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<RunEdit>.Change(new RunEdit
            {
                Input = [new(Microsoft.Extensions.AI.ChatRole.System, "The customer is on the gold tier."), .. context.Input],
            }));

        public ValueTask<HookDecision<RunOutputEdit>> AfterRunAsync(RunHookContext context, RunResult result, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<RunOutputEdit>.Continue);

        public ValueTask<HookDecision<ToolCallEdit>> BeforeToolCallAsync(ToolCallHookContext context, CancellationToken ct) =>
            ValueTask.FromResult(context.Tool == "refund_order" && context.Risk == ToolRisk.Destructive
                ? HookDecision<ToolCallEdit>.Veto("Refunds may not be destructive here.")
                : HookDecision<ToolCallEdit>.Continue);

        public ValueTask<HookDecision<ToolResultEdit>> AfterToolCallAsync(ToolCallHookContext context, ToolResult result, CancellationToken ct) =>
            ValueTask.FromResult(HookDecision<ToolResultEdit>.Continue);
    }
    #endregion

    public static void RegisterHooks(PrismAgentsBuilder agents)
    {
        #region register-hooks
        var hooks = new SupportHooks();
        agents.AddAgent("support", agent => agent
            .WithInstructions("You help customers with their orders.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddHook((IRunHook)hooks)
            .AddHook((IToolCallHook)hooks)
            .WithHookTimeout(TimeSpan.FromSeconds(5)));
        #endregion
    }
}
