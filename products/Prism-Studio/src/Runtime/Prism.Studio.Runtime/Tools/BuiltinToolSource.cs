using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime.Tools;

/// <summary>The <c>builtin</c> source (L05, section 7): <c>http_fetch</c>, <c>file_read</c>, <c>file_write</c> and <c>file_list</c> of
/// <c>PrismAI.Agents.Tools</c>, made for each run by Prism-Agents' own provider, behind the plan's descriptor. Settings: <c>tool</c>, and for
/// <c>http_fetch</c> the <c>hosts</c> it may reach.</summary>
public sealed class BuiltinToolSource : IToolSource
{
    /// <summary>The tools this source has.</summary>
    public static readonly IReadOnlyList<string> Tools = ["http_fetch", "file_read", "file_write", "file_list"];

    /// <inheritdoc />
    public string Kind => "builtin";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["tool"], "properties": {
            "tool": { "enum": ["http_fetch", "file_read", "file_write", "file_list"] },
            "hosts": { "type": "array", "items": { "type": "string" } } } }
        """);

    /// <inheritdoc />
    public IReadOnlyList<BuiltinTool> BuiltIns { get; } = [.. BuiltInTools.Create(b => b.AddHttpFetch(_ => { }).AddFileRead().AddFileWrite().AddFileList()).Describe()
        .OrderBy(d => d.Name, StringComparer.Ordinal)
        .Select(d => new BuiltinTool(d.Name.Replace('_', '-'), JsonSerializer.SerializeToElement(new { tool = d.Name }), new ToolDescriptorPlan
        {
            Name = d.Name,
            Description = d.Description,
            ParameterSchema = d.ParameterSchema,
            Risk = d.Risk.ToString(),
            TimeoutSeconds = (int)Math.Ceiling(d.Timeout.TotalSeconds),
            MaxResultBytes = d.MaxResultBytes,
            OnOverflow = d.OnOverflow.ToString(),
            ErrorsEndRun = d.ErrorsEndRun,
            ParallelSafe = d.ParallelSafe,
            RequiresSandbox = d.RequiresSandbox,
            CredentialKinds = d.CredentialKinds,
        }))];

    /// <inheritdoc />
    public async ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var name = Name(tool);
        var provider = BuiltInTools.Create(b =>
        {
            _ = name switch
            {
                "http_fetch" => b.AddHttpFetch(o =>
                {
                    foreach (var host in Hosts(tool))
                    {
                        o.AllowedHosts.Add(host);
                    }
                }),
                "file_read" => b.AddFileRead(),
                "file_write" => b.AddFileWrite(),
                _ => b.AddFileList(),
            };
        });
        var context = new ToolActivationContext(new TenantId(activation.Workspace.Value), new Prism.Agents.RunId(activation.Run?.Value ?? "run_none"),
            activation.Agent ?? string.Empty, null, activation.Services);
        return (await provider.CreateToolsAsync(context, ct)).Single(f => f.Name == name);
    }

    /// <inheritdoc />
    public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var name = Name(tool);
        return ValueTask.FromResult(new ToolTestResult(true, $"The built-in tool {name} needs no test."));
    }

    private static string Name(ToolPlan tool) =>
        tool.Source.Settings.ValueKind == JsonValueKind.Object && tool.Source.Settings.TryGetProperty("tool", out var name) && name.GetString() is { } text && Tools.Contains(text)
            ? text
            : throw new AgentBuildException(new Error("studio.runtime.tool_settings", $"The tool '{tool.Ref}' names no built-in tool: one of {string.Join(", ", Tools)}.", ErrorKind.Unprocessable));

    private static IEnumerable<string> Hosts(ToolPlan tool) =>
        tool.Source.Settings.TryGetProperty("hosts", out var hosts) && hosts.ValueKind == JsonValueKind.Array
            ? hosts.EnumerateArray().Select(h => h.GetString()!).Where(h => !string.IsNullOrWhiteSpace(h))
            : [];
}
