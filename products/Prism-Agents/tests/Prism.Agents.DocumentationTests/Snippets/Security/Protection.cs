using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using ISecretProvider = Prism.Gateway.Hosting.ISecretProvider;
using SecretReference = Prism.Gateway.Hosting.SecretReference;

namespace Prism.Agents.DocumentationTests.Snippets.Security;

// The code of docs/security/README.md, docs/security/secrets-and-content-protection.md and docs/security/audit-trail.md.
internal static partial class Protection
{
    #region authorizer
    // Maps the identity provider's roles to Prism-Agents' permissions. The default authorizer grants nothing.
    public sealed class RoleAuthorizer : IPermissionAuthorizer
    {
        private static readonly Dictionary<string, string[]> Grants = new(StringComparer.Ordinal)
        {
            ["agent-user"] = [Permissions.RunsStart, Permissions.RunsRead, Permissions.RunsAnswer],
            ["approver"] = [Permissions.RunsRead, Permissions.RunsReadContent, Permissions.ApprovalsDecide],
            ["tenant-admin"] = [Permissions.SettingsRead, Permissions.SettingsWrite, Permissions.PolicyWrite, Permissions.DataDelete],
        };

        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(caller.FindAll(ClaimTypes.Role).Any(role => Grants.TryGetValue(role.Value, out var granted) && granted.Contains(permission)));
    }
    #endregion

    public static void RegisterAuthorizer(IServiceCollection services, IConfiguration configuration)
    {
        #region register-authorizer
        services.AddSingleton<IPermissionAuthorizer, RoleAuthorizer>();
        services.AddPrismAgents(configuration);
        #endregion
    }

    #region redactor
    // Masks e-mail addresses wherever content is stored, logged, traced or sent to a model.
    public sealed partial class EmailRedactor : IRedactor
    {
        public string Redact(string text, RedactionContext context) => Email().Replace(text, "[email]");

        [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
        private static partial Regex Email();
    }
    #endregion

    #region key-provider
    // Hands out the data keys of your key service: the current key of a tenant and purpose, and an older key by its id, so that content
    // written under it can still be read.
    public sealed class KeyServiceProvider(IKeyService keys) : IKeyProvider
    {
        public async ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct)
        {
            var (id, material) = await keys.CurrentAsync($"{tenant}/{purpose}", ct);
            return new DataKey(id, material);
        }

        public async ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct) =>
            await keys.FindAsync($"{tenant}/{purpose}", keyId, ct) is { } material ? new DataKey(keyId, material) : null;
    }

    // Your key service's client, such as a KMS or a vault: 32-byte keys by name and id.
    public interface IKeyService
    {
        public ValueTask<(string Id, byte[] Material)> CurrentAsync(string name, CancellationToken ct);

        public ValueTask<byte[]?> FindAsync(string name, string id, CancellationToken ct);
    }
    #endregion

    public static void RegisterProtection(IServiceCollection services, IConfiguration configuration)
    {
        #region register-protection
        services.AddSingleton<Protection.IKeyService, MyKeyServiceClient>();
        services.AddPrismAgents(configuration)
            .UseRedactor(new EmailRedactor())
            .UseKeyProvider<KeyServiceProvider>();
        #endregion
    }

    public static async Task<string> ReadSecretAsync(ISecretProvider secrets, TenantId tenant, CancellationToken ct)
    {
        #region secret
        // A tenant's reference resolves in that tenant's scope alone; null asks for the deployment's secret.
        var value = await secrets.GetAsync(new SecretReference("crm-api-key"), tenant, ct);
        #endregion
        return value.Reveal();
    }

    public static async Task VerifyAsync(IServiceProvider services, ClaimsPrincipal auditor, TenantId tenant, CancellationToken ct)
    {
        #region verify
        var audit = services.GetRequiredService<IAuditReader>();
        var verification = await audit.VerifyAsync(auditor, tenant, AuditRange.All, ct);
        if (!verification.Intact)
        {
            Console.WriteLine($"The chain breaks at sequence {verification.FirstBrokenSequence}: {verification.Reason}");
        }

        // Export a range as a file that verifies by itself.
        await using var file = File.Create($"audit-{tenant}.ndjson");
        await audit.ExportAsync(auditor, tenant, new AuditRange { FromSequence = 1, ToSequence = 5_000 }, file, ct);
        #endregion
    }

    // The example's key service client, so that the registration compiles.
    private sealed class MyKeyServiceClient : IKeyService
    {
        public ValueTask<(string Id, byte[] Material)> CurrentAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<byte[]?> FindAsync(string name, string id, CancellationToken ct) => throw new NotSupportedException();
    }
}
