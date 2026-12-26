using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.OpenAICompatible.Tests;

/// <summary>
/// One chat and one embedding call against a real compatible endpoint (the Live tier: run by hand or on a schedule,
/// never in a merge). They run only when <c>PRISM_RAG_LIVE_COMPATIBLE_BASE_URL</c> names the endpoint, with the models in
/// <c>PRISM_RAG_LIVE_COMPATIBLE_CHAT_MODEL</c> and <c>PRISM_RAG_LIVE_COMPATIBLE_EMBEDDING_MODEL</c>, and the key, if the
/// endpoint wants one, in <c>PRISM_RAG_LIVE_COMPATIBLE_API_KEY</c>.
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveSmokeTests : IDisposable
{
    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private async Task<(OpenAICompatibleProviderPlugin Plugin, ProviderInstance Instance, string Model)> ConnectAsync(string modelVariable)
    {
        var baseUrl = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_COMPATIBLE_BASE_URL");
        var model = Environment.GetEnvironmentVariable(modelVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model), $"PRISM_RAG_LIVE_COMPATIBLE_BASE_URL and {modelVariable} name no endpoint and model.");
        var key = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_COMPATIBLE_API_KEY");
        SecretRef? credential = string.IsNullOrWhiteSpace(key) ? null : await _secrets.StoreAsync(SecretScope.Platform, "live-compatible", key, Cancellation);
        var instance = new ProviderInstance { Id = "live", ProviderId = OpenAICompatibleProviderPlugin.ProviderId, Endpoint = new Uri(baseUrl!), Credential = credential };
        return (new OpenAICompatibleProviderPlugin(new OpenAIConnection(_secrets)), instance, model!);
    }

    [Fact]
    public async Task A_chat_call__answers()
    {
        var (plugin, instance, model) = await ConnectAsync("PRISM_RAG_LIVE_COMPATIBLE_CHAT_MODEL");
        using var client = plugin.CreateChatClient(instance, new ModelDescriptor(model, ModelCapabilities.Chat));

        var response = await client.GetResponseAsync("Answer with the single word: ready.", new ChatOptions { MaxOutputTokens = 16 }, Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task An_embedding_call__answers()
    {
        var (plugin, instance, model) = await ConnectAsync("PRISM_RAG_LIVE_COMPATIBLE_EMBEDDING_MODEL");
        using var generator = plugin.CreateEmbeddingGenerator(instance, new ModelDescriptor(model, ModelCapabilities.Embedding));

        var embeddings = await generator.GenerateAsync(["Prism-RAG live check."], cancellationToken: Cancellation);

        embeddings.Single().Vector.Length.Should().BeGreaterThan(0);
    }
}
