using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.OpenAI.Tests;

/// <summary>
/// One chat and one embedding call against the real OpenAI API (the Live tier: run by hand or on a schedule, never in a
/// merge). They run only when <c>PRISM_RAG_LIVE_OPENAI_API_KEY</c> holds a key.
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveSmokeTests : IDisposable
{
    private const string KeyVariable = "PRISM_RAG_LIVE_OPENAI_API_KEY";

    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private async Task<(OpenAIProviderPlugin Plugin, ProviderInstance Instance)> ConnectAsync()
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(key), $"{KeyVariable} holds no key.");
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "live-openai", key!, Cancellation);
        return (new OpenAIProviderPlugin(new OpenAIConnection(_secrets)), new ProviderInstance { Id = "live", ProviderId = OpenAIProviderPlugin.ProviderId, Credential = credential });
    }

    [Fact]
    public async Task A_chat_call__answers()
    {
        var (plugin, instance) = await ConnectAsync();
        using var client = plugin.CreateChatClient(instance, plugin.Presets.Single(model => model.Name == "gpt-4o-mini"));

        var response = await client.GetResponseAsync("Answer with the single word: ready.", new ChatOptions { MaxOutputTokens = 5 }, Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.Usage!.OutputTokenCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task An_embedding_call__answers_with_the_declared_width()
    {
        var (plugin, instance) = await ConnectAsync();
        var model = plugin.Presets.Single(candidate => candidate.Name == "text-embedding-3-small");
        using var generator = plugin.CreateEmbeddingGenerator(instance, model);

        var embeddings = await generator.GenerateAsync(["Prism-RAG live check."], cancellationToken: Cancellation);

        embeddings.Single().Vector.Length.Should().Be(model.EmbeddingDimensions);
    }
}
