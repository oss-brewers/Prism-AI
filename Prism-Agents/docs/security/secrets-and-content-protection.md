# Secrets and content protection

This page covers three things a host gives Prism-Agents so that sensitive data is handled safely: where secrets come from, what is masked
before it is stored or logged, and how stored content is encrypted. Each is an interface the host implements over its own services; the
defaults are safe for development and say so at start.

| What | Interface | Default | Register with |
|---|---|---|---|
| Secret values | `ISecretProvider` (Prism Gateway's) | Reads .NET configuration | Prism Gateway's registration of a provider |
| Redaction | `IRedactor` | None: nothing is redacted, and the start-up log says so | `UseRedactor` |
| Encryption at rest | `IKeyProvider` | None: content is stored unencrypted | `UseKeyProvider` |

## Secrets

Configuration and tenant settings never hold a secret's value. They hold a reference, such as `crm-api-key`, which is resolved through
the host's `ISecretProvider` when it is needed: a model connection's key, an MCP server's credential, the sandbox executor's token
(`Prism:Agents:Sandbox:Remote:TokenSecret`), the signing secret of a tenant's lifecycle deliveries.

- A reference in a tenant's settings is resolved in that tenant's scope alone. One tenant cannot name another tenant's secret.
- A fetched value is kept for at most `Prism:Agents:Secrets:MaxAge` (5 minutes), so a rotated secret takes effect without a restart.
- A value never reaches a log, a span, an event, the journal, a checkpoint or an export. If a tool reveals a credential the runtime knows in
  its result, the value is masked before the model or a store sees it.
- `prism-agents config explain` prints every reference as a reference, never its value ([the command-line tool](../operations/cli.md)).

Your own code reads a secret the same way:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#secret -->
```csharp
// A tenant's reference resolves in that tenant's scope alone; null asks for the deployment's secret.
var value = await secrets.GetAsync(new SecretReference("crm-api-key"), tenant, ct);
```

In development, the configuration provider is enough (`dotnet user-secrets`, or environment variables such as
`Prism__Gateway__Secrets__anthropic`). In production, register a provider over the deployment's vault.

## Redaction

A redactor masks what must never be stored or emitted: personal data, account numbers, whatever your policy says. It is called with a
purpose and the tenant:

| Purpose | When |
|---|---|
| `Persistence` | Before content is written to a store: messages, responses, a tool's arguments once its call has run, results, output, session state |
| `Telemetry` | Before content is put on a span (only when content capture is on; see below) |
| `Log` | Before content is written to a log record |
| `ModelCall` | Before text is sent to a model, for Prism Gateway's optional redaction of outbound text, which is off by default; and for tool results when `Prism:Agents:Redaction:MaskToolResults` is on |

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#redactor -->
```csharp
// Masks e-mail addresses wherever content is stored, logged, traced or sent to a model.
public sealed partial class EmailRedactor : IRedactor
{
    public string Redact(string text, RedactionContext context) => Email().Replace(text, "[email]");

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
    private static partial Regex Email();
}
```

A redactor that throws refuses the write: content it could not redact is never stored. Keep it fast and free of I/O, because it runs for
every piece of content.

Two settings change what is redacted and when ([the configuration reference](../operations/configuration.md)):

- `Prism:Agents:Redaction:MaskToolResults` passes every tool result through the redactor before the model sees it. Off by default, because
  masking what a model reads changes what an agent can do.
- `Prism:Agents:Redaction:AllowLossyResume`. A durable run keeps what a resumed step needs exactly (the model's response and the arguments
  of calls not yet run) encrypted until the step commits, and redacts it then. Without a key provider there is nowhere safe to keep it, so a
  host with a redactor, no key provider and a durable run host or durable stores refuses to start unless this setting accepts the trade-off: content is
  redacted at once, and a call whose arguments were changed by the redactor and whose step was interrupted by a restart is not run again.

## Encryption at rest

With a key provider registered, the durable stores encrypt content with AES-256-GCM under a data key per tenant, bound to the row it
belongs to, so a value copied to another row or another tenant cannot be read. The key provider decides how keys are made, whether tenants
share one and how long a retired key is kept. Content stays readable for as long as the provider still returns the key that wrote it.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#key-provider -->
```csharp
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
```

Register both services with the runtime:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#register-protection -->
```csharp
services.AddSingleton<Protection.IKeyService, MyKeyServiceClient>();
services.AddPrismAgents(configuration)
    .UseRedactor(new EmailRedactor())
    .UseKeyProvider<KeyServiceProvider>();
```

A store asks for the current key on every write, so a provider over a remote key service should cache keys. A provider that cannot give a
key fails the operation with `content.key_unavailable`; content whose key or tag does not match is `content.corrupt` (see
[the error codes](../reference/error-codes.md)).

`UseDevelopmentKeyProvider` derives keys from one master key in configuration. It is for development and tests, and a host refuses to
start with it outside the development environment.

The SHA-256 a store keeps of a piece of content is computed before redaction and encryption, and the audit trail names content by that
hash, never by its text.

### Rotating keys: `content rekey`

When your key provider starts returning a new current key, new writes use it at once. Old content stays under the old key until it is
rewritten. `prism-agents content rekey` re-encrypts a tenant's content under its current key, with the host's own key provider, which the
tool takes from the host's composition (`--host`, see [deployment](../operations/deployment.md#the-hosts-composition)):

```text
prism-agents content rekey --tenant acme --host ./MyHost.dll
prism-agents content rekey --tenant acme --host ./MyHost.dll --cursor <the last cursor it printed>
```

It works in batches and prints a cursor after each, so a stopped rekey resumes from where it stopped, and running it again from the start is
safe. The runtime keeps serving while it runs. Retire the old key in your key service only after the rekey has finished for every tenant.

## Content in telemetry

Traces, metrics and logs carry identifiers, counts, durations and outcomes, not content. Prompt and response text reaches a span only when
both `Prism:Agents:Telemetry:CaptureContent` and the tenant's `CaptureContent` setting are on, and then only after the redactor with the
purpose `Telemetry`. Turn it on for a tenant that has agreed to it, for a limited time, while you debug. See
[telemetry](../operations/telemetry.md).

## Exports

A tenant export ([retention and deletion](retention-and-deletion.md#the-tenant-export)) is written decrypted, because it is the tenant's
copy of its own data; protect the file accordingly. Settings in it hold secret references, never values. An audit export holds no content
at all ([the audit trail](audit-trail.md)).
