using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>
/// The user store the framework's passkey handler reads (ASP.NET Core Identity's <see cref="IUserPasskeyStore{TUser}"/>):
/// the module's own users and their <c>user_passkeys</c>. The module keeps its users in its own tables and signs in
/// without the framework's sign-in manager, so the store answers only what the passkey handler asks — finding a user and
/// their passkeys — and the module writes passkeys itself.
/// </summary>
internal sealed class PasskeyUserStore(IdentityDbContext context, TimeProvider timeProvider) : IUserPasskeyStore<User>
{
    public Task<string> GetUserIdAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult(user.Id.ToString());
    }

    public Task<string?> GetUserNameAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult<string?>(user.Email);
    }

    public Task<string?> GetNormalizedUserNameAsync(User user, CancellationToken cancellationToken) => GetUserNameAsync(user, cancellationToken);

    public Task SetUserNameAsync(User user, string? userName, CancellationToken cancellationToken) => throw Unsupported();

    public Task SetNormalizedUserNameAsync(User user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IdentityResult> CreateAsync(User user, CancellationToken cancellationToken) => throw Unsupported();

    public Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);

    public Task<IdentityResult> DeleteAsync(User user, CancellationToken cancellationToken) => throw Unsupported();

    public async Task<User?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        UserId.TryParse(userId, out var id)
            ? await context.Users.SingleOrDefaultAsync(user => user.Id == id && user.Status == UserStatus.Active, cancellationToken).ConfigureAwait(false)
            : null;

    public async Task<User?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken)
    {
        var address = EmailAddress.Normalise(normalizedUserName);
        return address.IsSuccess
            ? await context.Users.SingleOrDefaultAsync(user => user.Email == address.Value && user.Status == UserStatus.Active, cancellationToken).ConfigureAwait(false)
            : null;
    }

    public async Task AddOrUpdatePasskeyAsync(User user, UserPasskeyInfo passkey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(passkey);
        var stored = await context.Passkeys.SingleOrDefaultAsync(candidate => candidate.UserId == user.Id && candidate.CredentialId == passkey.CredentialId, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            context.Passkeys.Add(Passkeys.From(new IdFactory(timeProvider).NewGuid(), user.Id, passkey, passkey.Name ?? "Passkey", timeProvider.GetUtcNow()));
        }
        else
        {
            stored.RecordUse(passkey.SignCount, passkey.IsBackedUp, timeProvider.GetUtcNow());
        }
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var passkeys = await context.Passkeys.AsNoTracking().Where(passkey => passkey.UserId == user.Id).OrderBy(passkey => passkey.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. passkeys.Select(Passkeys.Info)];
    }

    public async Task<User?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        var owner = await context.Passkeys.AsNoTracking().Where(passkey => passkey.CredentialId == credentialId).Select(passkey => (UserId?)passkey.UserId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return owner is { } user ? await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == user, cancellationToken).ConfigureAwait(false) : null;
    }

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(User user, byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var passkey = await context.Passkeys.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.UserId == user.Id && candidate.CredentialId == credentialId, cancellationToken).ConfigureAwait(false);
        return passkey is null ? null : Passkeys.Info(passkey);
    }

    public async Task RemovePasskeyAsync(User user, byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        await context.Passkeys.Where(candidate => candidate.UserId == user.Id && candidate.CredentialId == credentialId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        // The context belongs to the request's scope.
    }

    private static NotSupportedException Unsupported() => new("The module keeps its users itself; the passkey store only reads them.");
}

/// <summary>Turns the module's passkeys into the framework's and back.</summary>
internal static class Passkeys
{
    public static UserPasskeyInfo Info(UserPasskey passkey) =>
        new(passkey.CredentialId, passkey.PublicKey, passkey.CreatedAt, (uint)passkey.SignCount, passkey.Transports, passkey.IsUserVerified, passkey.IsBackupEligible, passkey.IsBackedUp, passkey.AttestationObject, passkey.ClientDataJson)
        {
            Name = passkey.Name,
        };

    public static UserPasskey From(Guid id, UserId user, UserPasskeyInfo info, string name, DateTimeOffset now) =>
        new(id, user, info.CredentialId, info.PublicKey, name, now)
        {
            SignCount = info.SignCount,
            Transports = info.Transports,
            IsUserVerified = info.IsUserVerified,
            IsBackupEligible = info.IsBackupEligible,
            IsBackedUp = info.IsBackedUp,
            AttestationObject = info.AttestationObject,
            ClientDataJson = info.ClientDataJson,
        };
}

/// <summary>
/// Registers ASP.NET Core Identity's passkey handler (<see cref="PasskeyHandler{TUser}"/>, .NET 10) over the module's
/// users: a user manager on <see cref="PasskeyUserStore"/>, and the relying party's options from the module's. The
/// relying party is the host of <c>Prism:Studio:Identity:PublicBaseUrl</c> when it is set, and the request's host
/// otherwise; a browser's origin must be that address's origin, or the request's own.
/// </summary>
internal static class PasskeyRegistration
{
    public static IServiceCollection AddModulePasskeys(this IServiceCollection services)
    {
        services.AddScoped<PasskeyUserStore>();
        services.AddScoped(provider => new UserManager<User>(
            provider.GetRequiredService<PasskeyUserStore>(),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<User>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            provider,
            provider.GetRequiredService<ILogger<UserManager<User>>>()));
        services.AddScoped<IPasskeyHandler<User>>(provider => new PasskeyHandler<User>(provider.GetRequiredService<UserManager<User>>(), provider.GetRequiredService<IOptions<IdentityPasskeyOptions>>()));
        services.AddOptions<IdentityPasskeyOptions>().Configure<IdentityModuleOptions>((passkeys, options) =>
        {
            var publicUrl = Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var parsed) ? parsed : null;
            passkeys.ServerDomain = publicUrl?.Host;
            passkeys.UserVerificationRequirement = "preferred";
            passkeys.ResidentKeyRequirement = "preferred";
            passkeys.ValidateOrigin = context => ValueTask.FromResult(IsAllowedOrigin(context, publicUrl));
        });
        return services;
    }

    // The origin the browser reports must be the platform's public address, or the origin the request itself came from.
    private static bool IsAllowedOrigin(PasskeyOriginValidationContext context, Uri? publicUrl)
    {
        if (context.CrossOrigin || !Uri.TryCreate(context.Origin, UriKind.Absolute, out var origin))
        {
            return false;
        }

        if (publicUrl is not null)
        {
            return string.Equals(origin.GetLeftPart(UriPartial.Authority), publicUrl.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
        }

        var request = context.HttpContext.Request;
        return context.HttpContext.Request.Headers.Origin is [{ } sent] && string.Equals(sent, origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            && string.Equals(origin.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase);
    }
}
