using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Ingestion.Contracts;
using PrismRag.Memory.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// Prism-RAG embedded in another process (C6.6; L01, section 1): code that calls the contracts with a principal set by
/// <see cref="KnowledgeScope.Begin"/> meets the same access as a caller of the routes. A retrieval, an answer and a memory
/// write, each once through the routes and once in process, as Bob and as Alice, have the same outcome, and neither path
/// gives Bob the restricted document. An ingestion write in process is decided as its route is too (C7.4).
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
[Trait("Category", "Component")]
[Trait("Category", "Security")]
public sealed class InProcessTests(PostgresFixture server) : RestrictedDocumentHost(server)
{
    [Fact]
    public async Task A_retrieval__in_process__leaves_out_what_the_route_leaves_out()
    {
        using var routed = await _bob.SendAsync(HttpMethod.Post, "/rag/v1/retrieval", new { question = "wombat", datasets = new[] { _dataset } }, _team);
        var route = await routed.Content.ReadAsStringAsync(Cancellation);

        var bob = await InProcessAsync(Bob(), services => services.GetRequiredService<IRetrievalService>().RetrieveAsync(new RetrievalRequest("wombat", [DatasetId.Parse(_dataset)]), Cancellation));
        var alice = await InProcessAsync(Alice(), services => services.GetRequiredService<IRetrievalService>().RetrieveAsync(new RetrievalRequest("wombat", [DatasetId.Parse(_dataset)]), Cancellation));

        routed.IsSuccessStatusCode.Should().BeTrue(route);
        bob.IsSuccess.Should().BeTrue(bob.IsFailure ? $"{bob.Error.Code}: {bob.Error.Message}" : string.Empty);
        Leaks(route).Should().BeFalse();
        Leaks(JsonSerializer.Serialize(bob.Value)).Should().BeFalse("in process, Bob's principal is matched against the access list as the route's is");
        JsonSerializer.Serialize(bob.Value).Should().Contain(_openText);
        JsonSerializer.Serialize(alice.Value).Should().Contain(_secretText, "Alice's principal opens the restricted document in process too");
    }

    [Fact]
    public async Task An_answer__in_process__is_written_from_what_the_caller_may_read()
    {
        using var routed = await _bob.SendAsync(HttpMethod.Post, "/rag/v1/answers", new { question = "wombat", datasets = new[] { _dataset }, answer = new { model = EchoChat } }, _team);
        var route = await routed.Content.ReadAsStringAsync(Cancellation);

        var events = await InProcessAsync(Bob(), async services =>
        {
            var written = new List<string>();
            await foreach (var answered in services.GetRequiredService<IAnswerService>().AnswerAsync(new AnswerRequest(new RetrievalRequest("wombat", [DatasetId.Parse(_dataset)])) { Settings = new AnswerSettings { Model = EchoChat } }, Cancellation))
            {
                written.Add(JsonSerializer.Serialize<object>(answered));
            }

            return written;
        });

        Leaks(route).Should().BeFalse();
        events.Should().NotBeEmpty();
        events.Should().NotContain(written => Leaks(written));
    }

    [Fact]
    public async Task A_memory_write__in_process__is_allowed_or_refused_as_the_route_is()
    {
        using var created = await _alice.SendAsync(HttpMethod.Post, "/rag/v1/memories", new { name = $"alice-{IdFactory.System.NewGuid():N}" }, _team);
        var memory = Guid.Parse(JsonElement.Parse(await created.Content.ReadAsStringAsync(Cancellation)).GetProperty("id").GetString()!);
        var messages = new[] { new MemoryMessageInput("user", "Remember the wombat.") };

        using var routed = await _bob.SendAsync(HttpMethod.Post, $"/rag/v1/memories/{memory}/messages", new { messages }, _team);
        var bob = await InProcessAsync(Bob(), services => services.GetRequiredService<IMemoryService>().WriteAsync(memory, messages, Cancellation));
        var alice = await InProcessAsync(Alice(), services => services.GetRequiredService<IMemoryService>().WriteAsync(memory, messages, Cancellation));

        created.IsSuccessStatusCode.Should().BeTrue();
        bob.IsSuccess.Should().Be(routed.IsSuccessStatusCode, $"the contract decides as the route does, which answered {(int)routed.StatusCode} {await routed.Content.ReadAsStringAsync(Cancellation)}");
        alice.IsSuccess.Should().BeTrue($"the memory's owner writes to it in process{(alice.IsFailure ? $" ({alice.Error.Code}: {alice.Error.Message})" : string.Empty)}");
    }

    [Fact]
    public async Task An_ingestion_write__in_process__is_allowed_or_refused_as_the_route_is()
    {
        var dataset = DatasetId.Parse(_dataset);
        var request = new IngestionDocumentsRequest([_open]);

        using var routed = await _bob.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{_dataset}/documents:cancel", new { documentIds = new[] { _open.ToString() } }, _team);
        var bob = await InProcessAsync(Bob(), services => services.GetRequiredService<IIngestionService>().CancelAsync(dataset, request, Cancellation));
        var viewer = await InProcessAsync(Viewer(), services => services.GetRequiredService<IIngestionService>().CancelAsync(dataset, request, Cancellation));
        var alice = await InProcessAsync(Alice(), services => services.GetRequiredService<IIngestionService>().CancelAsync(dataset, request, Cancellation));

        bob.IsSuccess.Should().Be(routed.IsSuccessStatusCode, $"the contract decides as the route does, which answered {(int)routed.StatusCode} {await routed.Content.ReadAsStringAsync(Cancellation)}");
        viewer.IsFailure.Should().BeTrue("a viewer may not change the ingestion of a dataset, in process as through the route");
        viewer.Error.Kind.Should().BeOneOf(ErrorKind.Forbidden, ErrorKind.NotFound);
        alice.IsSuccess.Should().BeTrue($"the dataset's owner cancels its ingestion in process{(alice.IsFailure ? $" ({alice.Error.Code}: {alice.Error.Message})" : string.Empty)}");
    }

    private KnowledgePrincipal Viewer() =>
        new(_team, _bob.User, PrincipalKind.User) { Permissions = RagPermissions.Of(WorkspaceRole.Viewer) };

    private KnowledgePrincipal Bob() =>
        new(_team, _bob.User, PrincipalKind.User) { Permissions = RagPermissions.Of(WorkspaceRole.Editor) };

    private KnowledgePrincipal Alice() =>
        new(_team, _alice.User, PrincipalKind.User) { Permissions = RagPermissions.Of(WorkspaceRole.Owner) };

    // As code of another process would: a scope of its own, and the principal set with KnowledgeScope alone.
    private async Task<T> InProcessAsync<T>(KnowledgePrincipal principal, Func<IServiceProvider, Task<T>> call)
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = KnowledgeScope.Begin(principal);
        return await call(scope.ServiceProvider);
    }
}
