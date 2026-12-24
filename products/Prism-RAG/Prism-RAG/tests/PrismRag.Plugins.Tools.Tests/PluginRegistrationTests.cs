using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Email;
using PrismRag.Plugins.Tools.Http;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Plugins.Tools.Scholar;
using PrismRag.Plugins.Tools.Web;
using PrismRag.Plugins.WebSearch.Brave;
using PrismRag.Plugins.WebSearch.SearXng;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>What each plugin registers, under its id and ports (WP-6.8).</summary>
[Trait("Category", "Unit")]
public sealed class PluginRegistrationTests
{
    public static TheoryData<string> Plugins => ["tools.web", "tools.retrieval", "tools.scholar", "tools.email", "tools.http", "websearch.searxng", "websearch.brave"];

    [Theory]
    [MemberData(nameof(Plugins))]
    public void Each_plugin__registers_its_tools_nodes_or_search_provider__under_its_id(string id)
    {
        var services = new ServiceCollection();
        var builder = Substitute.For<IPluginBuilder>();
        builder.Services.Returns(services);
        PrismRagPluginBase plugin = id switch
        {
            "tools.web" => new WebToolsPlugin(),
            "tools.retrieval" => new RetrievalToolPlugin(),
            "tools.scholar" => new ScholarToolsPlugin(),
            "tools.email" => new EmailToolPlugin(),
            "tools.http" => new HttpToolsPlugin(),
            "websearch.searxng" => new SearXngPlugin(),
            _ => new BravePlugin(),
        };

        plugin.Register(builder);

        plugin.Manifest.Id.Should().Be(id);
        plugin.Manifest.License.Should().Be("Apache-2.0");
        if (id.StartsWith("websearch.", StringComparison.Ordinal))
        {
            builder.ReceivedCalls().Should().Contain(call => call.GetMethodInfo().Name == nameof(IPluginBuilder.AddWebSearch));
        }
        else
        {
            services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IAgentToolProvider) || descriptor.ServiceType == typeof(IWorkflowNodeFactory));
        }
    }

    [Fact]
    public async Task A_search_provider_that_cannot_be_reached__is_a_transient_port_failure()
    {
        var search = () => new SearXngProvider(KitClients.Factory, new SearXngOptions { Endpoint = new Uri("http://127.0.0.1:1/") }).SearchAsync(new WebSearchRequest("q"), TestContext.Current.CancellationToken);

        await search.Should().ThrowAsync<TransientPortException>();
    }
}
