using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Models;
using PrismRag.SharedKernel.Ids;
using Gateway = Prism.Gateway.Hosting;

namespace PrismRag.Infrastructure.Tests.Models;

/// <summary>What Prism-RAG gives Prism Gateway (C2.2): credentials, the outbound guard, redaction, authorisation and audit.</summary>
[Trait("Category", "Unit")]
public sealed class GatewayHostInterfaceTests
{
    private static readonly TenantId _tenant = TenantId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connections_credential__is_read_through_the_secret_store()
    {
        var store = new Secrets();

        var value = await new SecretStoreProvider(store).GetAsync(new Gateway.SecretReference("sec_1"), _tenant.ToString(), Cancellation);

        value.Reveal().Should().Be("revealed:sec_1");
        value.ToString().Should().Be("***");
    }

    [Theory]
    [InlineData("http://10.0.0.5/v1", false)]
    [InlineData("http://127.0.0.1:11434", false)]
    [InlineData("http://169.254.169.254/latest", false)]
    [InlineData("https://93.184.216.34/v1", true)]
    public async Task A_tenants_own_endpoint_at_a_private_address__is_refused_by_the_guard(string endpoint, bool allowed)
    {
        var guard = new OutboundEndpointGuard(Options.Create(new OutboundHttpOptions()));

        var verdict = await guard.CheckEndpointAsync(_tenant.ToString(), new Uri(endpoint), Cancellation);

        verdict.Allowed.Should().Be(allowed, verdict.Reason);
    }

    [Fact]
    public void A_private_address__is_allowed_when_the_deployment_says_so()
    {
        var options = new OutboundHttpOptions();
        options.AllowedHosts.Add("ollama.internal");

        var verdict = new OutboundEndpointGuard(Options.Create(options)).CheckAddress(_tenant.ToString(), new Uri("http://ollama.internal:11434"), IPAddress.Parse("10.1.2.3"));

        verdict.Allowed.Should().BeTrue();
    }

    [Fact]
    public void Redaction__applies_every_redactor_to_what_the_gateway_logs_and_sends()
    {
        var redactor = new GatewayRedactor([new Replace("secret", "[a]"), new Replace("[a]", "[b]")]);

        redactor.Redact("my secret", new Gateway.RedactionContext(Gateway.RedactionPurpose.Telemetry, _tenant.ToString())).Should().Be("my [b]");
    }

    [Fact]
    public async Task A_management_call__is_granted_to_an_owner_or_admin_of_the_tenant_only()
    {
        var authorizer = new KnowledgeGatewayAuthorizer();

        (await authorizer.IsGrantedAsync(Caller(_tenant, "owner"), _tenant.ToString(), "gateway.settings.write", null, Cancellation)).Should().BeTrue();
        (await authorizer.IsGrantedAsync(Caller(_tenant, "admin"), _tenant.ToString(), "gateway.usage.read", null, Cancellation)).Should().BeTrue();
        (await authorizer.IsGrantedAsync(Caller(_tenant, "editor"), _tenant.ToString(), "gateway.settings.write", null, Cancellation)).Should().BeFalse("an editor does not hold knowledge.admin");
        (await authorizer.IsGrantedAsync(Caller(TenantId.New(), "owner"), _tenant.ToString(), "gateway.settings.write", null, Cancellation)).Should().BeFalse("the caller is of another tenant");
        (await authorizer.IsGrantedAsync(Caller(_tenant, "owner"), _tenant.ToString(), "gateway.usage.read_all_tenants", null, Cancellation)).Should().BeFalse("no one is granted every tenant through Prism-RAG");
        (await authorizer.IsGrantedAsync(Caller(_tenant, "owner"), null, "gateway.settings.read", null, Cancellation)).Should().BeFalse();
    }

    [Fact]
    public async Task The_gateways_audit_records__go_to_the_audit_trail()
    {
        var sink = new Audit();

        await new GatewayAuditToSink(sink).WriteAsync(new Gateway.GatewayAuditRecord
        {
            Tenant = _tenant.ToString(),
            At = DateTimeOffset.UnixEpoch,
            ActorKind = "user",
            ActorId = "u_1",
            Action = "settings.write",
            TargetKind = "connection",
            TargetId = "openai",
            Outcome = "success",
            TraceId = "t_1",
        }, Cancellation);

        sink.Records.Single().Should().BeEquivalentTo(new { Tenant = (TenantId?)_tenant, Action = "settings.write", TargetId = "openai", Outcome = "success", TraceId = "t_1" }, options => options.ExcludingMissingMembers());
    }

    private static ClaimsPrincipal Caller(TenantId tenant, string role) =>
        new(new ClaimsIdentity([new Claim(PrismRagClaimTypes.Workspace, tenant.ToString()), new Claim(PrismRagClaimTypes.WorkspaceRole, role)], "test"));

    private sealed class Secrets : ISecretStore
    {
        public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken) => Task.FromResult("revealed:" + reference.Value);

        public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RotateKeysAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Replace(string from, string to) : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text.Replace(from, to, StringComparison.Ordinal);
    }

    private sealed class Audit : IAuditRecorder
    {
        public List<KnowledgeAuditRecord> Records { get; } = [];

        public ValueTask RecordAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return ValueTask.CompletedTask;
        }
    }
}
