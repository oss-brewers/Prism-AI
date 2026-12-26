using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Security;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Agents;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Http;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// The MCP servers of a workspace (FR-TOOL-010, FR-TOOL-011): registered, changed, tested, listed for their tools,
/// imported from and exported to the common server-list document. An address must not be private unless the operator
/// allowed its host, and a stdio server needs the operator's leave; header values are secrets and never returned.
/// </summary>
internal sealed partial class McpServers(
    AgentsDbContext context,
    IWorkspaceContext workspace,
    ISecretStore secrets,
    IOptions<McpOptions> mcp,
    IOptions<OutboundHttpOptions> outbound,
    TimeProvider timeProvider,
    IMcpToolSource? tools = null)
{
    public static readonly Error NotFound = Error.NotFound(AgentsErrors.McpServerNotFound, "There is no such MCP server in the workspace.");

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<McpServerDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await context.McpServers.AsNoTracking().OrderBy(server => server.Name).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Dto)];

    public async Task<Result<McpServerDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.McpServers.AsNoTracking().FirstOrDefaultAsync(server => server.Id == id, cancellationToken).ConfigureAwait(false) is { } server ? Dto(server) : NotFound;

    public async Task<Result<McpServerDto>> CreateAsync(WorkspaceId workspaceId, CreateMcpServerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An MCP server is registered by a user.");
        }

        var failures = new List<KeyValuePair<string, string>>();
        CheckName(request.Name, failures);
        if (!McpTransports.All.Contains(request.Transport ?? string.Empty))
        {
            failures.Add(new("transport", "The transport is http, sse or stdio."));
        }

        await CheckTargetAsync(request.Transport, request.Url, request.Command, failures, cancellationToken).ConfigureAwait(false);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.McpServerInvalid);
        }

        if (await context.McpServers.AnyAsync(server => server.Name == request.Name, cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict(AgentsErrors.McpServerNameTaken, $"The workspace has an MCP server called '{request.Name}'.");
        }

        var server = new McpServer(new IdFactory(timeProvider).NewGuid(), workspaceId, request.Name, request.Transport!, user, timeProvider.GetUtcNow())
        {
            Url = request.Transport == McpTransports.Stdio ? null : request.Url?.ToString(),
            Command = request.Transport == McpTransports.Stdio ? request.Command : null,
            Arguments = JsonSerializer.Serialize(request.Arguments ?? [], _json),
            Tools = JsonSerializer.Serialize(request.Tools ?? new Dictionary<string, McpToolSettingsDto>(), _json),
        };
        server.Headers = await StoreHeadersAsync(workspaceId, server.Id, request.Headers, cancellationToken).ConfigureAwait(false);
        context.McpServers.Add(server);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(server);
    }

    public async Task<Result<McpServerDto>> UpdateAsync(WorkspaceId workspaceId, Guid id, UpdateMcpServerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.McpServers.FirstOrDefaultAsync(server => server.Id == id, cancellationToken).ConfigureAwait(false) is not { } server)
        {
            return NotFound;
        }

        var failures = new List<KeyValuePair<string, string>>();
        if (request.Name is not null)
        {
            CheckName(request.Name, failures);
        }

        if (request.Url is not null || request.Command is not null)
        {
            await CheckTargetAsync(server.Transport, request.Url ?? (server.Url is { } kept ? new Uri(kept) : null), request.Command ?? server.Command, failures, cancellationToken).ConfigureAwait(false);
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.McpServerInvalid);
        }

        if (request.Name is { } name && name != server.Name)
        {
            if (await context.McpServers.AnyAsync(other => other.Name == name && other.Id != id, cancellationToken).ConfigureAwait(false))
            {
                return Error.Conflict(AgentsErrors.McpServerNameTaken, $"The workspace has an MCP server called '{name}'.");
            }

            server.Name = name;
        }

        server.Url = server.Transport == McpTransports.Stdio ? null : request.Url?.ToString() ?? server.Url;
        server.Command = server.Transport == McpTransports.Stdio ? request.Command ?? server.Command : null;
        if (request.Arguments is { } arguments)
        {
            server.Arguments = JsonSerializer.Serialize(arguments, _json);
        }

        if (request.Tools is { } settings)
        {
            server.Tools = JsonSerializer.Serialize(settings, _json);
        }

        var replaced = request.Headers is null ? [] : HeaderRefs(server).Values.ToList();
        if (request.Headers is { } headers)
        {
            server.Headers = await StoreHeadersAsync(workspaceId, server.Id, headers, cancellationToken).ConfigureAwait(false);
        }

        server.Touch(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var old in replaced)
        {
            await secrets.DeleteAsync(new SecretRef(old), cancellationToken).ConfigureAwait(false);
        }

        return Dto(server);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.McpServers.FirstOrDefaultAsync(server => server.Id == id, cancellationToken).ConfigureAwait(false) is not { } server)
        {
            return NotFound;
        }

        context.McpServers.Remove(server);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var reference in HeaderRefs(server).Values)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>Connects to the server and lists its tools; a server that does not answer is a test that did not succeed, not an error.</summary>
    public async Task<Result<McpServerTestDto>> TestAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.McpServers.AsNoTracking().FirstOrDefaultAsync(server => server.Id == id, cancellationToken).ConfigureAwait(false) is not { } server)
        {
            return NotFound;
        }

        if (tools is null)
        {
            return new McpServerTestDto(false, [], "This host has no MCP client: the plugin tools.mcp is not enabled.");
        }

        try
        {
            var listed = await tools.ListAsync(await SettingsAsync(server, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            return new McpServerTestDto(true, [.. listed.Select(tool => new McpToolDto(tool.Name, tool.Description, tool.ParameterSchema.Root, tool.RequiresApprovalByDefault))]);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever the client fails with, the server did not answer as it should: the test says why.
            return new McpServerTestDto(false, [], failure.Message);
        }
    }

    public async Task<Result<IReadOnlyList<McpToolDto>>> ToolsAsync(Guid id, CancellationToken cancellationToken)
    {
        var tested = await TestAsync(id, cancellationToken).ConfigureAwait(false);
        if (tested.IsFailure)
        {
            return tested.Error;
        }

        return tested.Value.Succeeded
            ? Result.Success(tested.Value.Tools)
            : Error.DependencyFailed(AgentsErrors.McpServerInvalid, $"The MCP server did not answer: {tested.Value.Error}");
    }

    /// <summary>Registers the servers of a common server-list document; one whose name is taken, or that is not valid, is skipped with the reason.</summary>
    public async Task<Result<McpImportResultDto>> ImportAsync(WorkspaceId workspaceId, ImportMcpServersRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Document.ValueKind != JsonValueKind.Object || !request.Document.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Object)
        {
            return new ValidationError([new("document", "The document has an object \"mcpServers\" of the servers by name.")], AgentsErrors.McpServerInvalid);
        }

        var created = new List<string>();
        var skipped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in servers.EnumerateObject())
        {
            var item = entry.Value;
            var command = Text(item, "command");
            var transport = Text(item, "type") switch
            {
                "sse" => McpTransports.Sse,
                "stdio" => McpTransports.Stdio,
                "http" or "streamable-http" or "streamableHttp" => McpTransports.Http,
                _ => command is not null ? McpTransports.Stdio : McpTransports.Http,
            };
            var made = await CreateAsync(workspaceId, new CreateMcpServerRequest(entry.Name, transport)
            {
                Url = Uri.TryCreate(Text(item, "url"), UriKind.Absolute, out var address) ? address : null,
                Command = command,
                Arguments = item.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array ? [.. args.EnumerateArray().Select(arg => arg.GetString() ?? string.Empty)] : null,
                Headers = item.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object ? headers.EnumerateObject().ToDictionary(header => header.Name, header => header.Value.GetString() ?? string.Empty) : null,
            }, cancellationToken).ConfigureAwait(false);
            if (made.IsSuccess)
            {
                created.Add(entry.Name);
            }
            else
            {
                skipped[entry.Name] = made.Error is ValidationError invalid
                    ? string.Join(" ", invalid.Errors.SelectMany(field => field.Value.Select(message => $"{field.Key}: {message}")))
                    : made.Error.Message;
            }
        }

        return new McpImportResultDto(created, skipped);
    }

    /// <summary>The workspace's servers as a common server-list document, each header's value left empty.</summary>
    public async Task<JsonElement> ExportAsync(CancellationToken cancellationToken)
    {
        var servers = await context.McpServers.AsNoTracking().OrderBy(server => server.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        var document = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var server in servers)
        {
            var headers = HeaderRefs(server).Keys.ToDictionary(name => name, _ => string.Empty, StringComparer.Ordinal);
            document[server.Name] = server.Transport == McpTransports.Stdio
                ? new { type = server.Transport, command = server.Command, args = JsonSerializer.Deserialize<string[]>(server.Arguments) ?? [] }
                : new { type = server.Transport, url = server.Url, headers };
        }

        return JsonSerializer.SerializeToElement(new { mcpServers = document });
    }

    /// <summary>A server's settings for a connection, its header values revealed.</summary>
    public async Task<McpServerSettings> SettingsAsync(McpServer server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, reference) in HeaderRefs(server))
        {
            headers[name] = await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return new McpServerSettings(server.Id, server.WorkspaceId, server.Name, server.Transport)
        {
            Url = server.Url is { } url ? new Uri(url) : null,
            Command = server.Command,
            Arguments = JsonSerializer.Deserialize<string[]>(server.Arguments) ?? [],
            Headers = headers,
            Tools = (JsonSerializer.Deserialize<Dictionary<string, McpToolSettingsDto>>(server.Tools, _json) ?? [])
                .ToDictionary(tool => tool.Key, tool => new McpToolSettings(tool.Value.TimeoutMs, tool.Value.RequireApproval, tool.Value.Enabled), StringComparer.Ordinal),
            Version = server.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static Dictionary<string, string> HeaderRefs(McpServer server) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(server.Headers) ?? new Dictionary<string, string>();

    private static McpServerDto Dto(McpServer server) => new(
        server.Id,
        server.Name,
        server.Transport,
        server.Url is { } url ? new Uri(url) : null,
        server.Command,
        JsonSerializer.Deserialize<string[]>(server.Arguments) ?? [],
        [.. HeaderRefs(server).Keys.Order(StringComparer.Ordinal)],
        JsonSerializer.Deserialize<Dictionary<string, McpToolSettingsDto>>(server.Tools, _json) ?? new Dictionary<string, McpToolSettingsDto>(),
        server.CreatedAt,
        server.UpdatedAt);

    private static string? Text(JsonElement value, string property) =>
        value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;

    private static void CheckName(string? name, List<KeyValuePair<string, string>> failures)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > McpServer.MaximumNameLength || !NamePattern().IsMatch(name))
        {
            failures.Add(new("name", $"A name is letters, digits, dots, hyphens and underscores, at most {McpServer.MaximumNameLength} of them."));
        }
    }

    private async Task CheckTargetAsync(string? transport, Uri? url, string? command, List<KeyValuePair<string, string>> failures, CancellationToken cancellationToken)
    {
        if (transport == McpTransports.Stdio)
        {
            if (McpUrlPolicy.StdioProblem(command, mcp.Value) is { } problem)
            {
                failures.Add(new("command", problem));
            }

            return;
        }

        if (McpTransports.All.Contains(transport ?? string.Empty)
            && await McpUrlPolicy.UrlProblemAsync(url, outbound.Value, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            failures.Add(new("url", refused));
        }
    }

    private async Task<string> StoreHeadersAsync(WorkspaceId workspaceId, Guid server, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            references[name] = (await secrets.StoreAsync(SecretScope.ForWorkspace(workspaceId), $"mcp-server/{server:N}/{name}", value, cancellationToken).ConfigureAwait(false)).Value;
        }

        return JsonSerializer.Serialize(references);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>The workspace's MCP servers by name or id, their headers revealed, for an Agent node's tools.</summary>
internal sealed class McpServerDirectory(AgentsDbContext context, McpServers servers) : IMcpServerDirectory
{
    public async Task<McpServerSettings?> FindAsync(string server, CancellationToken cancellationToken)
    {
        var found = Guid.TryParse(server, out var id)
            ? await context.McpServers.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false)
            : await context.McpServers.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Name == server, cancellationToken).ConfigureAwait(false);
        return found is null ? null : await servers.SettingsAsync(found, cancellationToken).ConfigureAwait(false);
    }
}
