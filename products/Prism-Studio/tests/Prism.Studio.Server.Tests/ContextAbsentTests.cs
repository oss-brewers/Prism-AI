using System.Net;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.1, STU-PLT-4: with the context plane off, every route of the context plane's package, and a context layer's trials (T10.3), answers <c>studio.context.not_installed</c>, the
/// capabilities name no context and no binding, and nothing of Prism-RAG or of the context packages is loaded.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextAbsentTests(PostgreSqlFixture postgres)
{
    [Theory]
    [InlineData("GET", "context-bindings")]
    [InlineData("POST", "context-bindings")]
    [InlineData("POST", "context-bindings/main:check")]
    [InlineData("PATCH", "context-bindings/main")]
    [InlineData("DELETE", "context-bindings/main")]
    [InlineData("GET", "context/main/rag/v1/datasets")]
    [InlineData("POST", "context/main/rag/v1/datasets")]
    [InlineData("GET", "context/main/rag/v1/admin/status")]
    [InlineData("DELETE", "context/main/rag/v1/memories/users/user:ana")]
    [InlineData("POST", "solutions/support/designs/kb/draft:try-retrieval")]
    [InlineData("POST", "solutions/support/designs/kb:activate")]
    public async Task Every_route_answers_not_installed(string method, string path)
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (response, body) = await rig.SendAsync(new HttpMethod(method), path, ServerRig.Admin, method == "GET" ? null : new { id = "main", name = "Main", mode = "inprocess" });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, body.ToString());
        body.GetProperty("code").GetString().Should().Be(StudioErrors.ContextNotInstalled);
        body.GetProperty("retryable").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_sample_of_a_context_layer_answers_not_installed()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        using var request = rig.Request(HttpMethod.Post, "solutions/support/designs/kb/draft:sample", ServerRig.Admin);
        request.Content = new MultipartFormDataContent { { new ByteArrayContent("x"u8.ToArray()), "file", "a.pdf" } };

        var response = await rig.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(StudioErrors.ContextNotInstalled);
    }

    [Fact]
    public async Task The_capabilities_name_no_context_and_nothing_of_prism_rag_is_loaded()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (_, capabilities) = await rig.SendAsync(HttpMethod.Get, "catalog/capabilities");
        capabilities.GetProperty("context").GetBoolean().Should().BeFalse();
        capabilities.GetProperty("bindings").GetArrayLength().Should().Be(0);
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name!)
            .Where(n => n is "Prism.Studio.Planes.Context" or "Prism.Studio.Nodes.Context" || n.StartsWith("PrismRag", StringComparison.Ordinal) || n.StartsWith("PrismAI.RAG", StringComparison.Ordinal))
            .Should().BeEmpty();
    }
}
