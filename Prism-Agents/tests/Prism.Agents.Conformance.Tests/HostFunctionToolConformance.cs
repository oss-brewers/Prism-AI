using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Tools;

namespace Prism.Agents.Conformance.Tests;

// WP-2.3: TCK-TOOL run here on host functions (plan 03, exit criterion 3), as a tool package's test project derives the suite: a provider over
// functions made with ToolFunctions.Create, one of which takes its ToolContext and one of which reads a credential it must not return.

/// <summary>A provider of host functions: an order lookup, a tool that tells who it runs for, and one that uses a credential.</summary>
public sealed class HostFunctionToolFixture : ToolProviderFixture
{
    internal const string Secret = "kit-credential-5f1c9a2e";

    public override IToolProvider Provider { get; } = new HostFunctions();

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new("find_order", new Dictionary<string, object?> { ["number"] = "ORD-1042" }),
        new("whoami", new Dictionary<string, object?>()),
        new("signed_status", new Dictionary<string, object?> { ["number"] = "ORD-1042" }),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } =
    [
        new("find_order", new Dictionary<string, object?> { ["number"] = "nope" }),
        new("find_order", new Dictionary<string, object?>()),
    ];

    public override IReadOnlyList<string> Credentials => [Secret];

    public override IServiceProvider Services { get; } = new ServiceCollection().AddSingleton(new KitCredential(Secret)).BuildServiceProvider();

    /// <summary>The credential the host gives a tool, by its services.</summary>
    public sealed record KitCredential(string Value);

    [SuppressMessage("Trimming", "IL2026", Justification = "Host functions of a test are made by reflection.")]
    [SuppressMessage("AOT", "IL3050", Justification = "Host functions of a test are made by reflection.")]
    private sealed class HostFunctions : IToolProvider
    {
        private static readonly AIFunction[] Functions =
        [
            ToolFunctions.Create(FindOrder, "find_order", "Finds an order by its number."),
            ToolFunctions.Create(WhoAmI, "whoami", "Tells which run the call is for."),
            ToolFunctions.Create(SignedStatus, "signed_status", "The status of an order, from a service that needs a credential."),
        ];

        public string Name => "host";

        public IReadOnlyList<ToolDescriptor> Describe() =>
        [
            .. Functions.Select(f => new ToolDescriptor
            {
                Name = f.Name,
                Description = f.Description,
                ParameterSchema = f.JsonSchema,
                Risk = ToolRisk.ReadOnly,
            }),
        ];

        public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AIFunction>>(Functions);

        private static object FindOrder([Description("The order number, such as ORD-1042.")] string number, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return number.StartsWith("ORD-", StringComparison.Ordinal)
                ? new { number, status = "shipped" }
                : throw new ToolException($"'{number}' is not an order number; it begins with ORD-.", "orders.invalid_number");
        }

        private static string WhoAmI(ToolContext context)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            return $"{context.Tenant}/{context.Run}/{context.CallId}";
        }

        private static JsonElement SignedStatus(string number, ToolContext context)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var credential = context.Services.GetRequiredService<KitCredential>();
            var signature = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(credential.Value + number)));
            return JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["number"] = number, ["signature"] = signature[..16] });
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class HostFunctionToolConformance(HostFunctionToolFixture fixture) : ToolProviderConformanceTests<HostFunctionToolFixture>(fixture), IClassFixture<HostFunctionToolFixture>;
