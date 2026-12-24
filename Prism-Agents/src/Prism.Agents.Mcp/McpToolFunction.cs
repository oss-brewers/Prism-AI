using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using Prism.Agents.Tools;

namespace Prism.Agents.Mcp;

/// <summary>One tool of an MCP server as the tool pipeline invokes it (design 06, section 7): the call is made on the connection of the call's
/// tenant, with the call id and the idempotency key in the request's <c>_meta</c> (<c>prism/callId</c>, <c>prism/idempotencyKey</c>; STA-4).
/// A failure goes to the pipeline: the server's error as a <see cref="ToolException"/> whose message, the server's text, the model reads inside
/// the call's data block; a server that cannot be reached as a transient failure. On a connection that dropped, a read-only tool is called once
/// more on a new connection; a tool that changes state is not, since it may have run, and the model decides.</summary>
internal sealed class McpToolFunction(McpConnectionPool pool, McpServerRegistration server, string serverTool, ToolDescriptor descriptor) : AIFunction
{
    /// <summary>The key of the call id in <c>_meta</c>.</summary>
    public const string CallIdMeta = "prism/callId";

    /// <summary>The key of the idempotency key in <c>_meta</c>.</summary>
    public const string IdempotencyKeyMeta = "prism/idempotencyKey";

    public override string Name => descriptor.Name;

    public override string Description => descriptor.Description;

    public override JsonElement JsonSchema => descriptor.ParameterSchema;

    /// <summary>The tool's name as the server gives it.</summary>
    public string ServerTool => serverTool;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = ToolContext.From(arguments)
            ?? throw new InvalidOperationException($"The MCP tool '{Name}' is invoked by the tool pipeline, which binds the call's context; it had none.");
        var values = arguments.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
        var meta = new JsonObject { [CallIdMeta] = context.CallId, [IdempotencyKeyMeta] = context.IdempotencyKey };
        for (var attempt = 0; ; attempt++)
        {
            await using var lease = await pool.AcquireAsync(context.Tenant, server, cancellationToken);
            try
            {
                var result = await lease.Client.CallToolAsync(serverTool, values, progress: null, new RequestOptions { Meta = (JsonObject)meta.DeepClone() }, cancellationToken);
                return result.IsError == true
                    ? throw new ToolException($"The MCP server '{server.Name}' reported that its tool '{serverTool}' failed: {McpResults.ErrorText(result)}", AgentErrorCodes.ToolFailed)
                    : McpResults.Of(result);
            }
            catch (McpException failure) when (!cancellationToken.IsCancellationRequested && !McpConnectionPool.IsDropped(failure))
            {
                // The server refused the request: its message is the server's text, told to the model in the call's data block.
                throw new ToolException($"The MCP server '{server.Name}' refused the call of its tool '{serverTool}': {McpResults.Cut(failure.Message)}", AgentErrorCodes.ToolFailed, failure);
            }
            catch (Exception failure) when (failure is not (ToolException or AgentException) && Dropped(failure, cancellationToken))
            {
                lease.Drop();
                if (attempt == 0 && descriptor.Risk == ToolRisk.ReadOnly)
                {
                    continue;
                }

                throw descriptor.Risk == ToolRisk.ReadOnly
                    ? McpConnectionPool.Unreachable(server, failure)
                    : new ToolException($"The connection to the MCP server '{server.Name}' dropped during the call of '{serverTool}', which may or may not have run; it is not called again.",
                        AgentErrorCodes.ToolFailed, failure);
            }
        }
    }

    // A cancellation the caller did not ask for is the client's connection closing under the call.
    private static bool Dropped(Exception failure, CancellationToken ct) =>
        !ct.IsCancellationRequested && (McpConnectionPool.IsDropped(failure) || failure is OperationCanceledException);
}
