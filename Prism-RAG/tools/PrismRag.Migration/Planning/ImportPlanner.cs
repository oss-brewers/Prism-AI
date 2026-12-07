using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Migration.Agents;
using PrismRag.Migration.Export;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Planning;

/// <summary>
/// Plans an import (FR-MIG-001; MAPPING.md, sections 4 to 7): users become users; each tenant becomes a workspace owned
/// by the account that runs the import, its members invited with their mapped roles; the tenant's models become
/// provider instances and models without secrets, and its default models the workspace's; datasets keep their template
/// and their mapped settings; documents are uploaded from their original files to be ingested again; dialogs become
/// assistants; agent graphs are converted to canvases. Every step is keyed by the source's id. What has no equivalent is
/// in the plan's report.
/// </summary>
internal static class ImportPlanner
{
    /// <summary>Plans the import of an export.</summary>
    /// <param name="export">What the export holds.</param>
    /// <param name="options">The operator's provider mapping and credentials.</param>
    /// <returns>The steps in the order they run, and the report of what planning found.</returns>
    public static ImportPlan Plan(SourceExport export, ImportOptions options)
    {
        var report = new MigrationReport();
        foreach (var note in export.Notes)
        {
            report.Add(FindingKind.Note, "export", note.Table, note.Message);
        }

        var steps = new List<PlanStep>();
        var users = PlanUsers(export, steps, report);
        var workspaces = PlanWorkspaces(export, users, steps, report);
        var models = PlanModels(export, workspaces, options, steps, report);
        PlanDefaults(export, workspaces, models, steps, report);
        var datasets = PlanDatasets(export, workspaces, models, steps, report);
        PlanDocuments(export, datasets, steps, report);
        PlanAssistants(export, workspaces, datasets, models, steps, report);
        PlanAgents(export, workspaces, datasets, models, steps, report);
        if (users.Count > 0)
        {
            report.Add(FindingKind.Action, "user", "every imported user", "Passwords are not carried over: each user sets one with 'Forgot your password?' on the sign-in page, or signs in with the deployment's single sign-on.");
        }

        return new ImportPlan(steps, report);
    }

    private static Dictionary<string, UserStep> PlanUsers(SourceExport export, List<PlanStep> steps, MigrationReport report)
    {
        var users = new Dictionary<string, UserStep>(StringComparer.Ordinal);
        var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in export.Users)
        {
            if (!emails.Add(user.Email))
            {
                report.Add(FindingKind.Warning, "user", $"{user.Email} ({user.Id})", "Another user of the export has the same email address; this one is not imported.");
                continue;
            }

            var step = new UserStep($"user:{user.Id}", $"{user.Nickname} <{user.Email}> ({user.Id})", user.Email, user.Nickname, user.Superuser, user.Active);
            users[user.Id] = step;
            steps.Add(step);
            if (!user.Active)
            {
                report.Add(FindingKind.Note, "user", step.Title, "The account was inactive in the source; it is deactivated.");
            }
        }

        return users;
    }

    private static Dictionary<string, WorkspaceStep> PlanWorkspaces(SourceExport export, Dictionary<string, UserStep> users, List<PlanStep> steps, MigrationReport report)
    {
        var workspaces = new Dictionary<string, WorkspaceStep>(StringComparer.Ordinal);
        foreach (var tenant in export.Tenants)
        {
            var step = new WorkspaceStep($"workspace:{tenant.Id}", $"{tenant.Name} ({tenant.Id})", tenant.Name);
            workspaces[tenant.Id] = step;
            steps.Add(step);
        }

        foreach (var membership in export.Memberships)
        {
            if (!workspaces.TryGetValue(membership.TenantId, out var workspace) || !users.TryGetValue(membership.UserId, out var user))
            {
                report.Add(FindingKind.Note, "member", membership.Id, "Its user or its tenant is not in the export; it is not imported.");
                continue;
            }

            if (!SourceMappings.Roles.TryGetValue(membership.Role, out var role))
            {
                report.Add(FindingKind.Unmapped, "member", $"{user.Email} in {workspace.Name}", $"The role '{membership.Role}' has no equivalent; the user is invited as an editor.");
                role = "editor";
            }

            steps.Add(new MemberStep($"member:{membership.Id}", $"{user.Email} in {workspace.Name} ({membership.Id})", workspace.Key, user.Key, user.Email, role));
            if (membership.Role.Equals("owner", StringComparison.OrdinalIgnoreCase))
            {
                report.Add(FindingKind.Action, "workspace", workspace.Title, $"{user.Email} owned it in the source and is invited as an administrator; once they accept, transfer the workspace to them (POST /api/v1/workspaces/{{id}}/transfer).");
            }
        }

        return workspaces;
    }

    // Each tenant's models, grouped by provider and address into instances; a model is found again by "name@factory".
    private static Dictionary<(string Tenant, string Reference), ModelStep> PlanModels(SourceExport export, Dictionary<string, WorkspaceStep> workspaces, ImportOptions options, List<PlanStep> steps, MigrationReport report)
    {
        var models = new Dictionary<(string Tenant, string Reference), ModelStep>();
        foreach (var tenantGroup in export.Models.GroupBy(model => model.TenantId, StringComparer.Ordinal))
        {
            if (!workspaces.TryGetValue(tenantGroup.Key, out var workspace))
            {
                continue;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var instance in tenantGroup.GroupBy(model => (model.Factory, model.BaseUrl)))
            {
                var factory = instance.Key.Factory;
                if (options.ProviderFor(factory) is not { } providerId)
                {
                    report.Add(FindingKind.Unmapped, "model", $"{factory} in {workspace.Name}", $"The provider {factory} has no Prism-RAG provider in the mapping; its {instance.Count()} models are not imported. Name one in the import options' \"providers\" and run the import again.");
                    continue;
                }

                var name = SourceMappings.Slug(factory);
                for (var number = 2; !names.Add(name); number++)
                {
                    name = string.Create(CultureInfo.InvariantCulture, $"{SourceMappings.Slug(factory)}-{number}");
                }

                var provider = new ProviderStep(
                    $"provider:{tenantGroup.Key}:{name}",
                    $"{factory} as {providerId} '{name}' in {workspace.Name}",
                    workspace.Key,
                    providerId,
                    name,
                    instance.Key.BaseUrl,
                    factory);
                steps.Add(provider);
                if (options.CredentialFor(factory) is null)
                {
                    report.Add(FindingKind.Action, "model", provider.Title, "Its API key is not carried over: enter it on the Model providers page, or give it in the import options' \"credentials\" for the next run.");
                }

                foreach (var model in instance)
                {
                    if (model.ModelType is not { } type || !SourceMappings.ModelTypes.TryGetValue(type, out var capabilities))
                    {
                        report.Add(FindingKind.Unmapped, "model", $"{model.Name}@{factory} in {workspace.Name}", $"The model type '{model.ModelType}' has no equivalent capability; the model is not imported.");
                        continue;
                    }

                    var reference = $"{model.Name}@{factory}";
                    if (models.ContainsKey((tenantGroup.Key, reference)))
                    {
                        continue;
                    }

                    var step = new ModelStep($"model:{model.Id}", $"{model.Name} of {provider.Title}", workspace.Key, provider.Key, model.Name, capabilities, Math.Max(model.MaxTokens, 1));
                    models[(tenantGroup.Key, reference)] = step;
                    steps.Add(step);
                }
            }
        }

        return models;
    }

    private static void PlanDefaults(SourceExport export, Dictionary<string, WorkspaceStep> workspaces, Dictionary<(string Tenant, string Reference), ModelStep> models, List<PlanStep> steps, MigrationReport report)
    {
        foreach (var tenant in export.Tenants)
        {
            if (!workspaces.TryGetValue(tenant.Id, out var workspace))
            {
                continue;
            }

            // The owner's membership names the defaults in newer source schemas; the tenant itself in older ones.
            var owner = export.Memberships.FirstOrDefault(membership => membership.TenantId == tenant.Id && membership.Role.Equals("owner", StringComparison.OrdinalIgnoreCase) && membership.Defaults.Any);
            var defaults = owner?.Defaults ?? tenant.Defaults;
            foreach (var (capability, reference) in defaults.ByCapability())
            {
                if (Find(models, tenant.Id, reference) is not { } model)
                {
                    report.Add(FindingKind.Unmapped, "model", $"default {capability} model of {workspace.Name}", $"{reference} is not imported; choose the default on the Model providers page.");
                    continue;
                }

                steps.Add(new DefaultModelStep($"default:{tenant.Id}:{capability}", $"{capability}: {model.Name} in {workspace.Name}", workspace.Key, capability, model.Key, Reference(steps, model)));
            }
        }
    }

    private static Dictionary<string, DatasetStep> PlanDatasets(SourceExport export, Dictionary<string, WorkspaceStep> workspaces, Dictionary<(string Tenant, string Reference), ModelStep> models, List<PlanStep> steps, MigrationReport report)
    {
        var datasets = new Dictionary<string, DatasetStep>(StringComparer.Ordinal);
        foreach (var dataset in export.Datasets)
        {
            var subject = $"{dataset.Name} ({dataset.Id})";
            if (!workspaces.TryGetValue(dataset.TenantId, out var workspace))
            {
                report.Add(FindingKind.Warning, "dataset", subject, "Its tenant is not in the export; it is not imported.");
                continue;
            }

            var request = DatasetSettingsMapping.Map(dataset, report, out _);
            request["sharingScope"] = "workspace";
            if (!dataset.Permission.Equals("team", StringComparison.OrdinalIgnoreCase))
            {
                report.Add(FindingKind.Warning, "dataset", subject, $"Only its creator saw it in the source; it is shared with the members of {workspace.Name}, because the account that runs the import owns it. Make it private after transferring the workspace, if it should be.");
            }

            var uses = new List<SoftReference>();
            if (dataset.EmbeddingModel is { } embedding)
            {
                if (Find(models, dataset.TenantId, embedding) is { } model)
                {
                    request["embeddingModel"] = Reference(steps, model);
                    uses.Add(new SoftReference("embeddingModel", model.Key));
                }
                else
                {
                    report.Add(FindingKind.Unmapped, "dataset", subject, $"Its embedding model {embedding} is not imported; it uses the workspace's default embedding model.");
                }
            }

            var step = new DatasetStep($"dataset:{dataset.Id}", $"{subject} in {workspace.Name}", workspace.Key, dataset.Name, request, uses);
            datasets[dataset.Id] = step;
            steps.Add(step);
        }

        return datasets;
    }

    private static void PlanDocuments(SourceExport export, Dictionary<string, DatasetStep> datasets, List<PlanStep> steps, MigrationReport report)
    {
        var templates = export.Datasets.ToDictionary(dataset => dataset.Id, dataset => dataset.Template, StringComparer.Ordinal);
        foreach (var document in export.Documents)
        {
            var subject = $"{document.Name} ({document.Id})";
            if (!datasets.TryGetValue(document.DatasetId, out var dataset))
            {
                report.Add(FindingKind.Note, "document", subject, "Its dataset is not imported; it is not imported either.");
                continue;
            }

            if (document.Template.Length > 0 && templates.TryGetValue(document.DatasetId, out var template) && !document.Template.Equals(template, StringComparison.OrdinalIgnoreCase))
            {
                report.Add(FindingKind.Warning, "document", subject, $"It was chunked with the template '{document.Template}' and its dataset with '{template}'; it is ingested with the dataset's.");
            }

            steps.Add(new DocumentStep($"document:{document.Id}", $"{subject} in {dataset.Name}", dataset.WorkspaceKey, dataset.Key, document.Name, export.PathOf(document), document.Size));
        }
    }

    private static void PlanAssistants(SourceExport export, Dictionary<string, WorkspaceStep> workspaces, Dictionary<string, DatasetStep> datasets, Dictionary<(string Tenant, string Reference), ModelStep> models, List<PlanStep> steps, MigrationReport report)
    {
        foreach (var assistant in export.Assistants)
        {
            var subject = $"{assistant.Name} ({assistant.Id})";
            if (!workspaces.TryGetValue(assistant.TenantId, out var workspace))
            {
                report.Add(FindingKind.Warning, "assistant", subject, "Its tenant is not in the export; it is not imported.");
                continue;
            }

            var uses = new List<SoftReference>();
            var request = new JsonObject { ["name"] = assistant.Name, ["description"] = assistant.Description };
            if (assistant.ChatModel is { } chat)
            {
                if (Find(models, assistant.TenantId, chat) is { } model)
                {
                    request["chatModel"] = Reference(steps, model);
                    uses.Add(new SoftReference("chatModel", model.Key));
                }
                else
                {
                    report.Add(FindingKind.Unmapped, "assistant", subject, $"Its chat model {chat} is not imported; it uses the workspace's default chat model.");
                }
            }

            MapGeneration(assistant, request);
            var retrieval = MapRetrieval(assistant, models, steps, uses, report, subject);
            MapPrompts(assistant, request, retrieval, report, subject);
            if (retrieval.Count > 0)
            {
                request["retrieval"] = retrieval;
            }

            var datasetKeys = new List<string>();
            foreach (var id in assistant.DatasetIds)
            {
                if (datasets.TryGetValue(id, out var dataset))
                {
                    datasetKeys.Add(dataset.Key);
                }
                else
                {
                    report.Add(FindingKind.Unmapped, "assistant", subject, $"Its dataset {id} is not in the export; it answers without it.");
                }
            }

            if (assistant.MetadataFilter)
            {
                report.Add(FindingKind.Unmapped, "assistant", subject, "Its metadata filter is not carried over; set the retrieval's metadata filter again.");
            }

            steps.Add(new AssistantStep($"assistant:{assistant.Id}", $"{subject} in {workspace.Name}", workspace.Key, request, datasetKeys, uses));
        }
    }

    private static void MapGeneration(SourceAssistant assistant, JsonObject request)
    {
        var settings = assistant.ModelSettings;
        var manual = false;
        foreach (var (source, target, enabled) in new[] { ("temperature", "temperature", "temperatureEnabled"), ("top_p", "topP", "topPEnabled"), ("presence_penalty", "presencePenalty", "presencePenaltyEnabled"), ("frequency_penalty", "frequencyPenalty", "frequencyPenaltyEnabled") })
        {
            if (Flag(settings[enabled]) != false && Number(settings[source]) is { } value)
            {
                request[target] = value;
                manual = true;
            }
        }

        if (Flag(settings["maxTokensEnabled"]) != false && Number(settings["max_tokens"]) is { } maxTokens && maxTokens >= 1)
        {
            request["maxOutputTokens"] = (int)maxTokens;
        }

        if (manual)
        {
            request["preset"] = "manual";
        }
    }

    private static JsonObject MapRetrieval(SourceAssistant assistant, Dictionary<(string Tenant, string Reference), ModelStep> models, List<PlanStep> steps, List<SoftReference> uses, MigrationReport report, string subject)
    {
        var retrieval = new JsonObject();
        if (assistant.SimilarityThreshold is { } threshold)
        {
            retrieval["similarityThreshold"] = Math.Clamp(threshold, 0, 1);
        }

        if (assistant.VectorSimilarityWeight is { } vector)
        {
            retrieval["keywordWeight"] = Math.Round(1 - Math.Clamp(vector, 0, 1), 6);
        }

        var candidates = assistant.TopK is { } topK ? Math.Clamp(topK, 1, 1024) : 1024;
        if (assistant.TopK is not null)
        {
            retrieval["rerankCandidates"] = candidates;
        }

        if (assistant.TopN is { } topN)
        {
            retrieval["topN"] = Math.Clamp(topN, 1, candidates);
        }

        if (assistant.RerankModel is { } rerank)
        {
            if (Find(models, assistant.TenantId, rerank) is { } model)
            {
                retrieval["rerankModel"] = Reference(steps, model);
                uses.Add(new SoftReference("retrieval.rerankModel", model.Key));
            }
            else
            {
                report.Add(FindingKind.Unmapped, "assistant", subject, $"Its rerank model {rerank} is not imported; it ranks without one.");
            }
        }

        return retrieval;
    }

    private static void MapPrompts(SourceAssistant assistant, JsonObject request, JsonObject retrieval, MigrationReport report, string subject)
    {
        var features = new JsonObject();
        foreach (var (key, value) in assistant.PromptSettings.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            switch (key)
            {
                case "system" when Text(value) is { Length: > 0 } system:
                    request["systemPrompt"] = system;
                    break;
                case "prologue" when Text(value) is { Length: > 0 } greeting:
                    request["greeting"] = greeting;
                    break;
                case "empty_response" when Text(value) is { Length: > 0 } empty:
                    request["emptyResponse"] = empty;
                    break;
                case "parameters" when value is JsonArray parameters:
                    var variables = new JsonArray();
                    foreach (var parameter in parameters.OfType<JsonObject>())
                    {
                        if (Text(parameter["key"]) is { Length: > 0 } name && name != "knowledge")
                        {
                            variables.Add(new JsonObject { ["key"] = name, ["optional"] = Flag(parameter["optional"]) ?? false });
                        }
                    }

                    if (variables.Count > 0)
                    {
                        request["variables"] = variables;
                    }

                    break;
                case "quote":
                    features["citations"] = Flag(value) ?? true;
                    break;
                case "refine_multiturn":
                    features["multiTurn"] = Flag(value) ?? false;
                    retrieval["multiTurn"] = Flag(value) ?? false;
                    break;
                case "keyword":
                    features["keywordAnalysis"] = Flag(value) ?? false;
                    retrieval["keywordAnalysis"] = Flag(value) ?? false;
                    break;
                case "tts":
                    features["textToSpeech"] = Flag(value) ?? false;
                    break;
                case "cross_languages" when value is JsonArray languages:
                    var tags = languages.Select(Text).OfType<string>().Select(SourceMappings.Language).OfType<string>().ToList();
                    if (tags.Count > 0)
                    {
                        retrieval["crossLanguages"] = new JsonArray([.. tags.Select(tag => (JsonNode)tag)]);
                    }

                    break;
                case "use_kg" when Flag(value) == true:
                    retrieval["expandGraph"] = true;
                    report.Add(FindingKind.Warning, "assistant", subject, "It searched a knowledge graph; it widens results with the graph's neighbours, which needs a compilation template group with a graph on its datasets.");
                    break;
                case "system" or "prologue" or "empty_response" or "parameters" or "cross_languages" or "use_kg":
                    break;
                default:
                    if (InUse(value))
                    {
                        report.Add(FindingKind.Unmapped, "assistant", subject, $"The prompt setting {key} is not in the mapping and was left out.");
                    }

                    break;
            }
        }

        if (features.Count > 0)
        {
            request["features"] = features;
        }
    }

    private static void PlanAgents(SourceExport export, Dictionary<string, WorkspaceStep> workspaces, Dictionary<string, DatasetStep> datasets, Dictionary<(string Tenant, string Reference), ModelStep> models, List<PlanStep> steps, MigrationReport report)
    {
        foreach (var agent in export.Agents)
        {
            var subject = $"{agent.Title} ({agent.Id})";
            if (agent.Category != "agent_canvas")
            {
                report.Add(FindingKind.Unmapped, "agent", subject, $"It is a '{agent.Category}' graph, an ingestion pipeline, which is not imported; build it again as a Prism-RAG pipeline.");
                continue;
            }

            if (!workspaces.TryGetValue(agent.TenantId, out var workspace))
            {
                report.Add(FindingKind.Warning, "agent", subject, "Its tenant is not in the export; it is not imported.");
                continue;
            }

            var converted = AgentDefinitionConverter.Convert(agent.Definition, new AgentConversionContext(
                id => datasets.TryGetValue(id, out var dataset) ? dataset.Key : null,
                reference => Find(models, agent.TenantId, reference) is { } model ? Reference(steps, model) : null));
            foreach (var element in converted.Unmapped)
            {
                report.Add(FindingKind.Unmapped, "agent", subject, $"{element.Kind} {element.Element}: {element.Detail}");
            }

            foreach (var warning in converted.Warnings)
            {
                report.Add(FindingKind.Warning, "agent", subject, warning);
            }

            steps.Add(new AgentStep($"agent:{agent.Id}", $"{subject} in {workspace.Name}", workspace.Key, agent.Title, agent.Description, agent.Tags, converted.Canvas, converted.DatasetKeys));
        }
    }

    // A source reference names a model "name@factory", or only "name" in some older rows.
    private static ModelStep? Find(Dictionary<(string Tenant, string Reference), ModelStep> models, string tenant, string reference)
    {
        if (models.TryGetValue((tenant, reference), out var exact))
        {
            return exact;
        }

        var (name, factory) = SourceMappings.ModelReference(reference);
        return factory is null
            ? models.Where(pair => pair.Key.Tenant == tenant && SourceMappings.ModelReference(pair.Key.Reference).Model == name).Select(pair => pair.Value).FirstOrDefault()
            : models.Where(pair => pair.Key.Tenant == tenant && string.Equals(pair.Key.Reference, reference, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Value).FirstOrDefault();
    }

    // model@instance@provider of a planned model.
    private static string Reference(List<PlanStep> steps, ModelStep model)
    {
        var provider = (ProviderStep)steps.First(step => step.Key == model.ProviderKey);
        return $"{model.Name}@{provider.Name}@{provider.ProviderId}";
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool? Flag(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<bool>(out var flag) ? flag : value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>() != 0 : Text(value) is { } text ? text is "true" or "1" : null
        : null;

    private static double? Number(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>()
        : Text(value) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        : null;

    private static bool InUse(JsonNode? value) => value switch
    {
        null => false,
        JsonArray array => array.Count > 0,
        JsonObject json => json.Count > 0,
        JsonValue item when item.TryGetValue<bool>(out var flag) => flag,
        JsonValue item when item.GetValueKind() == JsonValueKind.Number => item.GetValue<double>() != 0,
        JsonValue item when item.TryGetValue<string>(out var text) => text.Length > 0,
        _ => true,
    };
}
