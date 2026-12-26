using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The identity module's infrastructure on PostgreSQL: the user store the framework's passkey handler reads, which only
/// reads the module's users and refuses to write them; the eviction of the membership cache on a synchronous save and
/// its forgetting on a failed one; the relying party's origin check; and the external sign-in handler's refusals of a
/// closed registration and of accounts that cannot sign in (FR-ID-003, FR-ID-005).
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class IdentityInfrastructureTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Password = "a long enough passphrase";

    private IdentityHarness _harness = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _harness = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task Users_created_or_erased_together__each_keep_preferences_of_their_own()
    {
        var now = _harness.Time.GetUtcNow();
        var (first, second) = (UserId.New(), UserId.New());

        await WithContextAsync(async context =>
        {
            context.Users.Add(User.CreateExternal(first, "first.together@example.com", "First", now).Value);
            context.Users.Add(User.CreateExternal(second, "second.together@example.com", "Second", now).Value);
            return await context.SaveChangesAsync(Cancellation);
        });
        await WithContextAsync(async context =>
        {
            foreach (var user in await context.Users.Where(user => user.Id == first || user.Id == second).ToListAsync(Cancellation))
            {
                user.ChangeProfile(null, "fr-FR", null, null).IsSuccess.Should().BeTrue();
                user.Erase(now);
            }

            return await context.SaveChangesAsync(Cancellation);
        });

        var preferences = await WithContextAsync(context => context.Users.AsNoTracking().Where(user => user.Id == first || user.Id == second).Select(user => user.Preferences).ToListAsync(Cancellation));
        preferences.Should().HaveCount(2).And.AllBeEquivalentTo(new { Locale = "en-GB", TimeZone = "UTC", Theme = "system" });
    }

    [Fact]
    public async Task Passkey_store__finds_active_users_by_id_and_address__and_names_them_by_their_address()
    {
        var ada = await RegisterAsync("ada@example.com");
        var disabled = await RegisterAsync("disabled@example.com");
        await DisableAsync(disabled);

        var found = await StoreAsync(async (store, _) =>
        {
            var byId = await store.FindByIdAsync(ada.ToString(), Cancellation);
            return new
            {
                ById = byId,
                ByBadId = await store.FindByIdAsync("not-an-id", Cancellation),
                ByDisabledId = await store.FindByIdAsync(disabled.ToString(), Cancellation),
                ByName = await store.FindByNameAsync("ADA@EXAMPLE.COM", Cancellation),
                ByBadName = await store.FindByNameAsync("not an address", Cancellation),
                Id = await store.GetUserIdAsync(byId!, Cancellation),
                Name = await store.GetUserNameAsync(byId!, Cancellation),
                Normalised = await store.GetNormalizedUserNameAsync(byId!, Cancellation),
            };
        });

        found.ById!.Id.Should().Be(ada);
        found.ByBadId.Should().BeNull();
        found.ByDisabledId.Should().BeNull("a disabled account registers and uses no passkey");
        found.ByName!.Id.Should().Be(ada);
        found.ByBadName.Should().BeNull();
        found.Id.Should().Be(ada.ToString());
        found.Name.Should().Be("ada@example.com");
        found.Normalised.Should().Be("ada@example.com");
    }

    [Fact]
    public async Task Passkey_store__refuses_to_create_rename_or_delete_users__and_accepts_the_updates_it_need_not_make()
    {
        var ada = await RegisterAsync("ada@example.com");

        await StoreAsync<bool>(async (store, context) =>
        {
            var user = await context.Users.SingleAsync(candidate => candidate.Id == ada, Cancellation);
            await FluentActions.Awaiting(() => store.CreateAsync(user, Cancellation)).Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => store.DeleteAsync(user, Cancellation)).Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => store.SetUserNameAsync(user, "renamed@example.com", Cancellation)).Should().ThrowAsync<NotSupportedException>();
            await store.SetNormalizedUserNameAsync(user, "ignored", Cancellation);
            (await store.UpdateAsync(user, Cancellation)).Should().Be(IdentityResult.Success);
            store.Dispose();
            user.Email.Should().Be("ada@example.com");
            return true;
        });
    }

    [Fact]
    public async Task Passkey_store__adds_a_passkey__records_its_use__finds_it_and_its_owner__and_removes_it()
    {
        var ada = await RegisterAsync("ada@example.com");
        byte[] credential = [1, 2, 3, 4];

        await StoreAsync<bool>(async (store, context) =>
        {
            var user = await context.Users.SingleAsync(candidate => candidate.Id == ada, Cancellation);
            await store.AddOrUpdatePasskeyAsync(user, Info(credential, signCount: 1, name: null), Cancellation);
            await context.SaveChangesAsync(Cancellation);
            return true;
        });
        await StoreAsync<bool>(async (store, context) =>
        {
            var user = await context.Users.SingleAsync(candidate => candidate.Id == ada, Cancellation);
            await store.AddOrUpdatePasskeyAsync(user, Info(credential, signCount: 7, name: "Laptop"), Cancellation);
            await context.SaveChangesAsync(Cancellation);
            return true;
        });

        var read = await StoreAsync(async (store, context) =>
        {
            var user = await context.Users.SingleAsync(candidate => candidate.Id == ada, Cancellation);
            return new
            {
                All = await store.GetPasskeysAsync(user, Cancellation),
                Owner = await store.FindByPasskeyIdAsync(credential, Cancellation),
                NoOwner = await store.FindByPasskeyIdAsync([9, 9], Cancellation),
                Passkey = await store.FindPasskeyAsync(user, credential, Cancellation),
                Missing = await store.FindPasskeyAsync(user, [9, 9], Cancellation),
            };
        });
        await StoreAsync<bool>(async (store, context) =>
        {
            await store.RemovePasskeyAsync(await context.Users.SingleAsync(candidate => candidate.Id == ada, Cancellation), credential, Cancellation);
            return true;
        });

        read.All.Should().ContainSingle().Which.Name.Should().Be("Passkey", "a passkey without a name gets the default one, and an update does not rename it");
        read.All[0].SignCount.Should().Be(7, "the second answer of the same credential records its use");
        read.Owner!.Id.Should().Be(ada);
        read.NoOwner.Should().BeNull();
        read.Passkey!.CredentialId.Should().Equal(credential);
        read.Missing.Should().BeNull();
        (await _harness.CountAsync("SELECT count(*) FROM user_passkeys")).Should().Be(0);
    }

    [Fact]
    public async Task Origin_check__with_a_public_address__accepts_only_its_origin__and_never_a_cross_origin_call()
    {
        await using var harness = await IdentityHarness.ForDatabaseAsync(_harness.Database, ("Prism:Rag:Identity:PublicBaseUrl", "https://rag.example.test"));
        var options = harness.Services.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value;
        var http = new DefaultHttpContext();

        var same = await options.ValidateOrigin!(Origin(http, "https://rag.example.test", crossOrigin: false));
        var other = await options.ValidateOrigin(Origin(http, "https://evil.example.test", crossOrigin: false));
        var cross = await options.ValidateOrigin(Origin(http, "https://rag.example.test", crossOrigin: true));
        var garbage = await options.ValidateOrigin(Origin(http, "not a url", crossOrigin: false));

        options.ServerDomain.Should().Be("rag.example.test");
        same.Should().BeTrue();
        other.Should().BeFalse();
        cross.Should().BeFalse();
        garbage.Should().BeFalse();
    }

    [Fact]
    public async Task Origin_check__without_a_public_address__needs_the_request_s_own_origin_and_host()
    {
        var options = _harness.Services.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value;
        var http = new DefaultHttpContext();
        http.Request.Host = new HostString("localhost");
        http.Request.Headers.Origin = "https://localhost";
        var silent = new DefaultHttpContext();
        silent.Request.Host = new HostString("localhost");

        var own = await options.ValidateOrigin!(Origin(http, "https://localhost", crossOrigin: false));
        var foreign = await options.ValidateOrigin(Origin(http, "https://evil.example.test", crossOrigin: false));
        var noHeader = await options.ValidateOrigin(Origin(silent, "https://localhost", crossOrigin: false));

        own.Should().BeTrue();
        foreign.Should().BeFalse();
        noHeader.Should().BeFalse("the browser's own Origin header must say the same");
    }

    [Fact]
    public async Task Membership_cache__a_synchronous_save_of_a_membership__evicts_its_user()
    {
        var owner = await RegisterAsync("owner@example.com");
        var member = await RegisterAsync("member@example.com");
        var lookup = _harness.Services.GetRequiredService<MembershipLookup>();
        var workspace = WorkspaceId.New();
        await WithContextAsync(context =>
        {
            context.Workspaces.Add(Workspace.Create(workspace, "Team", owner, isPersonal: false, IdFactory.System.NewGuid(), _harness.Time.GetUtcNow()).Value);
            return context.SaveChangesAsync(Cancellation);
        });
        (await lookup.MfaOfAsync(member, workspace, Cancellation)).Should().Be((false, false));
        var readsBefore = await ReadsAfterAsync(lookup, member, workspace);

        await WithContextAsync(async context =>
        {
            var team = await context.Workspaces.Include(candidate => candidate.Members).SingleAsync(candidate => candidate.Id == workspace, Cancellation);
            team.Add(IdFactory.System.NewGuid(), member, WorkspaceRole.Editor, _harness.Time.GetUtcNow()).IsSuccess.Should().BeTrue();
#pragma warning disable CA1849 // The synchronous save is the path under test.
            return context.SaveChanges();
#pragma warning restore CA1849
        });
        var readsAfter = await ReadsAfterAsync(lookup, member, workspace);

        readsBefore.Should().Be(0, "what was read is cached");
        readsAfter.Should().Be(1, "the synchronous save evicted the member, so the lookup reads again");
    }

    [Fact]
    public async Task Membership_cache__a_failed_save__forgets_the_users_it_collected__and_the_next_save_succeeds()
    {
        var owner = await RegisterAsync("owner@example.com");
        await RegisterAsync("taken@example.com");

        var failing = () => WithContextAsync(context =>
        {
            context.Workspaces.Add(Workspace.Create(WorkspaceId.New(), "Team", owner, isPersonal: false, IdFactory.System.NewGuid(), _harness.Time.GetUtcNow()).Value);
            context.Users.Add(User.CreateExternal(UserId.New(), "taken@example.com", "Duplicate", _harness.Time.GetUtcNow()).Value);
#pragma warning disable CA1849 // The synchronous save is the path under test.
            return Task.FromResult(context.SaveChanges());
#pragma warning restore CA1849
        });
        var failingAsync = () => WithContextAsync(context =>
        {
            context.Users.Add(User.CreateExternal(UserId.New(), "taken@example.com", "Duplicate", _harness.Time.GetUtcNow()).Value);
            return context.SaveChangesAsync(Cancellation);
        });

        await failing.Should().ThrowAsync<DbUpdateException>();
        await failingAsync.Should().ThrowAsync<DbUpdateException>();
        (await _harness.CountAsync("SELECT count(*) FROM workspaces WHERE name = 'Team'")).Should().Be(0);
    }

    [Fact]
    public async Task External_sign_in__a_new_verified_address__is_refused_when_the_provider_may_not_register()
    {
        var signedIn = await _harness.SendAsync(new ExternalSignInCommand(new ExternalIdentity("corp", "subject-new", "new@example.com", true, "New"), AllowRegistration: false));

        signedIn.Error.Code.Should().Be(IdentityErrorCodes.RegistrationClosed);
        (await _harness.CountAsync("SELECT count(*) FROM users WHERE email = 'new@example.com'")).Should().Be(0);
    }

    [Fact]
    public async Task External_sign_in__an_address_of_a_disabled_account__is_neither_linked_nor_signed_in()
    {
        var disabled = await RegisterAsync("disabled@example.com");
        await DisableAsync(disabled);

        var signedIn = await _harness.SendAsync(new ExternalSignInCommand(new ExternalIdentity("corp", "subject-d", "disabled@example.com", true, "D"), AllowRegistration: true));

        signedIn.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        (await _harness.CountAsync("SELECT count(*) FROM user_logins")).Should().Be(0);
    }

    [Fact]
    public async Task External_sign_in__a_linked_account_that_was_disabled_since__cannot_sign_in()
    {
        var first = await _harness.SendAsync(new ExternalSignInCommand(new ExternalIdentity("corp", "subject-l", "linked@example.com", true, "Linked"), AllowRegistration: true));
        await DisableAsync(first.Value.Id);

        var again = await _harness.SendAsync(new ExternalSignInCommand(new ExternalIdentity("corp", "subject-l", null, false, null), AllowRegistration: true));

        first.IsSuccess.Should().BeTrue();
        first.Value.SecondFactors.Should().BeEmpty();
        again.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    private static PasskeyOriginValidationContext Origin(HttpContext http, string origin, bool crossOrigin) =>
        new() { HttpContext = http, Origin = origin, CrossOrigin = crossOrigin };

    private static UserPasskeyInfo Info(byte[] credential, uint signCount, string? name) =>
        new(credential, [5, 6, 7], DateTimeOffset.UnixEpoch, signCount, ["internal"], isUserVerified: true, isBackupEligible: true, isBackedUp: false, [8], [9])
        {
            Name = name,
        };

    private static async Task<long> ReadsAfterAsync(MembershipLookup lookup, UserId user, WorkspaceId workspace)
    {
        var before = lookup.Reads;
        await lookup.MfaOfAsync(user, workspace, Cancellation);
        return lookup.Reads - before;
    }

    private async Task<UserId> RegisterAsync(string email)
    {
        var registered = await _harness.SendAsync(new RegisterUserCommand(email, Password, email.Split('@')[0]));
        return registered.Value.Created!.Value;
    }

    private Task DisableAsync(UserId id) => WithContextAsync(async context =>
    {
        (await context.Users.SingleAsync(user => user.Id == id, Cancellation)).Disable();
        return await context.SaveChangesAsync(Cancellation);
    });

    private Task<T> WithContextAsync<T>(Func<IdentityDbContext, Task<T>> work) => _harness.WithContextAsync(work);

    private Task<T> StoreAsync<T>(Func<PasskeyUserStore, IdentityDbContext, Task<T>> work) =>
        _harness.WithScopeAsync(services => work(services.GetRequiredService<PasskeyUserStore>(), services.GetRequiredService<IdentityDbContext>()));
}
