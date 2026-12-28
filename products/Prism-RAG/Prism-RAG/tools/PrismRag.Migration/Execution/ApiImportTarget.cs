using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Kiota.Abstractions;
using PrismRag.Client;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Execution;

/// <summary>
/// Makes an import's resources through Prism-RAG's public API, with the .NET client and the credential of the account
/// that runs the import, which must be a platform administrator (ADR-026: the toolkit is a client of the API, never of
/// the database). Workspace-scoped calls name their workspace in the <c>X-Workspace-Id</c> header. Documents go through
/// the resumable upload and are queued for ingestion as they arrive.
/// </summary>
internal sealed class ApiImportTarget(PrismRagClient client) : IImportTarget
{
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789-_.!";

    private HashSet<string>? _providers;
    private string? _self;

    /// <inheritdoc />
    public Task<string> CreateAsync(PlanStep step, StepContext context, CancellationToken cancellationToken) => step switch
    {
        UserStep user => CreateUserAsync(user, context, cancellationToken),
        WorkspaceStep workspace => CreateWorkspaceAsync(workspace, cancellationToken),
        MemberStep member => InviteAsync(member, context, cancellationToken),
        ProviderStep provider => CreateProviderAsync(provider, context, cancellationToken),
        ModelStep model => EnsureModelAsync(model, context, cancellationToken),
        DefaultModelStep defaults => SetDefaultAsync(defaults, context, cancellationToken),
        DatasetStep dataset => CreateDatasetAsync(dataset, context, cancellationToken),
        DocumentStep document => UploadAsync(document, context, cancellationToken),
        AssistantStep assistant => CreateAssistantAsync(assistant, context, cancellationToken),
        AgentStep agent => ImportAgentAsync(agent, context, cancellationToken),
        _ => throw new ImportTargetException($"There is no import for a step of the kind {step.Kind}."),
    };

    /// <inheritdoc />
    public async Task<bool> UpdateAsync(PlanStep step, string target, StepContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(context);
        switch (step)
        {
            case UserStep user:
                await SendAsync(user.PlatformAdmin ? HttpMethod.Put : HttpMethod.Delete, $"rag/v1/admin/users/{target}/platform-admin", null, null, cancellationToken).ConfigureAwait(false);
                await SendAsync(HttpMethod.Post, $"rag/v1/admin/users/{target}/{(user.Active ? "activate" : "deactivate")}", null, null, cancellationToken).ConfigureAwait(false);
                return true;
            case WorkspaceStep workspace:
                await SendAsync(HttpMethod.Patch, $"rag/v1/workspaces/{target}", new JsonObject { ["name"] = workspace.Name }, null, cancellationToken).ConfigureAwait(false);
                return true;
            case ProviderStep provider:
                var change = new JsonObject { ["baseUrl"] = provider.BaseUrl };
                if (context.Options.CredentialFor(provider.SourceFactory) is { } key)
                {
                    change["apiKey"] = key;
                }

                await SendAsync(HttpMethod.Patch, $"rag/v1/provider-instances/{target}", change, context.Resolve(provider.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                return true;
            case DefaultModelStep defaults:
                await SetDefaultAsync(defaults, context, cancellationToken).ConfigureAwait(false);
                return true;
            case DatasetStep dataset:
                var update = context.WithoutMissingModels(step, dataset.Request, dataset.Uses);
                update.Remove("embeddingModel");
                var pins = await PinsAsync(update, context.Resolve(dataset.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                await SendAsync(HttpMethod.Patch, $"rag/v1/datasets/{target}", update, context.Resolve(dataset.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                await SendAsync(HttpMethod.Put, $"rag/v1/datasets/{target}/templates", new JsonObject { ["templates"] = pins }, context.Resolve(dataset.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                return true;
            case AssistantStep assistant:
                await SendAsync(HttpMethod.Put, $"rag/v1/assistants/{target}", AssistantRequest(assistant, context), context.Resolve(assistant.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                return true;
            case AgentStep agent:
                var canvas = Resolve(agent.Canvas, agent.DatasetKeys, context.Resolve);
                await SendAsync(HttpMethod.Put, $"rag/v1/agents/{target}/draft", new JsonObject { ["canvas"] = canvas }, context.Resolve(agent.WorkspaceKey), cancellationToken).ConfigureAwait(false);
                return true;
            default:
                // Members, models and documents are not changed by a later run: an invitation is answered by a person,
                // and a document's file is uploaded once.
                return false;
        }
    }

    private async Task<string> CreateUserAsync(UserStep step, StepContext context, CancellationToken cancellationToken)
    {
        // The password is random and kept nowhere: the user sets their own through the password reset.
        var body = new JsonObject
        {
            ["email"] = step.Email,
            ["displayName"] = step.DisplayName,
            ["password"] = RandomNumberGenerator.GetString(PasswordAlphabet, 40) + "aA9!",
            ["isPlatformAdmin"] = step.PlatformAdmin,
        };
        try
        {
            var created = await SendAsync(HttpMethod.Post, "rag/v1/admin/users", body, null, cancellationToken).ConfigureAwait(false);
            var id = Text(created?["id"]) ?? throw new ImportTargetException("The deployment made the user without saying its id.");
            if (!step.Active)
            {
                await SendAsync(HttpMethod.Post, $"rag/v1/admin/users/{id}/deactivate", null, null, cancellationToken).ConfigureAwait(false);
            }

            return id;
        }
        catch (ImportTargetException conflict) when (conflict.Status == (int)HttpStatusCode.Conflict)
        {
            var page = await SendAsync(HttpMethod.Get, $"rag/v1/admin/users?search={Uri.EscapeDataString(step.Email)}", null, null, cancellationToken).ConfigureAwait(false);
            var existing = (page?["items"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(user => string.Equals(Text(user["email"]), step.Email, StringComparison.OrdinalIgnoreCase));
            if (Text(existing?["id"]) is not { } id)
            {
                throw;
            }

            context.Report.Add(FindingKind.Note, step.Kind, step.Title, "A user with this email address was already in Prism-RAG; the import uses that account and leaves it as it is.");
            return id;
        }
    }

    private async Task<string> CreateWorkspaceAsync(WorkspaceStep step, CancellationToken cancellationToken)
    {
        var created = await SendAsync(HttpMethod.Post, "rag/v1/workspaces", new JsonObject { ["name"] = step.Name }, null, cancellationToken).ConfigureAwait(false);
        return Text(created?["id"]) ?? throw new ImportTargetException("The deployment made the workspace without saying its id.");
    }

    private async Task<string> InviteAsync(MemberStep step, StepContext context, CancellationToken cancellationToken)
    {
        var workspace = context.Resolve(step.WorkspaceKey);
        _self ??= Text((await SendAsync(HttpMethod.Get, "rag/v1/me", null, null, cancellationToken).ConfigureAwait(false))?["email"]) ?? string.Empty;
        if (string.Equals(_self, step.Email, StringComparison.OrdinalIgnoreCase))
        {
            context.Report.Add(FindingKind.Note, step.Kind, step.Title, "It is the account that runs the import, which owns the workspace already.");
            return "owner";
        }

        try
        {
            var invitation = await SendAsync(HttpMethod.Post, $"rag/v1/workspaces/{workspace}/invitations", new JsonObject { ["email"] = step.Email, ["role"] = step.Role }, null, cancellationToken).ConfigureAwait(false);
            if (Text(invitation?["link"]) is { Length: > 0 } link)
            {
                context.Report.Add(FindingKind.Action, step.Kind, step.Title, $"The deployment sends no email: pass this invitation link on to {step.Email} privately: {link}");
            }
            else
            {
                context.Report.Add(FindingKind.Action, step.Kind, step.Title, $"{step.Email} was sent an invitation by email; they join as {step.Role} when they accept it.");
            }

            return Text(invitation?["id"]) ?? throw new ImportTargetException("The deployment made the invitation without saying its id.");
        }
        catch (ImportTargetException conflict) when (conflict.Status == (int)HttpStatusCode.Conflict)
        {
            context.Report.Add(FindingKind.Note, step.Kind, step.Title, $"{step.Email} is already a member, or already invited.");
            return "existing";
        }
    }

    private async Task<string> CreateProviderAsync(ProviderStep step, StepContext context, CancellationToken cancellationToken)
    {
        var workspace = context.Resolve(step.WorkspaceKey);
        if (_providers is null)
        {
            var catalogue = await SendAsync(HttpMethod.Get, "rag/v1/model-providers", null, workspace, cancellationToken).ConfigureAwait(false);
            _providers = [.. (catalogue as JsonArray ?? []).OfType<JsonObject>().Select(provider => Text(provider["id"])).OfType<string>()];
        }

        if (!_providers.Contains(step.ProviderId))
        {
            throw new ImportTargetException($"The deployment has no provider '{step.ProviderId}': install its plugin, or map {step.SourceFactory} to an installed provider in the import options' \"providers\".");
        }

        var body = new JsonObject { ["providerId"] = step.ProviderId, ["name"] = step.Name };
        if (step.BaseUrl is { } address)
        {
            body["baseUrl"] = address;
        }

        if (context.Options.CredentialFor(step.SourceFactory) is { } key)
        {
            body["apiKey"] = key;
        }

        try
        {
            var created = await SendAsync(HttpMethod.Post, "rag/v1/provider-instances", body, workspace, cancellationToken).ConfigureAwait(false);
            return Text(created?["id"]) ?? throw new ImportTargetException("The deployment made the provider instance without saying its id.");
        }
        catch (ImportTargetException conflict) when (conflict.Status == (int)HttpStatusCode.Conflict)
        {
            var instances = await SendAsync(HttpMethod.Get, "rag/v1/provider-instances", null, workspace, cancellationToken).ConfigureAwait(false);
            var existing = (instances as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(instance => Text(instance["providerId"]) == step.ProviderId && Text(instance["name"]) == step.Name);
            context.Report.Add(FindingKind.Note, step.Kind, step.Title, "The workspace had an instance of this name already; the import uses it.");
            return Text(existing?["id"]) ?? throw new ImportTargetException(conflict.Message, conflict);
        }
    }

    // A model the provider lists is used as it is; any other is added by hand with its capabilities.
    private async Task<string> EnsureModelAsync(ModelStep step, StepContext context, CancellationToken cancellationToken)
    {
        var workspace = context.Resolve(step.WorkspaceKey);
        var instance = context.Resolve(step.ProviderKey);
        try
        {
            var listed = await SendAsync(HttpMethod.Get, $"rag/v1/provider-instances/{instance}/models", null, workspace, cancellationToken).ConfigureAwait(false);
            if ((listed as JsonArray ?? []).OfType<JsonObject>().Any(model => Text(model["name"]) == step.Name))
            {
                return step.Name;
            }
        }
        catch (ImportTargetException listing)
        {
            context.Report.Add(FindingKind.Note, step.Kind, step.Title, $"The provider's models could not be listed ({listing.Message}); the model is added by hand.");
        }

        var body = new JsonObject
        {
            ["name"] = step.Name,
            ["capabilities"] = new JsonArray([.. step.Capabilities.Select(capability => (JsonNode)capability)]),
            ["contextWindow"] = step.ContextWindow,
        };
        await SendAsync(HttpMethod.Post, $"rag/v1/provider-instances/{instance}/models", body, workspace, cancellationToken).ConfigureAwait(false);
        return step.Name;
    }

    private async Task<string> SetDefaultAsync(DefaultModelStep step, StepContext context, CancellationToken cancellationToken)
    {
        await SendAsync(HttpMethod.Put, $"rag/v1/default-models/{step.Capability}", new JsonObject { ["model"] = step.Reference }, context.Resolve(step.WorkspaceKey), cancellationToken).ConfigureAwait(false);
        return step.Reference;
    }

    private async Task<string> CreateDatasetAsync(DatasetStep step, StepContext context, CancellationToken cancellationToken)
    {
        var request = context.WithoutMissingModels(step, step.Request, step.Uses);
        var workspace = context.Resolve(step.WorkspaceKey);
        request["templates"] = await PinsAsync(request, workspace, cancellationToken).ConfigureAwait(false);
        var created = await SendAsync(HttpMethod.Post, "rag/v1/datasets", request, workspace, cancellationToken).ConfigureAwait(false);
        return Text(created?["id"]) ?? throw new ImportTargetException("The deployment made the dataset without saying its id.");
    }

    // A dataset's pins: its method's built-in template, or the tenant template that holds its own settings, which is published
    // first (publishing what is already the latest version gives that version again). Both leave the request.
    private async Task<JsonArray> PinsAsync(JsonObject request, string? workspace, CancellationToken cancellationToken)
    {
        var pins = request["templates"] as JsonArray ?? new JsonArray("builtin/general@1");
        request.Remove("templates");
        if (request["ingestionTemplate"] is JsonObject template)
        {
            request.Remove("ingestionTemplate");
            var name = Text(template["name"])!;
            var draft = await SendAsync(HttpMethod.Put, $"rag/v1/templates/ingestion/{name}/draft", new JsonObject { ["document"] = template }, workspace, cancellationToken).ConfigureAwait(false);
            await SendAsync(HttpMethod.Post, $"rag/v1/templates/ingestion/{name}:publish", new JsonObject { ["draftHash"] = draft?["draftHash"]?.DeepClone() }, workspace, cancellationToken).ConfigureAwait(false);
        }

        return pins;
    }

    private async Task<string> UploadAsync(DocumentStep step, StepContext context, CancellationToken cancellationToken)
    {
        if (!File.Exists(step.FilePath))
        {
            throw new ImportTargetException($"Its original file is not in the export: {step.FilePath}. Copy the object storage into the export's objects folder and run the import again.");
        }

        var dataset = context.Resolve(step.DatasetKey);
        client.Workspace = context.Resolve(step.WorkspaceKey);
        try
        {
            var file = File.OpenRead(step.FilePath);
            await using (file.ConfigureAwait(false))
            {
                var document = await client.Datasets.UploadAsync(dataset, file, step.FileName, new UploadOptions { AutoParse = true }, cancellationToken).ConfigureAwait(false);
                return document.Id ?? throw new ImportTargetException("The deployment took the file without saying the document's id.");
            }
        }
        catch (ApiException problem)
        {
            throw new ImportTargetException(problem.ResponseStatusCode, (problem as PrismRag.Client.Generated.Models.Problem)?.Code, Describe(problem));
        }
        catch (UploadInterruptedException interrupted)
        {
            throw new ImportTargetException(interrupted.Message, interrupted);
        }
        finally
        {
            client.Workspace = null;
        }
    }

    private async Task<string> CreateAssistantAsync(AssistantStep step, StepContext context, CancellationToken cancellationToken)
    {
        var created = await SendAsync(HttpMethod.Post, "rag/v1/assistants", AssistantRequest(step, context), context.Resolve(step.WorkspaceKey), cancellationToken).ConfigureAwait(false);
        return Text(created?["id"]) ?? throw new ImportTargetException("The deployment made the assistant without saying its id.");
    }

    private static JsonObject AssistantRequest(AssistantStep step, StepContext context)
    {
        var request = context.WithoutMissingModels(step, step.Request, step.Uses);
        request["datasets"] = new JsonArray([.. step.DatasetKeys.Select(key => (JsonNode)context.Resolve(key))]);
        return request;
    }

    // An agent is imported in the export format, whose canvas names its datasets by name; the deployment maps them to the workspace's.
    private async Task<string> ImportAgentAsync(AgentStep step, StepContext context, CancellationToken cancellationToken)
    {
        var export = new JsonObject
        {
            ["format"] = "prismrag.agent/1",
            ["name"] = step.Name,
            ["description"] = step.Description,
            ["tags"] = new JsonArray([.. step.Tags.Select(tag => (JsonNode)tag)]),
            ["canvas"] = Resolve(step.Canvas, step.DatasetKeys, context.DatasetName),
            ["resources"] = new JsonObject { ["models"] = new JsonArray(), ["datasets"] = new JsonArray(), ["tools"] = new JsonArray(), ["credentials"] = new JsonArray() },
        };
        var imported = await SendAsync(HttpMethod.Post, "rag/v1/agents:import", export, context.Resolve(step.WorkspaceKey), cancellationToken).ConfigureAwait(false);
        foreach (var missing in (imported?["missing"] as JsonArray ?? []).OfType<JsonObject>())
        {
            context.Report.Add(FindingKind.Unmapped, step.Kind, step.Title, $"The workspace has no {Text(missing["kind"])} '{Text(missing["name"])}' that the canvas names; choose one in the agent's checklist.");
        }

        return Text((imported?["agent"] as JsonObject)?["id"]) ?? throw new ImportTargetException("The deployment imported the agent without saying its id.");
    }

    // Every string of the canvas that is a dataset step's key becomes the dataset's name or id.
    private static JsonNode Resolve(JsonObject canvas, IReadOnlyList<string> keys, Func<string, string> value)
    {
        var copy = canvas.DeepClone();
        if (keys.Count == 0)
        {
            return copy;
        }

        var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
        Replace(copy);
        return copy;

        void Replace(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject json:
                    foreach (var name in json.Select(pair => pair.Key).ToList())
                    {
                        if (json[name] is JsonValue item && Text(item) is { } text && wanted.Contains(text))
                        {
                            json[name] = value(text);
                        }
                        else
                        {
                            Replace(json[name]);
                        }
                    }

                    break;
                case JsonArray array:
                    for (var index = 0; index < array.Count; index++)
                    {
                        if (array[index] is JsonValue item && Text(item) is { } text && wanted.Contains(text))
                        {
                            array[index] = value(text);
                        }
                        else
                        {
                            Replace(array[index]);
                        }
                    }

                    break;
            }
        }
    }

    // A change of a resource that is guarded by its entity tag (428) is sent again with the tag of the resource as it is
    // read at that moment: the import replaces what it made, whatever was changed in between.
    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, string? workspace, CancellationToken cancellationToken)
    {
        var (status, text, _) = await ExchangeAsync(method, path, body, workspace, null, cancellationToken).ConfigureAwait(false);
        if (status == HttpStatusCode.PreconditionRequired && (method == HttpMethod.Put || method == HttpMethod.Patch))
        {
            var (read, current, tag) = await ExchangeAsync(HttpMethod.Get, path, null, workspace, null, cancellationToken).ConfigureAwait(false);
            if ((int)read < 300 && tag is not null)
            {
                (status, text, _) = await ExchangeAsync(method, path, body, workspace, tag, cancellationToken).ConfigureAwait(false);
            }
            else if ((int)read >= 300)
            {
                throw Failure(read, current, HttpMethod.Get, path);
            }
        }

        if ((int)status >= 300)
        {
            throw Failure(status, text, method, path);
        }

        if (text.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<(HttpStatusCode Status, string Text, System.Net.Http.Headers.EntityTagHeaderValue? Tag)> ExchangeAsync(HttpMethod method, string path, JsonNode? body, string? workspace, System.Net.Http.Headers.EntityTagHeaderValue? ifMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(client.Http.BaseAddress!, path));
        if (workspace is not null)
        {
            request.Headers.Add(PrismRagClient.WorkspaceHeader, workspace);
        }

        if (ifMatch is not null)
        {
            request.Headers.IfMatch.Add(ifMatch);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await client.Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (response.StatusCode, text, response.Headers.ETag);
    }

    private static ImportTargetException Failure(HttpStatusCode status, string text, HttpMethod method, string path)
    {
        string? code = null;
        string? detail = null;
        try
        {
            if (JsonNode.Parse(text) is JsonObject problem)
            {
                code = Text(problem["code"]);
                detail = Text(problem["detail"]) ?? Text(problem["title"]);
                if (problem["errors"] is JsonObject errors && errors.Count > 0)
                {
                    detail += " " + string.Join(" ", errors.Select(error => $"{error.Key}: {string.Join(" ", (error.Value as JsonArray ?? []).Select(Text))}"));
                }
            }
        }
        catch (JsonException)
        {
            // The body is not a problem document; the status says enough.
        }

        var path0 = path.Split('?')[0];
        var message = string.Create(CultureInfo.InvariantCulture, $"{method} /{path0} answered {(int)status}: {detail ?? status.ToString()}{(code is null ? string.Empty : $" ({code})")}");
        return new ImportTargetException((int)status, code, message);
    }

    private static string Describe(ApiException problem) =>
        problem is PrismRag.Client.Generated.Models.Problem typed ? typed.Describe() : problem.Message;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
