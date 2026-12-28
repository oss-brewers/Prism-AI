using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>The people of the deployment for the Workspaces module (T4.2): who a member is, and whether an address has an account.</summary>
internal sealed class UserDirectory(IdentityDbContext users) : IUserDirectory
{
    public async ValueTask<IReadOnlyDictionary<Guid, DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Select(id => new UserId(id)).ToList();
        var found = await users.Users.AsNoTracking().Where(user => wanted.Contains(user.Id) && user.Status != UserStatus.Deleted)
            .Select(user => new { user.Id, user.DisplayName, user.Email }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.ToDictionary(user => user.Id.Value, user => new DirectoryPerson(user.Id.Value, user.DisplayName, user.Email));
    }

    public async ValueTask<DirectoryPerson?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        var normalised = EmailAddress.Normalise(email);
        if (normalised.IsFailure)
        {
            return null;
        }

        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Email == normalised.Value && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        return user is null ? null : new DirectoryPerson(user.Id.Value, user.DisplayName, user.Email);
    }
}

/// <summary>The inbox's email (T11.2), from the module's templates, in the recipient's language: a link to the inbox and no content of the request.</summary>
internal sealed class InboxMail(IdentityDbContext users, IEmailSender email, IdentityModuleOptions options) : IInboxMail
{
    public async Task<bool> SendAsync(Guid user, string workspaceName, string title, string inboxPath, CancellationToken cancellationToken)
    {
        if (!email.IsConfigured)
        {
            return false;
        }

        var id = new UserId(user);
        var person = await users.Users.AsNoTracking().Where(u => u.Id == id && u.Status == UserStatus.Active)
            .Select(u => new { u.Email, u.Preferences.Locale }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (person is null)
        {
            return false;
        }

        var to = person.Email;
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(person.Locale) ? "en" : person.Locale);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.GetCultureInfo("en");
        }

        var message = EmailTemplates.Render(EmailTemplates.Inbox, to, culture, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workspace"] = workspaceName,
            ["title"] = title,
            ["link"] = $"{(options.PublicBaseUrl ?? string.Empty).TrimEnd('/')}/{inboxPath.TrimStart('/')}",
        });
        await email.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>The invitation's email, from the module's templates, in the language of the request that sends it.</summary>
internal sealed class InvitationMail(IEmailSender email, IdentityModuleOptions options) : IInvitationMail
{
    public async Task SendAsync(string to, string workspaceName, string role, string token, int days, CancellationToken cancellationToken)
    {
        if (!email.IsConfigured)
        {
            return;
        }

        var culture = CultureInfo.CurrentUICulture;
        var roleName = WorkspaceRoles.TryParse(role, out var parsed) ? EmailTemplates.RoleName(parsed, culture) : role;
        var message = EmailTemplates.Render(EmailTemplates.Invitation, to, culture, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workspace"] = workspaceName,
            ["role"] = roleName,
            ["days"] = days.ToString(CultureInfo.InvariantCulture),
            ["link"] = Links.Of(options, "accept-invitation", token),
        });
        await email.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
