using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Sandbox;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents sandbox probe</c> (SBX-3; design 10, section 2; design 11, section 10; WP-8.5): runs the isolation probe of every
/// sandbox provider the host's composition registers, on this machine, and prints the level each establishes beside the level its configuration
/// names and the deployment's minimum. The level printed is the provider's own probe's, never the configured one. It fails when a probe fails, and
/// when no provider reaches the minimum, since a code tool could then run nowhere.</summary>
internal static class SandboxProbeCommand
{
    public static CliCommand Command { get; } = new("sandbox probe", "Runs each configured sandbox provider's isolation probe and prints the level it establishes on this machine.",
        [.. ComposedServices.Options], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        await using var composed = ComposedServices.Create(host, arguments);
        var providers = composed.Services.GetServices<ISandboxProvider>().ToList();
        var options = composed.Services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        var minimum = options.Sandbox.EffectiveMinimum(options.Tenancy);
        if (providers.Count == 0)
        {
            return new CliResult(PrismAgentsCli.Failure, new JsonObject { ["minimum"] = minimum.ToString(), ["providers"] = new JsonArray() },
            [
                composed.HostName is null
                    ? "No sandbox provider is configured: sandbox providers are registered in code, so give the host's assembly with --host."
                    : $"The composition of {composed.HostName} registers no sandbox provider: no code tool can run.",
            ]);
        }

        var results = new JsonArray();
        var text = new List<string> { $"The deployment's minimum isolation is {minimum}." };
        var failed = false;
        var adequate = false;
        foreach (var provider in providers)
        {
            var descriptor = provider.Descriptor;
            var configured = descriptor.ConfiguredIsolation?.ToString() ?? "(not named)";
            try
            {
                var level = await provider.ProbeIsolationAsync(ct);
                var meets = level.Satisfies(minimum);
                adequate |= meets;
                results.Add(new JsonObject
                {
                    ["provider"] = descriptor.Id,
                    ["probed"] = level.ToString(),
                    ["configured"] = descriptor.ConfiguredIsolation?.ToString(),
                    ["meetsMinimum"] = meets,
                    ["languages"] = new JsonArray([.. descriptor.Languages.Select(l => JsonValue.Create(l))]),
                });
                text.Add($"  {descriptor.Id}: {level} established on this machine (configured {configured}); {(meets ? "meets" : "below")} the minimum.");
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failed = true;
                results.Add(new JsonObject { ["provider"] = descriptor.Id, ["configured"] = descriptor.ConfiguredIsolation?.ToString(), ["error"] = e.Message });
                text.Add($"  {descriptor.Id}: the probe failed (configured {configured}): {e.Message}");
            }
        }

        if (!adequate && !failed)
        {
            text.Add($"No provider establishes {minimum} here: a code tool would be refused.");
        }

        return new CliResult(failed || !adequate ? PrismAgentsCli.Failure : PrismAgentsCli.Success,
            new JsonObject { ["minimum"] = minimum.ToString(), ["host"] = composed.HostName, ["providers"] = results }, text);
    }
}
