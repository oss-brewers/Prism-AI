using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.Memory.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Tests;

/// <summary>Forgetting an end user (C6.4, <c>MemoryForgetUserTests</c>; L07, section 5.3).</summary>
[Trait("Category", "Component")]
public sealed class MemoryForgetUserTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static MemoryItem Item(TenantId tenant, Guid memory, string? endUser, string content, params Guid[] sources) => new()
    {
        Id = IdFactory.System.NewGuid(),
        TenantId = tenant,
        MemoryId = memory,
        Type = MemoryTypes.Semantic,
        Content = content,
        EndUser = endUser,
        SourceMessageIds = sources,
        SizeBytes = content.Length,
        At = DateTimeOffset.UnixEpoch,
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    private static Task<Result<UserForgetReport>> ForgetAsync(MemoryHarness harness, string subject) =>
        harness.InAsync(services => services.GetRequiredService<IMemoryService>().ForgetUserAsync(subject, Cancellation));

    [Fact]
    public async Task A_user_s_messages_items_and_sources__are_gone_from_every_memory__another_user_s_are_not__and_a_second_call_reports_zeros()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var first = await harness.MemoryAsync();
        var second = await harness.MemoryAsync(new MemoryRequest("Second") { Types = MemoryTypes.All });
        var ada = await harness.WriteAsync(first.Id, new MemoryMessageInput("user", "I am Ada.") { EndUser = "ada" }, new MemoryMessageInput("user", "I like engines.") { EndUser = "ada" });
        var bob = await harness.WriteAsync(first.Id, new MemoryMessageInput("user", "I am Bob.") { EndUser = "bob" });
        await harness.WriteAsync(second.Id, new MemoryMessageInput("user", "Ada again.") { EndUser = "ada" });
        Guid bobsItem = default, sharedItem = default;
        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<MemoryDbContext>();
            var adas = Item(harness.Workspace, first.Id, "ada", "Ada likes engines.", ada.Messages[1]);
            var bobs = Item(harness.Workspace, first.Id, "bob", "Bob and Ada met.", ada.Messages[0], bob.Messages[0]);
            var nobody = Item(harness.Workspace, first.Id, null, "Someone liked engines.", ada.Messages[1]);
            context.Items.AddRange(adas, bobs, nobody);
            await context.SaveChangesAsync(Cancellation);
            (bobsItem, sharedItem) = (bobs.Id, nobody.Id);
        });

        var report = (await ForgetAsync(harness, "ada")).Value;
        var again = (await ForgetAsync(harness, "ada")).Value;

        report.Total.Should().Be(new MemoryForgetTotal(3, 1));
        report.Memories.Should().HaveCount(2);
        report.Memories.Single(memory => memory.Id == first.Id).Should().Be(new MemoryForgetCount(first.Id, first.Name, 2, 1));
        (await harness.CountAsync("SELECT count(*) FROM memory_messages WHERE end_user = 'ada'")).Should().Be(0);
        (await harness.CountAsync("SELECT count(*) FROM memory_items WHERE end_user = 'ada'")).Should().Be(0);
        (await harness.CountAsync("SELECT count(*) FROM memory_messages WHERE end_user = 'bob'")).Should().Be(1);
        (await harness.CountAsync($"SELECT cardinality(source_message_ids) FROM memory_items WHERE id = '{bobsItem}'")).Should().Be(1, "Bob's item keeps his own message as its source");
        (await harness.CountAsync($"SELECT count(*) FROM memory_items WHERE id = '{sharedItem}'")).Should().Be(1, "in a shared memory an item left with no source stays");
        again.Total.Should().Be(new MemoryForgetTotal(0, 0));
        again.Memories.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_the_user_themselves__or_a_tenant_administrator__may_forget_a_user()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var authorizer = harness.Provider.GetRequiredService<IKnowledgeAuthorizer>();
        authorizer.DecideAsync(Permission.ManageMembers, Arg.Any<ResourceRef>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(PermissionDecision.DenyForbidden);
        var self = await harness.InAsync(services => Task.FromResult(services.GetRequiredService<IKnowledgeContext>().Principal!.Subject));

        var someoneElse = await ForgetAsync(harness, "ada");
        var themselves = await ForgetAsync(harness, self);
        var blank = await ForgetAsync(harness, " ");

        someoneElse.Error.Kind.Should().Be(ErrorKind.Forbidden);
        themselves.IsSuccess.Should().BeTrue();
        blank.Error.Kind.Should().Be(ErrorKind.Validation);
    }
}
