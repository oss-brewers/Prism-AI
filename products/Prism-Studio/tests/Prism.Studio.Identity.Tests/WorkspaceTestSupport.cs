using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Messaging;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// Delivers the events the outbox holds to the consumers a host registered, as the outbox dispatcher and the
/// subscription host do, through an event bus in memory: each event once, in order, until no new one appears.
/// </summary>
internal static class EventDelivery
{
    public static async Task<int> DeliverAsync(IServiceProvider services, TimeProvider timeProvider, ISet<Guid> delivered)
    {
        var bus = new InMemoryEventBus();
        var host = new EventSubscriptionHost(bus, services.GetServices<EventSubscription>(), services.GetRequiredService<IServiceScopeFactory>(), timeProvider, NullLogger<EventSubscriptionHost>.Instance);
        await host.StartAsync(TestContext.Current.CancellationToken);
        var count = 0;
        try
        {
            while (true)
            {
                List<OutboxMessage> messages;
                await using (var scope = services.CreateAsyncScope())
                {
                    messages = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Set<OutboxMessage>().AsNoTracking()
                        .Where(message => message.Kind == OutboxMessage.EventKind)
                        .OrderBy(message => message.Sequence)
                        .ToListAsync(TestContext.Current.CancellationToken);
                }

                var fresh = messages.Where(message => delivered.Add(message.Id)).ToList();
                if (fresh.Count == 0)
                {
                    break;
                }

                foreach (var message in fresh)
                {
                    await bus.PublishAsync(
                        new IntegrationEvent { Id = message.Id.ToString(), Type = message.Type, OccurredAt = message.OccurredAt, Payload = message.Payload, Workspace = message.WorkspaceId },
                        TestContext.Current.CancellationToken);
                    count++;
                }

                bus.Undelivered.Should().BeEmpty("every consumer handles the events it is given");
            }
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }

        return count;
    }
}

/// <summary>Users, teams and members for the workspace tests.</summary>
internal static class WorkspaceSetup
{
    /// <summary>Creates a user directly, as registration does, with its event in the outbox.</summary>
    public static async Task<UserId> NewUserAsync(this IdentityHarness harness, string email, string? name = null)
    {
        var id = UserId.New(new IdFactory(harness.Time));
        await harness.WithContextAsync(async context =>
        {
            context.Users.Add(User.Create(id, email, name ?? email.Split('@')[0], harness.Hasher.Hash("a long enough passphrase"), isPlatformAdmin: false, harness.Time.GetUtcNow()).Value);
            return await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        return id;
    }

    /// <summary>A user <c>owner@example.com</c> with a team workspace of their own.</summary>
    public static async Task<(UserId Owner, WorkspaceId Workspace)> TeamAsync(this IdentityHarness harness)
    {
        var owner = await harness.NewUserAsync("owner@example.com");
        var team = await harness.SendAsync(new CreateWorkspaceCommand(owner, "Team"));
        return (owner, team.Value.Id);
    }

    /// <summary>Invites the user's address with a role and accepts the invitation as the user.</summary>
    public static async Task JoinAsync(this IdentityHarness harness, UserId inviter, WorkspaceId workspace, UserId user, string email, string role)
    {
        var invited = await harness.SendAsync(new InviteMemberCommand(inviter, workspace, email, role));
        invited.IsSuccess.Should().BeTrue(invited.IsFailure ? $"{invited.Error.Code}: {invited.Error.Message}" : string.Empty);
        var accepted = await harness.SendAsync(new AcceptInvitationCommand(user, harness.Email.LastToken));
        accepted.IsSuccess.Should().BeTrue(accepted.IsFailure ? $"{accepted.Error.Code}: {accepted.Error.Message}" : string.Empty);
    }
}
