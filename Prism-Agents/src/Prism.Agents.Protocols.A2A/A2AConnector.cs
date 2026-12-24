using System.Net.Http.Headers;
using System.Text.Json;
using A2A;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Protocols.A2A;

/// <summary>Reaches a remote agent for a tenant (design 04, section 10.5): through a client of the outbound guard, which checks the address at
/// every connection (SEC-11), with a time limit, and with the header secrets fetched from the host's secret provider for the call, in the
/// tenant's scope or the deployment's as the registration says (SEC-4, SEC-12), and revealed into that call's headers alone. A refusal of the
/// guard is recorded in the tenant's audit trail.</summary>
internal sealed class A2AConnector(A2AAgentRegistration registration, IServiceProvider services)
{
    /// <summary>The largest card read, in bytes.</summary>
    public const int MaxCardBytes = 256 * 1024;

    /// <summary>The purpose of the guarded clients, which names the tool.</summary>
    public string Purpose => "a2a:" + registration.Name;

    /// <summary>A client of the guard for one call of the tenant, with the registration's headers.</summary>
    public async Task<HttpClient> ClientAsync(TenantId tenant, CancellationToken ct)
    {
        var headers = await HeadersAsync(tenant, ct);
        var client = services.GetRequiredService<IGuardedHttpClientFactory>().CreateClient(Purpose);
        try
        {
            client.Timeout = registration.Timeout;
            foreach (var (name, value) in headers)
            {
                client.DefaultRequestHeaders.Remove(name);
                client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
            }

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>The protocol's client over a guarded client, for the registration's binding and address.</summary>
    public IA2AClient Create(HttpClient http) => registration.Binding == A2ABinding.HttpJson
        ? new A2AHttpJsonClient(registration.Url, http)
        : new A2AClient(registration.Url, http);

    /// <summary>Reads the remote agent's card as the tenant, at most <see cref="MaxCardBytes"/>.</summary>
    /// <exception cref="OutboundBlockedException">The guard refuses the card's address; recorded.</exception>
    /// <exception cref="TransientPortException">The card cannot be read.</exception>
    public async Task<AgentCard> ReadCardAsync(TenantId tenant, CancellationToken ct)
    {
        try
        {
            using var http = await ClientAsync(tenant, ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, registration.Card);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new TransientPortException($"The card of the remote agent '{registration.Name}' could not be read: the server answered {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength > MaxCardBytes)
            {
                throw new TransientPortException($"The card of the remote agent '{registration.Name}' is larger than {MaxCardBytes} bytes.");
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxCardBytes)
                {
                    throw new TransientPortException($"The card of the remote agent '{registration.Name}' is larger than {MaxCardBytes} bytes.");
                }

                buffer.Write(chunk, 0, read);
            }

            return JsonSerializer.Deserialize<AgentCard>(buffer.ToArray(), A2AJson.Options)
                ?? throw new TransientPortException($"The card of the remote agent '{registration.Name}' is empty.");
        }
        catch (Exception failure) when (Blocked(failure) is { } blocked)
        {
            await RecordBlockedAsync(tenant, blocked);
            throw blocked;
        }
        catch (Exception failure) when (failure is HttpRequestException or JsonException || (failure is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new TransientPortException($"The card of the remote agent '{registration.Name}' could not be read: {failure.GetType().Name}.", failure);
        }
    }

    /// <summary>The guard's refusal inside a failure, if it is one.</summary>
    public static OutboundBlockedException? Blocked(Exception? failure)
    {
        for (var inner = failure; inner is not null; inner = inner.InnerException)
        {
            if (inner is OutboundBlockedException blocked)
            {
                return blocked;
            }
        }

        return null;
    }

    /// <summary>Records a refusal of the guard in the tenant's audit trail, where the host keeps one.</summary>
    public async Task RecordBlockedAsync(TenantId tenant, OutboundBlockedException blocked)
    {
        if (services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = Purpose,
            Action = AuditActions.OutboundBlocked,
            TargetKind = "a2a_agent",
            TargetId = registration.Name,
            Outcome = AuditOutcomes.Denied,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["host"] = blocked.Host, ["reason"] = blocked.Reason.ToString(), ["purpose"] = Purpose },
            At = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(),
        }, CancellationToken.None);
    }

    private async Task<Dictionary<string, string>> HeadersAsync(TenantId tenant, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (registration.Headers.Count == 0)
        {
            return headers;
        }

        var secrets = services.GetService<ISecretProvider>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            $"The remote agent '{registration.Name}' is called with secret headers, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        TenantId? scope = registration.CredentialScope == A2ACredentialScope.Tenant ? tenant : null;
        foreach (var (header, reference) in registration.Headers)
        {
            var value = await secrets.GetAsync(new SecretReference(reference), scope, ct);
            headers[header] = value.Reveal();
        }

        return headers;
    }
}
