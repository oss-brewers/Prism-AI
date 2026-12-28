using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Planes.Context;

/// <summary>The publication and activation of a context layer (T10.4; L04, sections 7 and 10; L06, section 7.1).</summary>
public sealed partial class ContextPlane
{
    /// <inheritdoc />
    /// <remarks>In order: each skill with its files (<c>PUT /skills/{name}/versions</c>), which Prism-RAG versions by its own hash, so that each
    /// template naming the skill at Studio's version is rewritten to Prism-RAG's; each template as a published version, a draft saved on the draft it
    /// starts from and published, in the plan's order, so that an extraction is published before the ingestion template that names it; then the
    /// datasets, memories and sources by name. Each step is idempotent: a skill and a template by content hash, a dataset, memory and source by name,
    /// so that a publication repeated after a failure stores nothing twice and adopts what the failed one stored.</remarks>
    public async ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(plan);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);

        // Skills first: a template is published against the version Prism-RAG stored.
        var skills = new Dictionary<string, string>(StringComparer.Ordinal);
        var rewrites = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var skill in plan.Skills)
        {
            var version = await PutSkillAsync(by, bound, skill, ct);
            skills[skill.Name] = version;
            // Prism-RAG writes a skill's version as sha256:<hex>; a bare hash is taken as the same.
            var stored = version.StartsWith("sha256:", StringComparison.Ordinal) ? $"{skill.Name}@{version}" : $"{skill.Name}@sha256:{version}";
            rewrites[$"{skill.Name}@sha256:{skill.Version}"] = stored;
            rewrites[$"{skill.Name}@{skill.Version}"] = stored;
            rewrites[skill.Name] = stored;
        }

        var identities = new List<TemplateIdentity>();
        for (var index = 0; index < plan.Templates.Count; index++)
        {
            var template = plan.Templates[index];
            var document = Node(template.Body) is JsonObject body ? body : new JsonObject();
            if (rewrites.Count > 0)
            {
                Rewrite(document, rewrites);
            }

            identities.Add(await PublishTemplateAsync(by, bound, template, document, index, ct));
        }

        // Datasets by name: one that exists is used, so that a publication repeated makes nothing twice. A dataset is the workspace's, so that every
        // builder of the layer sees it.
        var datasets = new Dictionary<string, string>(StringComparer.Ordinal);
        var known = plan.Datasets.Any(d => d.Existing is null) ? await NamesAsync(by, bound, "rag/v1/datasets?limit=200", ct) : [];
        foreach (var dataset in plan.Datasets)
        {
            if (dataset.Existing is { } existing)
            {
                datasets[dataset.Name] = existing;
            }
            else if (known.TryGetValue(dataset.Name, out var id))
            {
                datasets[dataset.Name] = id;
            }
            else
            {
                var request = new JsonObject { ["name"] = dataset.Name, ["sharingScope"] = "workspace" };
                if (dataset.EmbeddingModel is { } model)
                {
                    request["embeddingModel"] = model;
                }

                var made = await PostAsync(by, bound, "rag/v1/datasets", request, ContextCallKind.Write, ct);
                datasets[dataset.Name] = Text(made, "id") ?? throw Malformed("a dataset it made has no identifier");
            }
        }

        var memories = new Dictionary<string, string>(StringComparer.Ordinal);
        var memoryNames = plan.Memories.Count == 0 ? [] : await NamesAsync(by, bound, "rag/v1/memories", ct);
        foreach (var memory in plan.Memories)
        {
            if (memoryNames.TryGetValue(memory.Name, out var id))
            {
                memories[memory.Name] = id;
                continue;
            }

            var made = await PostAsync(by, bound, "rag/v1/memories", Memory(memory, identities), ContextCallKind.Write, ct);
            memories[memory.Name] = Text(made, "id") ?? throw Malformed("a memory it made has no identifier");
        }

        if (plan.Sources.Count > 0)
        {
            await ConnectSourcesAsync(by, bound, plan.Sources, datasets, ct);
        }

        var references = identities.Where(i => i.Kind == "ingestion").ToDictionary(i => i.Name, i => i.Reference, StringComparer.Ordinal);
        return new ContextPublication
        {
            Templates = identities,
            Datasets = datasets,
            Memories = memories,
            Skills = skills,
            Pins = [.. plan.Pins.Select(pin => new DatasetPin(datasets.GetValueOrDefault(pin.Dataset) ?? pin.Dataset)
            {
                Templates = [.. pin.Templates.Select(t => references.GetValueOrDefault(t) ?? t)],
            })],
        };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(pins);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var preview = new List<DatasetActivation>();
        foreach (var pin in pins)
        {
            // Prism-RAG has no dry run of a change of pins: every document of the dataset is what re-ingesting every document may ingest again.
            using var response = await transport.SendAsync(by, bound,
                () => new HttpRequestMessage(HttpMethod.Get, new Uri($"rag/v1/datasets/{Uri.EscapeDataString(pin.Dataset)}/stats", UriKind.Relative)), ContextCallKind.Read, ct);
            var stats = await ContextTransport.ReadAsync(response, ct);
            var documents = Number(stats, "documents");
            preview.Add(new DatasetActivation(pin.Dataset) { Documents = documents, Affected = documents });
        }

        return preview;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(pins);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var activated = new List<DatasetActivation>();
        foreach (var pin in pins)
        {
            var dataset = $"rag/v1/datasets/{Uri.EscapeDataString(pin.Dataset)}";
            var pinned = await SendJsonAsync(by, bound, HttpMethod.Put, dataset + "/templates", new JsonObject { ["templates"] = new JsonArray([.. pin.Templates.Select(t => (JsonNode)t)]) },
                ContextCallKind.Write, ct);
            var runs = 0;
            if (reapply == ReapplyMode.AllDocuments)
            {
                // Re-ingestion is Prism-RAG's own operation: its runs are followed through the forwarded routes of the dataset.
                var reapplied = await PostAsync(by, bound, dataset + "/documents:reapply", new JsonObject(), ContextCallKind.Write, ct);
                runs = Array(reapplied, "runs").Count();
            }

            activated.Add(new DatasetActivation(pin.Dataset) { Affected = Number(pinned, "affectedDocuments"), Reingesting = runs });
        }

        return activated;
    }

    /// <summary>True when a finding of Prism-RAG's validation is about a name the publication stores before the template: another template of the
    /// batch (<c>TPL-401</c>, such as an ingestion template's extraction), or a skill of Studio's catalogue (<c>TPL-402</c>: a bare name, or one at a
    /// version by hash, never a reference of Prism-RAG's own with a <c>/</c> or a version number).</summary>
    internal static bool StoredFirst(TemplateDocument template, string? code, string? pointer, IReadOnlySet<string> siblings)
    {
        if (code is not ("TPL-401" or "TPL-402") || pointer is null || At(template.Body, pointer) is not { ValueKind: JsonValueKind.String } value)
        {
            return false;
        }

        var named = value.GetString()!;
        return code == "TPL-401"
            ? siblings.Contains(named)
            : !named.Contains('/', StringComparison.Ordinal) && (!named.Contains('@', StringComparison.Ordinal) || named.Contains("@sha256:", StringComparison.Ordinal));
    }

    /// <summary>The value at a JSON Pointer of a document; null when there is none.</summary>
    internal static JsonElement? At(JsonElement document, string pointer)
    {
        var at = document;
        foreach (var token in pointer.Split('/').Skip(1).Select(t => t.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)))
        {
            if (at.ValueKind == JsonValueKind.Object && at.TryGetProperty(token, out var next))
            {
                at = next;
            }
            else if (at.ValueKind == JsonValueKind.Array && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < at.GetArrayLength())
            {
                at = at[i];
            }
            else
            {
                return null;
            }
        }

        return at;
    }

    /// <summary>Replaces each <c>skill</c> of a template that names a skill at Studio's version with the version Prism-RAG stored.</summary>
    internal static void Rewrite(JsonNode? node, IReadOnlyDictionary<string, string> rewrites)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (name, value) in item.ToList())
                {
                    if (name == "skill" && value is JsonValue text && text.TryGetValue<string>(out var skill) && rewrites.TryGetValue(skill, out var stored))
                    {
                        item[name] = stored;
                    }
                    else
                    {
                        Rewrite(value, rewrites);
                    }
                }

                break;
            case JsonArray list:
                foreach (var value in list)
                {
                    Rewrite(value, rewrites);
                }

                break;
        }
    }

    /// <summary>A skill's files as a zip, <c>SKILL.md</c> at its root, put to Prism-RAG, which answers the version it stored the files at.</summary>
    private async Task<string> PutSkillAsync(Principal by, ContextBinding bound, SkillPackage skill, CancellationToken ct)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in skill.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                var content = file.Content ?? throw new PlaneException(StudioErrors.Create(StudioErrors.ContextRejected,
                    $"The file '{file.Path}' of the skill '{skill.Name}' was not read from Studio's store.") with
                { Details = new Dictionary<string, string> { ["skill"] = skill.Name } });
                var entry = archive.CreateEntry(file.Path, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                await using var stream = await entry.OpenAsync(ct);
                await stream.WriteAsync(content, ct);
            }
        }

        var bytes = zip.ToArray();
        using var response = await transport.SendAsync(by, bound, () =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return new HttpRequestMessage(HttpMethod.Put, new Uri($"rag/v1/skills/{Uri.EscapeDataString(skill.Name)}/versions", UriKind.Relative)) { Content = content };
        }, ContextCallKind.Write, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            throw await RejectedAsync(response, $"The skill '{skill.Name}'", index: null, kind: "skill", skill.Name, ct);
        }

        var stored = await ContextTransport.ReadAsync(response, ct);
        return Text(stored, "version") ?? throw Malformed("a skill it stored has no version");
    }

    /// <summary>A template as a published version: its draft saved on the draft it starts from, then published. Publishing a draft that is the latest
    /// version answers that version, so that a second publication is a no-op. A refusal is <c>studio.context.rejected</c> with Prism-RAG's findings.</summary>
    private async Task<TemplateIdentity> PublishTemplateAsync(Principal by, ContextBinding bound, TemplateDocument template, JsonObject document, int index, CancellationToken ct)
    {
        var path = $"rag/v1/templates/{Uri.EscapeDataString(template.Kind)}/{Uri.EscapeDataString(template.Name)}";
        for (var attempt = 1; ; attempt++)
        {
            string? baseHash = null;
            using (var current = await transport.SendAsync(by, bound, () => new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative)), ContextCallKind.Read, ct))
            {
                if (current.StatusCode != HttpStatusCode.NotFound)
                {
                    baseHash = Text(await ContextTransport.ReadAsync(current, ct), "draftHash");
                }
            }

            var text = new JsonObject { ["baseHash"] = baseHash, ["document"] = document.DeepClone() }.ToJsonString();
            using var saved = await transport.SendAsync(by, bound,
                () => new HttpRequestMessage(HttpMethod.Put, new Uri(path + "/draft", UriKind.Relative)) { Content = new StringContent(text, Encoding.UTF8, "application/json") },
                ContextCallKind.Write, ct);
            if (saved.StatusCode == HttpStatusCode.Conflict && attempt == 1)
            {
                // Another save came between the read and this one: read the draft again, once.
                continue;
            }

            if (saved.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                throw await RejectedAsync(saved, $"The template '{template.Name}'", index, template.Kind, template.Name, ct);
            }

            var draft = await ContextTransport.ReadAsync(saved, ct);
            var publish = new JsonObject { ["draftHash"] = Text(draft, "draftHash") }.ToJsonString();
            using var published = await transport.SendAsync(by, bound,
                () => new HttpRequestMessage(HttpMethod.Post, new Uri(path + ":publish", UriKind.Relative)) { Content = new StringContent(publish, Encoding.UTF8, "application/json") },
                ContextCallKind.Write, ct);
            if (published.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                throw await RejectedAsync(published, $"The template '{template.Name}'", index, template.Kind, template.Name, ct);
            }

            var answer = await ContextTransport.ReadAsync(published, ct);
            return new TemplateIdentity(template.Kind, template.Name, Text(answer, "identity") ?? throw Malformed($"the template '{template.Name}' it published has no identity"));
        }
    }

    /// <summary>A memory as Prism-RAG makes one: its name, what it keeps, and its extraction template at the version just published.</summary>
    private static JsonObject Memory(MemoryRequest memory, IReadOnlyList<TemplateIdentity> published)
    {
        var request = new JsonObject { ["name"] = memory.Name, ["sharingScope"] = "workspace" };
        if (memory.Settings.ValueKind == JsonValueKind.Object && memory.Settings.TryGetProperty("extract", out var extract) && extract.ValueKind == JsonValueKind.Array)
        {
            request["types"] = JsonNode.Parse(extract.GetRawText());
        }

        if (memory.Extraction is { } extraction)
        {
            request["extractionTemplate"] = published.FirstOrDefault(t => t.Kind == "extraction" && t.Name == extraction)?.Reference ?? extraction;
        }

        return request;
    }

    /// <summary>Each source as a data source of Prism-RAG, named after its dataset and connector, linked to its dataset with its schedule; both by name, so
    /// that a repeat makes neither twice.</summary>
    private async Task ConnectSourcesAsync(Principal by, ContextBinding bound, IReadOnlyList<SourceRequest> sources, IReadOnlyDictionary<string, string> datasets, CancellationToken ct)
    {
        var existing = await NamesAsync(by, bound, "rag/v1/data-sources", ct);
        foreach (var source in sources)
        {
            var dataset = datasets.GetValueOrDefault(source.Dataset) ?? source.Dataset;
            var name = $"{source.Dataset}-{source.Connector}".ToLowerInvariant();
            if (!existing.TryGetValue(name, out var id))
            {
                var made = await PostAsync(by, bound, "rag/v1/data-sources",
                    new JsonObject { ["name"] = name, ["connectorId"] = source.Connector, ["settings"] = Node(source.Settings) ?? new JsonObject() }, ContextCallKind.Write, ct);
                id = Text(made, "id") ?? throw Malformed("a data source it made has no identifier");
                existing[name] = id;
            }

            var links = await NamesAsync(by, bound, $"rag/v1/datasets/{Uri.EscapeDataString(dataset)}/data-sources", ct, name: "dataSource");
            if (!links.ContainsKey(id))
            {
                var link = new JsonObject { ["dataSource"] = id };
                if (source.Schedule is { } schedule)
                {
                    link["schedule"] = schedule;
                }

                await PostAsync(by, bound, $"rag/v1/datasets/{Uri.EscapeDataString(dataset)}/data-sources", link, ContextCallKind.Write, ct);
            }
        }
    }

    /// <summary><c>studio.context.rejected</c> from Prism-RAG's refusal: its findings as fields, by the template's index in the plan.</summary>
    private static async Task<PlaneException> RejectedAsync(HttpResponseMessage response, string what, int? index, string kind, string name, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonElement problem = default;
        try
        {
            problem = text.Length == 0 ? default : JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            // Not a problem document: the status says it.
        }

        var at = index is { } i ? "/templates/" + i.ToString(CultureInfo.InvariantCulture) : "/skills/" + name;
        var fields = Array(problem, "findings").Where(f => Text(f, "severity") is null or "error")
            .Select(f => new FieldError(at + (Text(f, "pointer") ?? string.Empty), Text(f, "code") ?? "TPL-000", Text(f, "message") ?? "Prism-RAG refused it.")).ToList();
        var detail = Text(problem, "detail") ?? Text(problem, "title") ?? fields.FirstOrDefault()?.Message ?? "Prism-RAG refused it.";
        if (fields.Count == 0)
        {
            fields.Add(new FieldError(at, Text(problem, "code") ?? "TPL-000", detail));
        }

        return new PlaneException(StudioErrors.Create(StudioErrors.ContextRejected, $"{what} was refused by Prism-RAG: {detail}") with
        {
            Fields = fields,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = "prism-rag", ["kind"] = kind, ["name"] = name },
        });
    }

    private static PlaneException Malformed(string what) =>
        new(StudioErrors.Create(StudioErrors.ContextUnavailable, $"Prism-RAG's answer is not what its API describes: {what}.") with { Retryable = false });
}
