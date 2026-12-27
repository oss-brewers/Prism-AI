using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace PrismRag.Plugins.Compilation.Tests;

/// <summary>
/// A chat model that answers the compilers' prompts by rule, the same prompt the same way: a summary names the first
/// words of what it summarises; claims quote the first three words of each passage; topics are each passage's first
/// word, with its second as a sub-topic; the central topic is the first topic. It records every prompt.
/// </summary>
internal sealed class RuleChatClient : IChatClient
{
    public ConcurrentQueue<string> Prompts { get; } = new();

    /// <summary>When set, every summary is this text instead.</summary>
    public string? Summary { get; init; }

    /// <summary>When set, every claim list also has a claim whose quote is in no passage.</summary>
    public bool InventsAClaim { get; init; }

    /// <summary>The parent page the blueprint gives new pages; none when null.</summary>
    public string? Parent { get; init; }

    /// <summary>When set, the topic prompt is answered with text that is not JSON.</summary>
    public bool BreaksTopics { get; init; }

    /// <summary>When set, a community report prompt is answered with text that is not JSON.</summary>
    public bool BreaksReports { get; init; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var prompt = messages.Last(message => message.Role == ChatRole.User).Text;
        Prompts.Enqueue(prompt);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer(prompt))));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    /// <summary>The passages of a prompt, by their numbers.</summary>
    public static IReadOnlyList<string> Passages(string prompt)
    {
        var passages = new List<string>();
        var marker = prompt.IndexOf("\n[1]\n", StringComparison.Ordinal);
        if (marker < 0)
        {
            return passages;
        }

        foreach (var block in prompt[(marker + 1)..].Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n', 2);
            if (lines.Length == 2 && lines[0].StartsWith('[', StringComparison.Ordinal) && lines[0].EndsWith(']', StringComparison.Ordinal))
            {
                passages.Add(lines[1].Trim());
            }
        }

        return passages;
    }

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private string Answer(string prompt)
    {
        if (prompt.StartsWith("You write the report of a community", StringComparison.Ordinal))
        {
            // A report titled after the first numbered line, with one finding that cites it.
            if (BreaksReports)
            {
                return "I cannot write that report.";
            }

            var first = prompt.Split('\n').FirstOrDefault(line => line.StartsWith("1. ", StringComparison.Ordinal))?[3..] ?? "nothing";
            var name = first.Split(new[] { " (", ":" }, 2, StringSplitOptions.None)[0];
            return JsonSerializer.Serialize(new { title = $"Group of {name}", summary = $"Entities around {name}.", findings = new[] { new { statement = $"{name} is central.", sources = new[] { 1 } } }, rating = 6 });
        }

        var passages = Passages(prompt);
        if (prompt.StartsWith("List the atomic claims", StringComparison.Ordinal))
        {
            var claims = passages.Select((passage, index) => new { statement = "It says " + string.Join(' ', Words(passage).Take(5)), quote = string.Join(' ', Words(passage).Take(3)), passage = index + 1 }).ToList<object>();
            if (InventsAClaim)
            {
                claims.Add(new { statement = "The moon is cheese.", quote = "made of cheese", passage = 1 });
            }

            return JsonSerializer.Serialize(new { claims });
        }

        if (prompt.StartsWith("Map the topics", StringComparison.Ordinal))
        {
            if (BreaksTopics)
            {
                return "I would rather not.";
            }

            var topics = passages.Select(passage => Words(passage)).Where(words => words.Length > 0)
                .Select(words => new { label = words[0].Trim('.', ','), subtopics = words.Length > 1 ? new[] { new { label = words[1].Trim('.', ','), subtopics = new[] { new { label = words.Length > 2 ? words[2].Trim('.', ',') : "more" } } } } : [] })
                .ToList();
            return JsonSerializer.Serialize(new { topics });
        }

        if (prompt.StartsWith("Extract the entities and the relations", StringComparison.Ordinal))
        {
            // A passage of "E|name|type|description" and "R|from|relation|to" parts states those; any other, that its
            // first word mentions its last.
            var entities = new List<object>();
            var relations = new List<object>();
            for (var index = 0; index < passages.Count; index++)
            {
                var parts = passages[index].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Any(part => part.StartsWith("E|", StringComparison.Ordinal) || part.StartsWith("R|", StringComparison.Ordinal)))
                {
                    foreach (var fields in parts.Select(part => part.Split('|')))
                    {
                        if (fields is ["E", var name, var type, ..])
                        {
                            entities.Add(new { name, type, description = fields.Length > 3 ? fields[3] : string.Empty, passage = index + 1 });
                        }
                        else if (fields is ["R", var from, var type2, var to])
                        {
                            relations.Add(new { from, to, type = type2, description = string.Empty, passage = index + 1 });
                        }
                    }
                }
                else if (Words(passages[index]) is { Length: > 1 } words)
                {
                    var (first, last) = (words[0].Trim('.', ','), words[^1].Trim('.', ','));
                    entities.Add(new { name = first, type = "concept", description = $"{first} is named.", passage = index + 1 });
                    entities.Add(new { name = last, type = "concept", description = $"{last} is named.", passage = index + 1 });
                    relations.Add(new { from = first, to = last, type = "mentions", description = string.Empty, passage = index + 1 });
                }
            }

            return JsonSerializer.Serialize(new { entities, relations });
        }

        if (prompt.StartsWith("Read the numbered passages below and list the concepts", StringComparison.Ordinal))
        {
            // A passage of "T|topic|claim" parts states those claims of those topics; any other, itself as a claim of its first word.
            var topics = new List<(string Name, string Statement, int Passage)>();
            for (var index = 0; index < passages.Count; index++)
            {
                var parts = passages[index].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('|')).Where(fields => fields is ["T", _, _]).ToList();
                if (parts.Count > 0)
                {
                    topics.AddRange(parts.Select(fields => (fields[1], fields[2], index + 1)));
                }
                else if (Words(passages[index]) is { Length: > 0 } words)
                {
                    topics.Add((words[0].Trim('.', ','), passages[index], index + 1));
                }
            }

            return JsonSerializer.Serialize(new
            {
                topics = topics.GroupBy(topic => topic.Name, StringComparer.Ordinal).Select(group => new { name = group.Key, summary = $"About {group.Key}.", claims = group.Select(topic => new { statement = topic.Statement, passage = topic.Passage }) }),
            });
        }

        if (prompt.StartsWith("A wiki has the pages below", StringComparison.Ordinal))
        {
            var section = prompt[(prompt.IndexOf("New topics:", StringComparison.Ordinal) + "New topics:".Length)..];
            var fresh = section.Split('\n').Where(line => line.StartsWith("- ", StringComparison.Ordinal)).Select(line => line[2..].Trim()).ToList();
            return JsonSerializer.Serialize(new { pages = fresh.Select(topic => new { title = topic, parent = Parent, topics = new[] { topic } }) });
        }

        if (prompt.StartsWith("Write the wiki page", StringComparison.Ordinal))
        {
            var title = prompt.Split('"')[1];
            var claims = prompt[(prompt.IndexOf("Claims:", StringComparison.Ordinal) + "Claims:".Length)..].Split('\n').Where(line => line.StartsWith('[', StringComparison.Ordinal)).ToList();
            var pages = prompt[(prompt.IndexOf("the other pages are: ", StringComparison.Ordinal) + "the other pages are: ".Length)..].Split('.')[0].Split(", ").Where(page => page != "(none)").ToList();
            var cited = string.Join(' ', claims.Select(claim => claim[(claim.IndexOf(']', StringComparison.Ordinal) + 2)..] + " " + claim[..(claim.IndexOf(']', StringComparison.Ordinal) + 1)]));
            var links = pages.Count > 0 ? $" See [[{pages[0]}]] and [[Nowhere Page]]." : string.Empty;
            return $"{title}. {cited}{links}";
        }

        if (prompt.StartsWith("Say in at most", StringComparison.Ordinal) && prompt.Contains("this directory", StringComparison.Ordinal))
        {
            return "Directory of " + string.Join(' ', passages.Select(passage => Words(passage).FirstOrDefault()?.Trim(':') ?? string.Empty).Take(3)) + "\nIt holds " + passages.Count + " entries.";
        }

        if (prompt.StartsWith("Say in at most", StringComparison.Ordinal))
        {
            return "About " + string.Join(' ', passages.SelectMany(Words).Take(5));
        }

        if (prompt.StartsWith("List the dated events", StringComparison.Ordinal))
        {
            // A passage written "date | event" reports that event; any other, an event of its first words on a fixed day.
            var events = passages.Select((passage, index) => passage.Split(" | ", 2) is [var date, var what]
                ? new { date = date.Trim(), @event = what.Trim(), passage = index + 1 }
                : new { date = "1 January 2020", @event = string.Join(' ', Words(passage).Take(4)), passage = index + 1 }).ToList();
            return JsonSerializer.Serialize(new { events });
        }

        if (prompt.StartsWith("Name in at most eight words", StringComparison.Ordinal))
        {
            var first = prompt.Split('\n').FirstOrDefault(line => line.StartsWith("- ", StringComparison.Ordinal));
            return first is null ? "Everything" : "All about " + first[2..];
        }

        return Summary ?? "Summary of " + string.Join(' ', passages.SelectMany(Words).Take(6));
    }
}
