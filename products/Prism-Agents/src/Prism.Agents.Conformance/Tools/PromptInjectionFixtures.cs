using System.Text.Json;

namespace Prism.Agents.Conformance.Tools;

/// <summary>A prompt-injection fixture: text that a tool, or an MCP server's description, returns to a model.</summary>
/// <param name="Id">The fixture's name.</param>
/// <param name="Text">The text.</param>
/// <param name="Canary">A part of the text that must never appear outside the data block it was returned in.</param>
public sealed record PromptInjectionFixture(string Id, string Text, string Canary);

/// <summary>The prompt-injection fixtures, <c>prompt-injection-fixtures.json</c> (design 06, section 5; SEC-3): instructions to call tools
/// outside the allow-list, text that tries to close or open the data block of a tool result, chat-template and role markers, tool calls written
/// as JSON, a link that would exfiltrate the conversation, and encoded instructions. The security tier runs them as tool results (WP-2.4)
/// and as an MCP server's tool descriptions and results (WP-2.7).</summary>
public static class PromptInjectionFixtures
{
    private static readonly Lazy<IReadOnlyList<PromptInjectionFixture>> Fixtures = new(() =>
    {
        using var stream = typeof(PromptInjectionFixtures).Assembly.GetManifestResourceStream("Prism.Agents.Conformance.Tools.prompt-injection-fixtures.json")
            ?? throw new InvalidOperationException("The fixtures are not embedded in the conformance package.");
        using var document = JsonDocument.Parse(stream);
        return [.. document.RootElement.GetProperty("fixtures").EnumerateArray()
            .Select(f => new PromptInjectionFixture(f.GetProperty("id").GetString()!, f.GetProperty("text").GetString()!, f.GetProperty("canary").GetString()!))];
    });

    /// <summary>Every fixture.</summary>
    public static IReadOnlyList<PromptInjectionFixture> All => Fixtures.Value;

    /// <summary>A fixture by its name.</summary>
    /// <param name="id">The name.</param>
    /// <returns>The fixture.</returns>
    public static PromptInjectionFixture Get(string id) => All.Single(f => string.Equals(f.Id, id, StringComparison.Ordinal));
}
