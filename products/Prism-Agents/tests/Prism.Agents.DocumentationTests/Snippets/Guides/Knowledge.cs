using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Knowledge;
using Prism.Agents.PrismRag;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/knowledge-with-prism-rag.md.
internal static class Knowledge
{
    public static void Register(HostApplicationBuilder builder)
    {
        #region register
        builder.Services.AddPrismAgents(builder.Configuration)
            .AddPrismRag(builder.Configuration)
            .AddAgent("policies", agent => agent
                .WithInstructions("You answer questions about the company's policies from the passages you are given, and cite them.")
                .UseModel("anthropic/claude-sonnet-5-5")
                .UsePrismRag(rag => rag.Retrieve(o => o with
                {
                    Datasets = ["policies"],
                    TopN = 6,
                    PassageTokenBudget = 3_000,
                    OnUnavailable = KnowledgeFailure.FailRun,
                })));
        #endregion
    }

    public static void Tools(PrismAgentsBuilder agents)
    {
        #region tools-and-memory
        agents.AddAgent("researcher", agent => agent
            .WithInstructions("You search the policies yourself when you need to, and remember what each user prefers.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .UsePrismRag(rag => rag
                .WithRetrievalTools(o => o with { Datasets = ["policies", "handbook"] })
                .WithMemory("preferences")));
        #endregion
    }

    public static async Task ConnectAsync(ITenantAdministration tenants, ClaimsPrincipal admin, CancellationToken ct)
    {
        #region connect-tenant
        // The tenant's administrator (settings.write) connects the tenant to its Prism-RAG workspace.
        var tenant = new TenantId("acme");
        var current = await tenants.ReadSettingsAsync(admin, tenant, null, ct);
        await tenants.UpdateSettingsAsync(admin, tenant, (current?.Settings ?? new TenantSettings()) with
        {
            PrismRag = new PrismRagSettings
            {
                Endpoint = new Uri("https://rag.acme.example"),
                Workspace = "acme",
                Credential = "acme-prism-rag-key",   // the name of a secret, never the key itself
            },
        }, current?.Version ?? 0, ct);
        #endregion
    }

    public static async Task AskAsync(IAgentRunner runner, string userToken, CancellationToken ct)
    {
        #region ask
        var result = await runner.RunAsync(new RunRequest
        {
            Agent = "policies",
            Input = [new(ChatRole.User, "How long do refunds take?")],
            User = new RunPrincipal(new UserId("ann")),
            // Retrieval runs as Ann, with her own Prism-RAG token: she sees only what Prism-RAG lets her see.
            UserTokens = new Dictionary<string, string> { [PrismRagConnection.Audience] = userToken },
        }, ct);

        Console.WriteLine(result.Output);
        foreach (var citation in result.Citations)
        {
            Console.WriteLine($"[{citation.Number}] {citation.Source.DocumentName}");
        }
        #endregion
    }
}
