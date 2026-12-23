using Microsoft.Extensions.AI;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Providers;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4, MDL-3: an agent runs on a provider that a third party registered with Prism Gateway, with no change in Prism-Agents. The
/// provider is the gateway's <see cref="IChatModelProvider"/>, added on the gateway's builder; Prism-Agents names a model of its connection
/// and nothing else.</summary>
[Trait("Category", "Samples")]
public sealed class ThirdPartyProviderSampleTests
{
    [Fact]
    public async Task An_agent_runs_on_a_provider_a_third_party_registered_with_the_gateway()
    {
        await using var host = await AgentTestHost.Create()
            .WithModelGateway(g => g.WithGateway(gateway => gateway
                .AddModelProvider(new ParrotModelProvider())
                .AddDefaultConnection(new DefaultConnectionRegistration("parrot", "parrot", null))))
            .WithAgent("support", a => a.WithInstructions("Repeat what you are told.").UseModel("parrot/parrot-1"))
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();

        var response = await Chain(host, context, journal).Client.GetResponseAsync([Ask("Hello, parrot.")], cancellationToken: Ct);

        response.Text.Should().Be("Hello, parrot.");
        var report = journal.Recorded.Single().Report;
        (report.Model, report.FromGateway, report.Usage.InputTokens, report.Usage.OutputTokens).Should().Be(("parrot/parrot-1", true, 3L, 3L));
    }

    /// <summary>A third party's provider: it repeats the last message, and reports its tokens as words.</summary>
    private sealed class ParrotModelProvider : IChatModelProvider
    {
        public string Id => "parrot";

        public IReadOnlySet<ModelKind> Kinds { get; } = new HashSet<ModelKind> { ModelKind.Chat };

        public ConnectionSchema Schema { get; } = new([], CredentialRequired: false, new Uri("https://parrot.invalid/"));

        public IReadOnlyList<ModelDescriptor> DescribeKnownModels(string connection) =>
            [new(new ModelRef(connection, "parrot-1"), ModelKind.Chat, ModelCapabilities.Streaming, 8_192, 1_024, null, null)];

        public ValueTask<ModelDescriptor?> DescribeAsync(ConnectionContext connection, string model, CancellationToken ct) => ValueTask.FromResult<ModelDescriptor?>(null);

        public ValueTask<IReadOnlyList<string>> ListModelsAsync(ConnectionContext connection, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<string>>(["parrot-1"]);

        public ValueTask<ConnectionCheck> CheckAsync(ConnectionContext connection, CancellationToken ct) =>
            ValueTask.FromResult(new ConnectionCheck { Connection = connection.Name, Reachable = true, Authenticated = true, Duration = TimeSpan.Zero });

        public IChatClient CreateChatClient(ConnectionContext connection, ModelDescriptor model) => new Parrot(model);

        private sealed class Parrot(ModelDescriptor model) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            {
                var text = messages.Last().Text;
                var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
                {
                    ModelId = model.Reference.Model,
                    FinishReason = ChatFinishReason.Stop,
                    Usage = new UsageDetails { InputTokenCount = words + 1, OutputTokenCount = words + 1 },
                });
            }

            public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
                {
                    yield return update;
                }
            }

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }
}
