using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

/// <summary>The simulated model on a port of this machine: its latency, its streamed tokens and what it records.</summary>
[Trait("Category", "Component")]
public sealed class SimulatedModelEndpointTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_streamed_completion__sends_its_first_token_after_the_delay__then_a_token_each_interval()
    {
        await using var model = await SimulatedModelEndpoint.StartAsync(new SimulatedModelOptions { FirstToken = TimeSpan.FromMilliseconds(200), TokenInterval = TimeSpan.FromMilliseconds(10), Tokens = 5 }, TimeProvider.System, Cancellation);
        using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        using var http = services.GetRequiredService<IHttpClientFactory>().CreateClient();
        var marker = SimulatedModelEndpoint.Marker("q-1");
        var started = TimeProvider.System.GetTimestamp();

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(model.BaseAddress, "chat/completions"))
        {
            Content = JsonContent.Create(new { model = SimulatedModelEndpoint.ChatModel, stream = true, messages = new[] { new { role = "user", content = $"What is it? {marker}" } } }),
        };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Cancellation);
        var lines = new List<string>();
        using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Cancellation)))
        {
            while (await reader.ReadLineAsync(Cancellation) is { } line)
            {
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    lines.Add(line[6..]);
                }
            }
        }

        TimeProvider.System.GetElapsedTime(started).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(240));
        lines[^1].Should().Be("[DONE]");
        var text = string.Concat(lines.SkipLast(1).Select(line => JsonDocument.Parse(line).RootElement.GetProperty("choices")).Where(choices => choices.GetArrayLength() > 0).Select(choices => choices[0].GetProperty("delta").TryGetProperty("content", out var content) ? content.GetString() : string.Empty));
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(5);
        var call = model.Calls.Should().ContainKey("q-1").WhoseValue;
        call.TokensEmitted.Should().HaveCount(5);
        call.TokensEmitted[0].Should().BeGreaterThan(call.Received);
    }

    [Fact]
    public async Task Embeddings__have_the_width_asked_for()
    {
        await using var model = await SimulatedModelEndpoint.StartAsync(new SimulatedModelOptions { Dimensions = 1_024 }, TimeProvider.System, Cancellation);
        using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        using var http = services.GetRequiredService<IHttpClientFactory>().CreateClient();

        using var response = await http.PostAsJsonAsync(new Uri(model.BaseAddress, "embeddings"), new { model = SimulatedModelEndpoint.EmbeddingModel, input = new[] { "one", "two" } }, Cancellation);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);

        body.GetProperty("data").GetArrayLength().Should().Be(2);
        body.GetProperty("data")[0].GetProperty("embedding").GetArrayLength().Should().Be(1_024);
        model.EmbeddedTexts.Should().Be(2);
    }
}
