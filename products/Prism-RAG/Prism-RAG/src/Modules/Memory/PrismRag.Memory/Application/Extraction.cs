using PrismRag.Abstractions.Models;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Application;

/// <summary>
/// The default prompts of the extraction of each type (FR-MEM-005). The user prompt holds the messages at
/// <c>{messages}</c>; a custom one without it has the messages after it.
/// </summary>
internal static class ExtractionPrompts
{
    public const string MessagesPlaceholder = "{messages}";

    private const string Rules =
        "Write each item so that it stands on its own, read months later without the conversation. Refer to the user as \"the user\". " +
        "Keep only what the user said or plainly confirmed; leave out greetings, questions and what the assistant merely suggested. " +
        "For each item list the numbers of the messages it comes from in \"sources\". Give dates as ISO 8601 when the messages state them, otherwise null. " +
        "Answer with the JSON object only. When there is nothing to keep, answer {\"items\": []}.";

    private const string User = "Extract the {type} items from these messages.\n\n{messages}";

    private static readonly Dictionary<string, string> _system = new(StringComparer.Ordinal)
    {
        [MemoryTypes.Semantic] = "You extract lasting facts and preferences from a conversation for a long-term memory: who the user is, what they like and dislike, what they have, their settings and constraints. One fact per item. " + Rules,
        [MemoryTypes.Episodic] = "You extract events from a conversation for a long-term memory: what happened or was done, when, and in what context. One event per item; put its date or time in \"at\". " + Rules,
        [MemoryTypes.Procedural] = "You extract how-to knowledge from a conversation for a long-term memory: the steps of a task, rules to keep, and how the user wants things done. One procedure or rule per item, its steps numbered in order. " + Rules,
    };

    /// <summary>The JSON schema of an answer.</summary>
    public static JsonElement Schema { get; } = JsonElement.Parse("""
        {"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{
          "content":{"type":"string"},
          "sources":{"type":"array","items":{"type":"integer"}},
          "at":{"type":["string","null"]},
          "validFrom":{"type":["string","null"]},
          "validTo":{"type":["string","null"]}},
          "required":["content","sources","at","validFrom","validTo"],"additionalProperties":false}}},
          "required":["items"],"additionalProperties":false}
        """).Clone();

    public static (string System, string User) Defaults(string type) => (_system[type], User);

    /// <summary>The user prompt with the type and the messages in it.</summary>
    public static string Render(string prompt, string type, IReadOnlyList<MemoryMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(messages);
        var listing = new StringBuilder();
        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];
            listing.Append(CultureInfo.InvariantCulture, $"[{index + 1}] {message.Role} ({message.At:yyyy-MM-dd HH:mm} UTC): {message.Content.ReplaceLineEndings(" ")}\n");
        }

        var rendered = prompt.Replace("{type}", type, StringComparison.Ordinal);
        return rendered.Contains(MessagesPlaceholder, StringComparison.Ordinal)
            ? rendered.Replace(MessagesPlaceholder, listing.ToString().TrimEnd(), StringComparison.Ordinal)
            : rendered.TrimEnd() + "\n\n" + listing.ToString().TrimEnd();
    }
}

/// <summary>An item a model extracted, before it is checked against those already kept.</summary>
/// <param name="Content">What it says.</param>
/// <param name="Sources">The messages it comes from.</param>
/// <param name="At">When what it says happened.</param>
/// <param name="ValidFrom">From when it holds.</param>
/// <param name="ValidTo">Until when it holds.</param>
internal sealed record ExtractedItem(string Content, IReadOnlyList<MemoryMessage> Sources, DateTimeOffset At, DateTimeOffset? ValidFrom, DateTimeOffset? ValidTo);

/// <summary>Asks the chat model for the items of one type in a group of messages, with the memory's prompts and temperature.</summary>
internal static class ItemExtractor
{
    /// <summary>The extraction template a memory runs for a type it has no prompts of its own for (C4.8).</summary>
    public const string Template = "builtin/memory-items@1";

    public static async Task<IReadOnlyList<ExtractedItem>> ExtractAsync(IChatClient client, MemoryAggregate memory, string type, IReadOnlyList<MemoryMessage> messages, CancellationToken cancellationToken) =>
        await ExtractAsync(client, null, memory, type, messages, cancellationToken).ConfigureAwait(false);

    public static async Task<IReadOnlyList<ExtractedItem>> ExtractAsync(IChatClient client, IExtractionService? extraction, MemoryAggregate memory, string type, IReadOnlyList<MemoryMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        return await ExtractAsync(_ => ValueTask.FromResult(client), extraction, memory, type, messages, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The items of one type; the chat model is resolved only when the memory's own prompts are asked.</summary>
    public static async Task<IReadOnlyList<ExtractedItem>> ExtractAsync(Func<CancellationToken, ValueTask<IChatClient>> chat, IExtractionService? extraction, MemoryAggregate memory, string type, IReadOnlyList<MemoryMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(memory);
        var settings = ExtractionSettings.Parse(memory.Extraction);
        var (system, user) = ExtractionPrompts.Defaults(type);
        var custom = settings.Prompts.GetValueOrDefault(type);
        if (custom is null && extraction is not null)
        {
            return await TemplateAsync(extraction, memory, type, messages, cancellationToken).ConfigureAwait(false);
        }

        List<ChatMessage> prompt =
        [
            new(ChatRole.System, custom?.SystemPrompt ?? system),
            new(ChatRole.User, ExtractionPrompts.Render(custom?.UserPrompt ?? user, type, messages)),
        ];
        var options = new ChatOptions
        {
            Temperature = (float)settings.Temperature,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(ExtractionPrompts.Schema, "memory_items", $"The {type} items of the messages."),
        };
        var client = await chat(cancellationToken).ConfigureAwait(false);
        var response = await client.GetResponseAsync(prompt, options, cancellationToken).ConfigureAwait(false);
        return Parse(response.Text, messages);
    }

    // The memory-items template over the messages, which are its sources; a failed run leaves the messages waiting.
    private static async Task<IReadOnlyList<ExtractedItem>> TemplateAsync(IExtractionService extraction, MemoryAggregate memory, string type, IReadOnlyList<MemoryMessage> messages, CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            return [];
        }

        var byId = messages.ToDictionary(message => message.Id.ToString("N"), StringComparer.Ordinal);
        var sources = messages.Select(message => new ExtractionSource(message.Id.ToString("N"), string.Create(CultureInfo.InvariantCulture, $"{message.Role} ({message.At:yyyy-MM-dd HH:mm} UTC): {message.Content}")) { Kind = "message" }).ToList();
        var outcome = await extraction.ExtractAsync(new ExtractionRequest(Template, sources)
        {
            ResourceId = memory.Id.ToString(),
            Model = memory.ChatModel,
            Placeholders = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = type },
            Now = messages.Max(message => message.At),
        }, cancellationToken).ConfigureAwait(false);
        if (outcome.IsFailure)
        {
            throw new InvalidOperationException($"The extraction of the memory's {type} items failed: {outcome.Error.Message}");
        }

        var extracted = new List<ExtractedItem>();
        foreach (var item in outcome.Value.Items)
        {
            var value = JsonSerializer.SerializeToElement(item.Value);
            var content = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()!.Trim() : string.Empty;
            var itemType = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("type", out var typed) && typed.ValueKind == JsonValueKind.String ? typed.GetString() : null;
            if (content.Length == 0 || (itemType is not null && !string.Equals(itemType, type, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // The messages it names by number, or by identifier where the run narrowed its sources; all of them when it names none.
            var numbered = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("sources", out var listed) && listed.ValueKind == JsonValueKind.Array
                ? listed.EnumerateArray().Where(number => number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var at) && at >= 1 && at <= messages.Count).Select(number => messages[number.GetInt32() - 1])
                : [];
            var named = item.Sources.Count < messages.Count ? item.Sources.Select(id => byId.GetValueOrDefault(id)).OfType<MemoryMessage>() : [];
            var from = numbered.Concat(named).Distinct().ToList();
            if (from.Count == 0)
            {
                from = [.. messages];
            }

            if (content.Length > MemoryItem.MaximumContentLength)
            {
                content = content[..MemoryItem.MaximumContentLength];
            }

            extracted.Add(new ExtractedItem(content, from, Date(value, "at") ?? from.Max(message => message.At), Date(value, "valid_from") ?? Date(value, "validFrom"), Date(value, "valid_to") ?? Date(value, "validTo")));
        }

        return extracted;
    }

    /// <summary>The items of an answer; an answer that holds no JSON object holds none.</summary>
    public static IReadOnlyList<ExtractedItem> Parse(string? answer, IReadOnlyList<MemoryMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (string.IsNullOrWhiteSpace(answer) || messages.Count == 0)
        {
            return [];
        }

        var start = answer.IndexOf('{', StringComparison.Ordinal);
        var end = answer.LastIndexOf('}', StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            return [];
        }

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(answer[start..(end + 1)]);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return [];
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var extracted = new List<ExtractedItem>();
        foreach (var item in items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object))
        {
            var content = item.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString()!.Trim() : string.Empty;
            if (content.Length == 0)
            {
                continue;
            }

            // The messages it names, or all of the group when it names none that exists.
            var sources = item.TryGetProperty("sources", out var named) && named.ValueKind == JsonValueKind.Array
                ? named.EnumerateArray().Where(number => number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var at) && at >= 1 && at <= messages.Count)
                    .Select(number => messages[number.GetInt32() - 1]).Distinct().ToList()
                : [];
            if (sources.Count == 0)
            {
                sources = [.. messages];
            }

            if (content.Length > MemoryItem.MaximumContentLength)
            {
                content = content[..MemoryItem.MaximumContentLength];
            }

            extracted.Add(new ExtractedItem(content, sources, Date(item, "at") ?? sources.Max(message => message.At), Date(item, "validFrom"), Date(item, "validTo")));
        }

        return extracted;
    }

    private static DateTimeOffset? Date(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;
}

/// <summary>The extraction of a memory's waiting messages (FR-MEM-006): queued with every write.</summary>
internal sealed record MemoryExtractionJob(WorkspaceId Workspace, Guid Memory) : IJobPayload<MemoryExtractionJob>
{
    /// <summary>The queue the job runs in, which the workers serve.</summary>
    public const string Queue = "memory";

    private const string MemoryKey = "memory";

    public static string JobType => "memory.extract";

    public static MemoryExtractionJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new MemoryExtractionJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing[MemoryKey]));
    }

    /// <summary>Schedules the job with the change that wrote messages, in its transaction; one waits at a time per memory.</summary>
    public static void Schedule(IJobScheduler jobs, MemoryDbContext context, MemoryAggregate memory, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(ids);
        jobs.Schedule(context, new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = Queue,
            JobType = JobType,
            Workspace = memory.WorkspaceId,
            FairShareKey = memory.WorkspaceId.ToString(),
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { [MemoryKey] = memory.Id.ToString() },
        }, new EnqueueOptions { DeduplicationKey = $"memory.extract:{memory.Id}" });
    }
}

/// <summary>
/// Extracts a memory's waiting messages (FR-MEM-002, FR-MEM-006): their records go to the index as the raw type first,
/// then, per group of end user, agent and session, the chat model is asked for the items of each extracted type the
/// memory keeps. An item as similar as the threshold to one already kept for the same end user, or the same once
/// normalised, is not kept twice: it adds its messages to the sources of the one kept. The memory then forgets its oldest
/// to stay within its limit. A model that fails leaves the messages waiting and the job is tried again.
/// </summary>
internal sealed partial class MemoryExtractionJobHandler(
    MemoryDbContext context,
    MemoryIndex index,
    IModelResolver models,
    ForgettingPolicy forgetting,
    IOptions<MemoryOptions> options,
    TimeProvider clock,
    ILogger<MemoryExtractionJobHandler> logger,
    IServiceProvider services) : IJobHandler<MemoryExtractionJob>
{
    /// <summary>The feature the extraction's model calls are counted against.</summary>
    public const string Feature = ModelFeatures.MemoryExtract;

    /// <summary>The most batches one job extracts; the rest wait for the next job.</summary>
    public const int MaximumBatches = 10;

    public async Task<JobOutcome> HandleAsync(MemoryExtractionJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(jobContext);
        try
        {
            return await RunAsync(payload, jobContext, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A memory deleted while its job ran took its messages with it, and its new items have nothing to belong to:
            // there is nothing left to do. Any other failure, such as a write that changed the memory meanwhile, is tried again.
            context.ChangeTracker.Clear();
            if (!await context.Memories.AnyAsync(memory => memory.Id == payload.Memory, cancellationToken).ConfigureAwait(false))
            {
                return JobOutcome.Completed;
            }

            throw;
        }
    }

    private async Task<JobOutcome> RunAsync(MemoryExtractionJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        if (await context.Memories.FirstOrDefaultAsync(memory => memory.Id == payload.Memory, cancellationToken).ConfigureAwait(false) is not { } memory)
        {
            return JobOutcome.Completed;
        }

        await index.EnsureAsync(memory, cancellationToken).ConfigureAwait(false);
        await IndexWaitingAsync(memory, cancellationToken).ConfigureAwait(false);
        for (var batch = 0; batch < MaximumBatches; batch++)
        {
            var waiting = await context.Messages.Where(message => message.MemoryId == memory.Id && message.ExtractedAt == null)
                .OrderBy(message => message.Seq).Take(options.Value.ExtractionBatch).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (waiting.Count == 0)
            {
                break;
            }

            try
            {
                await ExtractAsync(memory, waiting, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OperationCanceledException and not DbUpdateException)
            {
                // The messages stay, searchable as raw, and wait for the next attempt.
                context.ChangeTracker.Clear();
                LogFailed(logger, memory.Id, failure);
                return jobContext.IsLastAttempt
                    ? JobOutcome.Fail($"The extraction of memory {memory.Id} failed: {failure.Message}")
                    : JobOutcome.Retry($"The extraction of memory {memory.Id} failed: {failure.Message}");
            }

            await IndexWaitingAsync(memory, cancellationToken).ConfigureAwait(false);
        }

        await forgetting.ApplyAsync(memory, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    // Writes the records of the messages and items whose records wait, and marks them written.
    private async Task IndexWaitingAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var messages = await context.Messages.Where(message => message.MemoryId == memory.Id && message.IndexedAt == null).OrderBy(message => message.Seq).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = await context.Items.Where(item => item.MemoryId == memory.Id && item.IndexedAt == null).OrderBy(item => item.CreatedAt).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (messages.Count == 0 && items.Count == 0)
        {
            return;
        }

        var vectors = await index.EmbedAsync(memory, [.. messages.Select(message => message.Content), .. items.Select(item => item.Content)], ModelLane.Background, cancellationToken).ConfigureAwait(false);
        var records = messages.Select((message, at) => MemoryIndex.Record(memory, message, vectors[at], now))
            .Concat(items.Select((item, at) => MemoryIndex.Record(memory, item, vectors[messages.Count + at], now))).ToList();
        await index.Of(memory).UpsertAsync(records, cancellationToken).ConfigureAwait(false);
        foreach (var message in messages)
        {
            message.IndexedAt = now;
        }

        foreach (var item in items)
        {
            item.IndexedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ExtractAsync(MemoryAggregate memory, IReadOnlyList<MemoryMessage> waiting, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var types = memory.ExtractedTypes;
        if (types.Count > 0)
        {
            // The chat model is resolved once, and only for a type the memory has prompts of its own for.
            IChatClient? client = null;
            async ValueTask<IChatClient> ChatAsync(CancellationToken token) =>
                client ??= await models.ChatAsync(new ModelUse(Feature, memory.Id.ToString()) { Lane = ModelLane.Background }, memory.ChatModel is { } chat ? chat : null, token).ConfigureAwait(false);
            var extraction = services.GetService(typeof(IExtractionService)) as IExtractionService;
            var kept = new List<(MemoryItem Item, ReadOnlyMemory<float> Vector)>();
            foreach (var group in waiting.GroupBy(message => (message.EndUser, message.AgentId, message.SessionId)).OrderBy(group => group.Min(message => message.Seq)))
            {
                var messages = group.ToList();
                foreach (var type in types)
                {
                    var extracted = await ItemExtractor.ExtractAsync(ChatAsync, extraction, memory, type, messages, cancellationToken).ConfigureAwait(false);
                    if (extracted.Count > 0)
                    {
                        await KeepAsync(memory, type, group.Key, extracted, kept, now, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        foreach (var message in waiting)
        {
            message.ExtractedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // Adds the extracted items that are new and merges the others into the items they repeat.
    private async Task KeepAsync(MemoryAggregate memory, string type, (string? EndUser, string? AgentId, string? SessionId) tags, IReadOnlyList<ExtractedItem> extracted, List<(MemoryItem Item, ReadOnlyMemory<float> Vector)> kept, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var vectors = await index.EmbedAsync(memory, [.. extracted.Select(item => item.Content)], ModelLane.Background, cancellationToken).ConfigureAwait(false);
        var threshold = options.Value.DuplicateSimilarity;
        for (var at = 0; at < extracted.Count; at++)
        {
            var candidate = extracted[at];
            var vector = vectors[at];
            var normalised = Normalise(candidate.Content);
            var sources = candidate.Sources.Select(message => message.Id).ToArray();

            // The same as one kept in this job, or as one kept before.
            var repeated = kept.FirstOrDefault(entry => entry.Item.Type == type && entry.Item.EndUser == tags.EndUser
                && (Normalise(entry.Item.Content) == normalised || Cosine(entry.Vector.Span, vector.Span) >= threshold)).Item
                ?? await RepeatedAsync(memory, type, tags.EndUser, normalised, vector, threshold, cancellationToken).ConfigureAwait(false);
            if (repeated is not null)
            {
                repeated.SourceMessageIds = [.. repeated.SourceMessageIds.Concat(sources).Distinct()];
                repeated.UpdatedAt = now;
                continue;
            }

            var item = new MemoryItem
            {
                Id = IdFactory.System.NewGuid(),
                WorkspaceId = memory.WorkspaceId,
                MemoryId = memory.Id,
                Type = type,
                Content = candidate.Content,
                SourceMessageIds = sources,
                EndUser = tags.EndUser,
                AgentId = tags.AgentId,
                SessionId = tags.SessionId,
                At = candidate.At,
                ValidFrom = candidate.ValidFrom,
                ValidTo = candidate.ValidTo,
                SizeBytes = MemorySizes.Of(candidate.Content),
                CreatedAt = now,
                UpdatedAt = now,
            };
            context.Items.Add(item);
            memory.Grow(item.SizeBytes);
            kept.Add((item, vector));
        }
    }

    // An item kept before that the candidate repeats: the same once normalised, or as similar as the threshold.
    private async Task<MemoryItem?> RepeatedAsync(MemoryAggregate memory, string type, string? endUser, string normalised, ReadOnlyMemory<float> vector, double threshold, CancellationToken cancellationToken)
    {
        var same = await context.Items.Where(item => item.MemoryId == memory.Id && item.Type == type && item.EndUser == endUser && item.ForgottenAt == null)
            .OrderByDescending(item => item.CreatedAt).Take(1000).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (same.Find(item => Normalise(item.Content) == normalised) is { } exact)
        {
            return exact;
        }

        if (!index.Capabilities.HasFlag(SearchCapabilities.Dense))
        {
            return null;
        }

        var filter = Filter.And(Filter.Eq(IndexFields.Kind, type), endUser is null ? Filter.Not(Filter.Exists(IndexFields.EndUser)) : Filter.Eq(IndexFields.EndUser, endUser));
        var found = await index.Of(memory).SearchAsync(new SearchRequest(MemoryIndex.Scope(memory)) { Dense = new DenseQuery(vector, 1, MinimumSimilarity: threshold), Filter = filter, Limit = 1 }, cancellationToken).ConfigureAwait(false);
        return found.Hits.Count > 0 && Guid.TryParse(found.Hits[0].Record.Id, out var id) && (found.Hits[0].DenseScore ?? found.Hits[0].Score) >= threshold
            ? same.Find(item => item.Id == id) ?? await context.Items.FirstOrDefaultAsync(item => item.Id == id && item.ForgottenAt == null, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Text as it is compared for sameness: upper case, its letters and digits, single spaces.</summary>
    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalised = new StringBuilder(text.Length);
        var space = false;
        foreach (var character in text.ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                if (space && normalised.Length > 0)
                {
                    normalised.Append(' ');
                }

                normalised.Append(character);
                space = false;
            }
            else
            {
                space = true;
            }
        }

        return normalised.ToString();
    }

    /// <summary>The cosine similarity of two vectors; 0 when either is empty or of another length.</summary>
    public static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length == 0 || left.Length != right.Length)
        {
            return 0;
        }

        double dot = 0, leftNorm = 0, rightNorm = 0;
        for (var at = 0; at < left.Length; at++)
        {
            dot += left[at] * right[at];
            leftNorm += left[at] * left[at];
            rightNorm += right[at] * right[at];
        }

        return leftNorm == 0 || rightNorm == 0 ? 0 : dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The extraction of memory {Memory} failed; its messages wait for the next attempt.")]
    private static partial void LogFailed(ILogger logger, Guid memory, Exception failure);
}
