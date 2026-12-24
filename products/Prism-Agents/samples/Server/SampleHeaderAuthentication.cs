using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

/// <summary>FOR DEVELOPMENT ONLY: <c>X-Sample-User</c> names the caller and <c>X-Sample-Permissions</c> lists the permissions it holds, with no
/// proof of either. It stands for a real scheme so that the sample runs without an identity provider.</summary>
internal sealed class SampleHeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "SampleHeaders";
    public const string UserHeader = "X-Sample-User";
    public const string PermissionsHeader = "X-Sample-Permissions";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers[UserHeader].FirstOrDefault() is not { Length: > 0 } user)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var permissions = (Request.Headers[PermissionsHeader].FirstOrDefault() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var principal = ClaimsAuthorizer.Caller(user, permissions);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(principal.Claims, SchemeName)), SchemeName)));
    }
}
