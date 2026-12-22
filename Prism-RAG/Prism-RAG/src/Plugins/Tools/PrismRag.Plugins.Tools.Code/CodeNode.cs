using System.Collections.Frozen;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Code;
using PrismRag.SharedKernel.Ids;

[assembly: PrismRagPlugin(typeof(CodeToolsPlugin))]

namespace PrismRag.Plugins.Tools.Code;

/// <summary>The Code node and the code execution tool (FR-AGT-020, FR-TOOL-020).</summary>
public sealed class CodeToolsPlugin() : PrismRagPluginBase(PluginId, "Code node and tool", PortId.WorkflowNode, PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.code";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddNodeFactory<CodeNodeFactory>();
        builder.AddToolProvider<CodeExecutionToolProvider>();
    }
}

/// <summary>The languages, codes and file handling the node and the tool share.</summary>
public static partial class CodeRuns
{
    /// <summary>The languages the node offers.</summary>
    public static IReadOnlyList<string> Languages { get; } = ["python", "javascript"];

    /// <summary>The code of a run that cannot happen: no sandbox is configured.</summary>
    public const string UnavailableCode = "code.sandbox_unavailable";

    /// <summary>The code of code that failed, or ran out of time.</summary>
    public const string FailedCode = "code.failed";

    /// <summary>The code of a declared output the code did not return.</summary>
    public const string OutputMissingCode = "code.output_missing";

    /// <summary>What a user is told when no sandbox is configured (FR-TOOL-022).</summary>
    public const string Unavailable = "No code sandbox is configured, so code cannot run: a platform administrator selects one under Administration, Sandbox.";

    /// <summary>The names a node writes itself, which a declared output may not take.</summary>
    public static IReadOnlySet<string> Reserved { get; } = new HashSet<string>(["stdout", "stderr", "result", "files", "exitCode"], StringComparer.Ordinal).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Whether a text is a name an output may have.</summary>
    public static bool IsName(string name) => NamePattern().IsMatch(name);

    /// <summary>The media type of a file by its extension.</summary>
    public static string MediaType(string name) => Path.GetExtension(name).ToUpperInvariant() switch
    {
        ".TXT" or ".LOG" => "text/plain",
        ".CSV" => "text/csv",
        ".JSON" => "application/json",
        ".HTML" or ".HTM" => "text/html",
        ".MD" => "text/markdown",
        ".PNG" => "image/png",
        ".JPG" or ".JPEG" => "image/jpeg",
        ".GIF" => "image/gif",
        ".SVG" => "image/svg+xml",
        ".PDF" => "application/pdf",
        ".XLSX" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".DOCX" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _ => "application/octet-stream",
    };

    /// <summary>The end of a text, for a message.</summary>
    public static string Tail(string text) => text.Length <= 1000 ? text.Trim() : "…" + text[^1000..].Trim();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>
/// Code (FR-AGT-020): runs Python or JavaScript in the operator's sandbox with the inputs it declares (each may reference
/// variables) and the files it is given; writes the value the code returns as <c>result</c>, each output it declares by
/// name from that value, its output streams, and the files it leaves, which the run keeps as attachments. Code that
/// fails, or runs out of time, fails the node with <see cref="CodeRuns.FailedCode"/>, which its error policy may retry
/// or turn into its error port.
/// </summary>
public sealed class CodeNodeFactory : IWorkflowNodeFactory
{
    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "code",
        DisplayName = "Code",
        Category = NodeCategory.Agent,
        Description = "Runs Python or JavaScript in the sandbox and hands on what it returns.",
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "language":{"type":"string","enum":["python","javascript"],"title":"Language"},
              "code":{"type":"string","title":"Code","description":"Python: def main(**inputs) returns the result. JavaScript: function main(inputs). Input files are in /work/in; files left in the working folder come back."},
              "inputs":{"type":"object","title":"Inputs","additionalProperties":{}},
              "outputs":{"type":"array","title":"Outputs","items":{"type":"object","properties":{"name":{"type":"string"},"type":{"type":"string"}},"required":["name"]}},
              "files":{"type":"array","title":"Files","items":{"type":"object","properties":{"name":{"type":"string"},"blobKey":{"type":"string"}}}},
              "timeoutSeconds":{"type":"integer","minimum":1,"maximum":600},
              "allowNetwork":{"type":"boolean"}
            },"required":["language","code"]}
            """),
        Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
        OutputValues =
        [
            new NodeValue("result", NodeValueTypes.Any, "The value the code returned."),
            new NodeValue("stdout", NodeValueTypes.String, "What the code printed."),
            new NodeValue("stderr", NodeValueTypes.String, "What the code wrote to standard error."),
            new NodeValue("files", NodeValueTypes.Array, "The files the code left, as attachments."),
        ],
        ConfiguredValues = "outputs",
        RequiresSandbox = true,
        UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "code" }.ToFrozenDictionary(StringComparer.Ordinal),
    };

    /// <inheritdoc />
    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<PrismRag.Abstractions.Common.ValidationIssue>();
        var config = node.Config;
        if (Text(config, "language") is not { } language || !CodeRuns.Languages.Contains(language))
        {
            issues.Add(new PrismRag.Abstractions.Common.ValidationIssue("language", "The language is python or javascript."));
        }

        if (string.IsNullOrWhiteSpace(Text(config, "code")))
        {
            issues.Add(new PrismRag.Abstractions.Common.ValidationIssue("code", "The node has no code."));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in Outputs(config))
        {
            if (!CodeRuns.IsName(output) || CodeRuns.Reserved.Contains(output) || !names.Add(output))
            {
                issues.Add(new PrismRag.Abstractions.Common.ValidationIssue("outputs", $"'{output}' is not a name an output may have: letters, digits and underscores, once each, and none of {string.Join(", ", CodeRuns.Reserved)}."));
            }
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Executor(context.ExecutorId, node, context.Services);
    }

    /// <summary>The names of the outputs a node declares.</summary>
    public static IReadOnlyList<string> Outputs(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array
            ? [.. outputs.EnumerateArray().Select(output => Text(output, "name")).OfType<string>()]
            : [];

    private static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var config = execution.Inputs;
            var sandbox = await (_services.GetService<ISandboxAccess>()?.GetAsync(cancellationToken) ?? Task.FromResult<ICodeSandbox?>(null)).ConfigureAwait(false)
                ?? throw new NodeFailedException(CodeRuns.UnavailableCode, CodeRuns.Unavailable);
            var workspace = execution.Run?.Workspace ?? WorkspaceScope.CurrentWorkspace;
            var request = new SandboxRequest(Text(config, "language") ?? "python", Text(config, "code") ?? string.Empty)
            {
                Inputs = config.TryGetProperty("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Object
                    ? inputs.EnumerateObject().ToDictionary(input => input.Name, input => input.Value.GetRawText(), StringComparer.Ordinal)
                    : new Dictionary<string, string>(),
                Files = await FilesAsync(config, workspace, cancellationToken).ConfigureAwait(false),
                Timeout = config.TryGetProperty("timeoutSeconds", out var seconds) && seconds.TryGetInt32(out var limit) ? TimeSpan.FromSeconds(limit) : null,
                AllowNetwork = config.TryGetProperty("allowNetwork", out var network) && network.ValueKind == JsonValueKind.True,
            };

            var result = await sandbox.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new NodeFailedException(CodeRuns.FailedCode, result.TimedOut
                    ? $"The code ran out of time. {CodeRuns.Tail(result.StandardError)}"
                    : $"The code exited with {result.ExitCode.ToString(CultureInfo.InvariantCulture)}: {CodeRuns.Tail(result.StandardError)}");
            }

            using var returned = result.Result is null ? null : JsonDocument.Parse(result.Result);
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["result"] = returned?.RootElement.Clone(),
                ["stdout"] = result.StandardOutput,
                ["stderr"] = result.StandardError,
            };
            foreach (var name in Outputs(config))
            {
                if (returned?.RootElement is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty(name, out var field))
                {
                    throw new NodeFailedException(CodeRuns.OutputMissingCode, $"The code returned no '{name}': return an object with each output the node declares.");
                }

                outputs[name] = field.Clone();
            }

            outputs["files"] = await AttachAsync(execution, workspace, result.Files, cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(outputs);
        }

        // The files the node is given, as attachments of the run's workspace: [{ "name", "blobKey" }].
        private async Task<IReadOnlyList<SandboxFile>> FilesAsync(JsonElement config, WorkspaceId? workspace, CancellationToken cancellationToken)
        {
            if (!config.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0)
            {
                return [];
            }

            var blobs = _services.GetService<IBlobStore>() ?? throw new NodeFailedException(CodeRuns.FailedCode, "This host has no blob store to read files from.");
            var prefix = workspace is { } owner ? $"ws/{owner}/" : null;
            var read = new List<SandboxFile>();
            foreach (var file in files.EnumerateArray().Where(file => Text(file, "blobKey") is not null))
            {
                var key = Text(file, "blobKey")!;
                if (prefix is null || !key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    throw new NodeFailedException(CodeRuns.FailedCode, $"The file '{Text(file, "name") ?? key}' is not one of this workspace's.");
                }

                var stream = await blobs.OpenReadAsync(BlobKey.Parse(key), null, cancellationToken).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    using var content = new MemoryStream();
                    await stream.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
                    read.Add(new SandboxFile(Text(file, "name") ?? Path.GetFileName(key), content.ToArray()));
                }
            }

            return read;
        }

        // The files the code left, kept under the run's blobs and announced as attachments.
        private async Task<IReadOnlyList<object>> AttachAsync(NodeExecution execution, WorkspaceId? workspace, IReadOnlyList<SandboxFile> files, CancellationToken cancellationToken)
        {
            if (files.Count == 0 || execution.Run is not { } run || workspace is not { } owner || _services.GetService<IBlobStore>() is not { } blobs)
            {
                return [.. files.Select(file => new { name = file.Name, sizeBytes = (long)file.Content.Length })];
            }

            var attached = new List<object>();
            foreach (var file in files)
            {
                var key = BlobKey.Run(owner, run.Run, $"code/{NodeId}/{execution.Step.ToString(CultureInfo.InvariantCulture)}/{file.Name}");
                var mediaType = CodeRuns.MediaType(file.Name);
                using (var content = new MemoryStream(file.Content.ToArray()))
                {
                    await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
                }

                await execution.Context.AddEventAsync(new NodeAttachmentEvent(NodeId, file.Name, mediaType, key.ToString(), file.Content.Length), cancellationToken).ConfigureAwait(false);
                attached.Add(new { name = file.Name, mediaType, blobKey = key.ToString(), sizeBytes = (long)file.Content.Length });
            }

            return attached;
        }
    }
}

/// <summary>
/// The code execution tool (FR-TOOL-020): <c>execute_code</c> runs Python or JavaScript in the operator's sandbox and
/// answers with its exit status, its output and the value it returned; without a sandbox it says so.
/// </summary>
public sealed class CodeExecutionToolProvider : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string ToolName = "execute_code";

    private static readonly ToolDescriptor _descriptor = new()
    {
        Name = ToolName,
        Description = "Runs Python or JavaScript in an isolated sandbox with no network and returns what it printed and returned. Python may define main() returning a value.",
        ParameterSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "language":{"type":"string","enum":["python","javascript"]},
              "code":{"type":"string","description":"The program."}
            },"required":["language","code"]}
            """),
        RequiresSandbox = true,
    };

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() => [_descriptor];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sandbox = context.Sandbox;
        var timeout = context.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("timeoutSeconds", out var seconds) && seconds.TryGetInt32(out var limit)
            ? TimeSpan.FromSeconds(limit)
            : (TimeSpan?)null;
        return ValueTask.FromResult<IReadOnlyList<AITool>>(
        [
            AIFunctionFactory.Create(
                async ([Description("python or javascript")] string language, [Description("The program.")] string code, CancellationToken token) =>
                {
                    if (sandbox is null)
                    {
                        return (object)CodeRuns.Unavailable;
                    }

                    if (!CodeRuns.Languages.Contains(language))
                    {
                        return $"The language is python or javascript, not {language}.";
                    }

                    var result = await sandbox.ExecuteAsync(new SandboxRequest(language, code) { Timeout = timeout }, token).ConfigureAwait(false);
                    return new { exitCode = result.ExitCode, timedOut = result.TimedOut, stdout = result.StandardOutput, stderr = result.StandardError, result = result.Result };
                },
                new AIFunctionFactoryOptions { Name = ToolName, Description = _descriptor.Description }),
        ]);
    }
}
