using System.Security.Claims;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-8.3 on the PostgreSQL stores (design 11, section 6; OBS-6): a step is reconstructed by another process from what the stores hold,
/// and equals the request the scripted model recorded, a tool result in its data block and a provider's block included; the reconstruction is
/// audited in the tenant's chain.</summary>
[Trait("Category", "Integration")]
public sealed class StepReconstructionTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Another_process_reconstructs_each_step_as_the_model_received_it()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        RunResult result;
        IReadOnlyList<ScriptedRequest> sent;
        await using (var process = await HostAsync(stores, ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Order 42 shipped on Monday.")))
        {
            result = await process.Runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is order 42?")] }, Ct);
            sent = process.Model("helper").Requests;
        }

        result.Status.Should().Be(RunStatus.Completed);
        await using var other = await HostAsync(stores);
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user:ana")], "test"));
        for (var step = 0; step < 2; step++)
        {
            var rebuilt = (await other.Services.GetRequiredService<IRunReader>().ReconstructStepAsync(caller, result.Run, step, Ct))!;
            rebuilt.Gaps.Should().BeEmpty();
            rebuilt.Instructions.Should().Be(sent[step].Options?.Instructions);
            rebuilt.Messages.Select(Shape).Should().Equal(sent[step].Messages.Select(Shape));
            rebuilt.Tools.Select(t => t.Name).Should().Equal((sent[step].Options?.Tools ?? []).OfType<AIFunctionDeclaration>().Select(t => t.Name));
        }

        var audit = await stores.Audit.ReadAsync(TenantId.Default, AuditRange.All, Ct).ToListAsync(Ct);
        audit.Where(r => r.Action == AuditActions.RunReconstruct).Should().HaveCount(2);
    }

    private static string Shape(ChatMessage message) =>
        message.Role.Value + ": " + string.Join(" | ", message.Contents.Select(c => c switch
        {
            TextContent text => text.Text,
            FunctionCallContent call => $"call {call.CallId} {call.Name}",
            FunctionResultContent result => $"result {result.CallId} {result.Result}",
            _ => c.GetType().Name,
        }));

    private static Task<AgentTestHost> HostAsync(PostgreSqlStores stores, params ScriptedResponse[] script)
    {
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday");
        return AgentTestHost.Create()
            .WithModel("helper", script)
            .WithTool(find)
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                .AddTool(find, Tools.ToolRisk.ReadOnly)
                .AddContextProvider(new Notes(), ContextCadence.Step))
            .WithServices(s =>
            {
                s.AddSingleton(stores.Runs);
                s.AddSingleton(stores.Journal);
                s.AddSingleton(stores.Sessions);
                s.AddSingleton(stores.Tenants);
                s.AddSingleton(stores.Audit);
                s.AddSingleton(stores.Files);
                s.AddSingleton(stores.AgentVersions);
                s.AddSingleton(stores.ContextItems);
                s.AddSingleton<IPermissionAuthorizer>(new GrantAll());
            })
            .BuildAsync(Ct);
    }

    private sealed class GrantAll : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) => ValueTask.FromResult(true);
    }

    private sealed class Notes : AIContextProvider
    {
        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AIContext { Messages = [new ChatMessage(ChatRole.User, "Order 42 is a gift.")] });
    }
}
