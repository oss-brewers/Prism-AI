# Phase C2 — Models through Prism Gateway

**Goal:** every model call of Prism-RAG passes Prism Gateway, and Prism-RAG holds no code that makes a provider's client. The seam of C1.2 makes this a change of one implementation.

**Work packages:** 3 · **Engineer-weeks:** 2 · **Needs:** `GW`, Prism Gateway's packages in the local feed

| WP | Title | Size | Depends on |
|---|---|---|---|
| C2.1 | The resolver over the gateway | M | C1.2; `GW` |
| C2.2 | What Prism-RAG gives the gateway, and what the gateway does not serve yet | S | C2.1 |
| C2.3 | The model gateway is removed | S | C2.2 |

**Exit:** the fifth list of `TargetRules` is empty. The experience modules, which are still in the solution, obtain their models through the same resolver.

---

### C2.1 — The resolver over the gateway

**Requirements:** RAG-HST-1, RAG-PLT-2, RAG-REL-5 · **From:** K2.1 · **Depends on:** C1.2; `GW` · **Size:** M

| | |
|---|---|
| Starts from | `IModelResolver` in `PrismRag.Abstractions/Models` (C1.2); the Models module's resolver behind it, `Modules/Models/PrismRag.Models/Application/ModelResolution.cs`; Prism Gateway's `Prism.Gateway.IModelGateway`, `ModelRequest`, `ModelTarget`, `ModelUse`, `IModelCatalogue` |
| Code | In `PrismRag.Infrastructure/Models`: `GatewayModelResolver : IModelResolver`. For each call it builds `new ModelRequest { Tenant = the ambient tenant, Target, Use = new ModelUse(feature) { Lane, Tags }, Deadline }`. A target is parsed once (L01, section 5): `route:<name>`, `default:<kind>`, `connection/model`; null falls to `Prism:Rag:Models:Features` by the longest matching feature prefix, then to `ModelTarget.Default(kind)`. The platform's three-part reference `model@instance@provider` is translated to `instance/model` for stored settings that still carry it, with a warning that names the setting. Tags: the resource, the run, the session and the user from `ModelUse`. `DescribeAsync` reads `IModelCatalogue.DescribeAsync` and `GetTokenCounter`, and returns the reference as resolved, which cache keys use (L03, section 7). The setting `Prism:Rag:Models:Path` (`builtin` or `gateway`) chooses the implementation for this package only. `AddPrismGateway` is called in the hosts, with its PostgreSQL store, and the gateway's migrations are applied by `PrismRag.Migrator` |
| Tests | `GatewayModelResolverTests`: each member; a null target takes the feature's default, then the kind's; the tenant is always the ambient one, and a call outside a scope throws; ingestion features use the background lane; tags carry the run and the resource; a refusal's code and `retryable` pass through unchanged · `ModelKeyTests`: the embedding cache key uses the resolved reference, so a route that changes its first model does not serve the old model's vectors · `GatewayPathTests`: the resolver over an in-memory gateway with `PrismAI.Gateway.Testing`'s scripted provider; the suites that call a model run on the gateway path from C2.3 (deviation of 2026-12-26) |
| Verify | `test-unit`, `test-component`, `test-integration`, `test-eval` on both paths; `test-parity` |
| Done when | With the path `gateway`, every suite that passes on `builtin` passes. No retry of a model call remains in Prism-RAG's own code on that path: `Infrastructure/Resilience/ProviderResilience.cs` is no longer applied to model clients |

### C2.2 — What Prism-RAG gives the gateway, and what the gateway does not serve yet

**Requirements:** RAG-HST-1, RAG-SEC-4, RAG-SEC-5, RAG-DEP-1, RAG-DEP-2 · **From:** K2.1 · **Depends on:** C2.1 · **Size:** S

| | |
|---|---|
| Starts from | Prism Gateway's host interfaces `ISecretProvider`, `IEndpointGuard`, `IRedactor`, `IGatewayAuthorizer`, `IGatewayAuditSink`, `IRerankModelProvider`; Prism-RAG's `ISecretStore`, `Infrastructure/Http/GuardedHttp.cs`, `Infrastructure/Security/PatternRedaction.cs`, `SecretRedaction.cs`; `Plugins/Models/PrismRag.Plugins.Models.RerankHttp`; the speech and document-recognition factories of the Models module (`Endpoints/SpeechEndpoints.cs`, and what `Plugins/Parsing/PrismRag.Plugins.Parsing.Media` and `.Parsing.Vision` call) |
| Code | Three adapters in `PrismRag.Infrastructure/Models`: `SecretStoreProvider : ISecretProvider` over `ISecretStore`; `OutboundEndpointGuard : IEndpointGuard` over the outbound guard; `GatewayRedactor : IRedactor` over the redactor. `KnowledgeGatewayAuthorizer : IGatewayAuthorizer`, which grants the gateway's management permissions to a principal with `knowledge.admin`, and `GatewayAuditToSink : IGatewayAuditSink` over `IKnowledgeAuditSink`. The HTTP reranking client is kept as `PrismRag.Plugins.Rerank.Http`, registered as a provider of the gateway's `IRerankModelProvider`, until the gateway ships one (RAG-DEP-1). Transcription and document recognition: the factories for those two kinds of model move out of the Models module, their interfaces to `PrismRag.Abstractions/Documents` and their implementations into the parser plugins that use them, configured under the plugin's settings, `Prism:Rag:Plugins:Catalogue:<plugin id>` (RAG-DEP-2). Speech synthesis stays in the Models module and leaves with it |
| Tests | `GatewayHostInterfaceTests`: a connection's credential is read through the secret store; a tenant's own model endpoint at a private address is refused by the guard; redaction applies to what the gateway logs; a management call without `knowledge.admin` is refused · `RerankProviderTests`: the gateway's reranker contract, on the kept client · the media and vision parser suites, unchanged |
| Verify | `test-unit`, `test-component`, `test-security`, `test-conformance` |
| Done when | The gateway path honours the same credentials, guard and redaction as the built-in path, and reranking, transcription and vision parsing work on it |

### C2.3 — The model gateway is removed

**Requirements:** RAG-PLT-2 · **From:** K2.2, K2.3 · **Depends on:** C2.2 · **Size:** S

| | |
|---|---|
| Starts from | `Modules/Models/PrismRag.Models/Gateway/*` (pipelines, rate limiting, failover, metering), `Application/ModelResolution.cs`, `Usage/UsageStore.cs`; `Plugins/Models/*` (nine projects) apart from the reranking client; `tests/PrismRag.Plugins.Models.*.Tests`; the tables `usage_events`, `usage_daily`; the port `ModelProvider` and `IPluginBuilder.AddModelProvider`, `AddUsageSink` |
| Code | The setting `Prism:Rag:Models:Path` and the `builtin` implementation deleted. The Models module's gateway, resolution, rate limiting, failover and metering deleted, with the eight provider plugins and their tests. What remains of the module until C3.3 is what is experience: provider instances and their screens' API, default models, model groups, the playground, speech synthesis. A command of the migrator, `export-model-settings`, writes each workspace's provider instances, default models and model groups as a `TenantModelSettings` document for Prism Gateway, with credentials as secret references; it is for development installations, since none is released. A migration drops `usage_events` and `usage_daily`. `PortId.ModelProvider` and `PortId.UsageSink` and their builder methods are removed. The kits `TCK-MODEL-CHAT`, `-EMBED` and `-RERANK` are removed from `PrismRag.Conformance`: they are in the archive of C0.2 |
| Tests | `NoProviderClientTests` (architecture): no project constructs a provider's model client · `ExportModelSettingsTests`: an instance, its models, a default and a group become a connection, permitted models, a default and a route; no secret value is written · every suite that calls a model |
| Verify | `ci-pr`; `test-component`; `test-integration`; `test-eval`; `arch` |
| Done when | The fifth target rule's list is empty. The only path to a model is `IModelResolver` over `IModelGateway` |
