using PrismRag.Abstractions.Models;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Security;
using PrismRag.Conversations.Domain;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Conversations.Completions;

/// <summary>
/// The web search of a message (FR-CHAT-012, FR-RET-041; design document 06, section 12): the assistant's provider is
/// asked the question with the assistant's key, and each result becomes a passage of kind <c>web</c>, its title and the
/// page's text or extract, with its address, which the knowledge numbers after the corpus's passages.
/// </summary>
internal static class WebKnowledge
{
    public static Func<string, CancellationToken, Task<IReadOnlyList<RankedChunk>>> For(IServiceProvider services, AssistantWebSearch search)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(search);
        return async (question, cancellationToken) =>
        {
            var provider = services.GetServices<IWebSearchProvider>().FirstOrDefault(candidate => candidate.Descriptor.Id == search.Provider)
                ?? throw new PermanentPortException($"The web search provider {search.Provider} is not enabled.");
            var key = search.Credential is { } credential
                ? await services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(credential), cancellationToken).ConfigureAwait(false)
                : null;
            var results = await provider.SearchAsync(new WebSearchRequest(question) { MaximumResults = search.MaxResults, ApiKey = key }, cancellationToken).ConfigureAwait(false);
            return [.. results.Take(search.MaxResults).Select(Chunk)];
        };
    }

    /// <summary>A web result as a passage of kind <c>web</c>.</summary>
    public static RankedChunk Chunk(WebResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = $"{result.Title}\n{(string.IsNullOrWhiteSpace(result.Content) ? result.Snippet : result.Content)}".Trim();
        return new RankedChunk(result.Url.ToString(), "web", text, null, default, result.Title, default, [], null, null, [], null, result.Url, result.Score ?? 0, 0, 0, 0);
    }
}

/// <summary>
/// Follow-up questions after an answer (FR-CHAT-017): the assistant's chat model is asked, with structured output, for
/// three questions the user might ask next. A model that fails or answers otherwise suggests none, and the section is left out.
/// </summary>
internal static class RelatedQuestions
{
    /// <summary>The feature the suggestions are metered under.</summary>
    public const string Feature = "chat.related";

    /// <summary>How many questions are suggested.</summary>
    public const int Count = 3;

    private static readonly System.Text.CompositeFormat _prompt = System.Text.CompositeFormat.Parse("""
        A user asked a question and was given the answer below. Suggest {0} short follow-up questions the user might ask next, in the language of the question, each answerable from the same knowledge and none repeating the question.
        Answer with only a JSON object: {{"questions": ["...", "...", "..."]}}.

        Question:
        {1}

        Answer:
        {2}
        """);

    public static async Task<IReadOnlyList<string>> SuggestAsync(IPlatformModelResolver models, Assistant assistant, string question, string answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(assistant);
        try
        {
            using var chat = await models.GetChatClientAsync(ModelRef.Parse(assistant.ChatModel), new ModelUse(Feature, assistant.Id.ToString()) { Lane = ModelLane.Interactive }, cancellationToken).ConfigureAwait(false);
            var response = await chat.GetResponseAsync(
                [new ChatMessage(ChatRole.User, string.Format(CultureInfo.InvariantCulture, _prompt, Count, question, answer))],
                new ChatOptions { ResponseFormat = ChatResponseFormat.Json, Temperature = 0.3f },
                cancellationToken).ConfigureAwait(false);
            return Parse(response.Text);
        }
        catch (Exception failure) when (failure is ModelResolutionException or PortException or HttpRequestException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The questions in a model's answer: at most three, distinct and not empty; none when it gives no JSON object of them.</summary>
    public static IReadOnlyList<string> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.IndexOf('{', StringComparison.Ordinal) is var start && start < 0 || text.LastIndexOf('}', StringComparison.Ordinal) is var end && end <= start)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array
                ? [.. questions.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim()).Where(item => item.Length is > 0 and <= 500).Distinct(StringComparer.OrdinalIgnoreCase).Take(Count)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
