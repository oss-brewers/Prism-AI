# Phase T8 — The Catalogue

**Goal:** a workspace sets up what its designs may use: models, tools, MCP servers, skills, guardrails, sandboxes, prompts and secrets. Each item is a row that a design refers to by name, that a publication pins, and that the workspace's policy can allow or withhold. Model settings are Prism Gateway's, edited through the model plane; MCP registrations and sandbox ceilings are projected into Prism-Agents. Written against [L02](../low-level-design/L02-database.md), section 5, [L05](../low-level-design/L05-runtime-pack.md), sections 7 and 8, and [design 08](../design/08-api-and-web-client.md).

**Work packages:** 6 · **Engineer-weeks:** 7 · **Needs:** `RAG-C3.3` for the moved model, tool and MCP code

| WP | Title | Size | Depends on |
|---|---|---|---|
| T8.1 | Models and the playground | M | T4.6, T1.6; `RAG-C3.3` |
| T8.2 | Tools, credentials and tools without code | M | T4.7, T2.3; `RAG-C3.3` |
| T8.3 | MCP servers | M | T8.2, T4.6 |
| T8.4 | Skills | M | T4.3, T2.2 |
| T8.5 | Guardrail choices, sandbox profiles and prompts | M | T4.6, T2.5, T2.7 |
| T8.6 | The catalogue's screens | L | T8.1 to T8.5, T5.8 |

**Exit:** an administrator connects a model with the workspace's own key, registers an MCP server and accepts its tools, imports a skill, requires a guardrail of every agent and withholds a tool; a builder's canvas offers exactly what is allowed, and a publication pins what it used.

Each package completes one part of `ICatalogueReader`, which the resolver of T6.4 already reads. T8.1 to T8.5 are independent of each other apart from T8.3 on T8.2.

---

### T8.1 — Models and the playground

**Requirements:** STU-CAT-1, STU-CAT-2, STU-AGT-2, STU-OPS-2, STU-DEP-11, STU-DEP-12 · **Design:** L06, section 3; L01, section 7; design 05, section 2 · **Depends on:** T4.6, T1.6; `RAG-C3.3` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: what remained of its Models module after its C2.3 (model instances, defaults, groups, the playground, speech synthesis) with its tests; `IModelPlane` of T1.6. Prism Gateway's `IGatewayAdministration` (`ClaimsPrincipal caller` first), `TenantModelSettings` written whole with `expectedVersion` |
| Code | In `Prism.Studio.Catalogue`: the model routes on the model plane alone. The moved module's own tables of connections, defaults and groups are not created: their content is the gateway's tenant settings, and the moved entities become views over `ModelSettings`. `GET` and `PUT /models/settings` with the settings' version as the entity tag and `studio.plane.version_conflict` on a stale one; a connection's credential written through `ISecretWriter` and named in the settings, never stored by Studio; `POST /models/connections/{name}:check`; `GET /models` for the picker, with kind, capabilities and price, and `studio.model.bad_target` for a target that does not parse; routes with fallbacks. Quotas for tokens and cost through `GetQuotasAsync` and `UpdateQuotasAsync`, by a workspace administrator within the operator's. Prices and catalogue corrections shown read-only (STU-DEP-12). The host's tenant resolver for the gateway (STU-DEP-11). The playground: `POST /playground/runs`, which sends one prompt to up to four targets at once through `GetChatClientAsync` with the feature `studio.playground`, each streamed as its own channel of one stream, with tokens, cost (or "unknown") and time. Speech synthesis kept as a model kind |
| Tests | The moved model tests, adapted to the plane · `ModelSettingsRoutesTests`: an edit with a stale version is refused; a credential is in the secret store and not in the settings' response; a connection check reports the provider's answer without the key · `PlaygroundTests`: four targets stream side by side; one that fails does not stop the others; an unknown price is `null`, never zero · `QuotaTests`: a workspace quota above the operator's is refused · contract: the routes against the real gateway with a scripted provider |
| Verify | `test-unit`, `test-component`, `test-contract`, `openapi-check` |
| Done when | A workspace's model settings are edited in Studio and exist only in Prism Gateway |

### T8.2 — Tools, credentials and tools without code

**Requirements:** STU-CAT-3, STU-CAT-5, STU-CAT-10, STU-EXT-2 · **Design:** L02, section 5; L05, section 7 · **Depends on:** T4.7, T2.3; `RAG-C3.3` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: the tool and credential parts of its Agents module (`tool_credentials`, the credential test, the tool list), and the tool plugins re-seated in T7.5. The minimal catalogue of T2.3 |
| Code | Migration `0012_catalogue.sql`: `tools` in full, `mcp_servers`, `skills`, `skill_versions`, `skill_files`, `prompts`, `prompt_versions`, `guardrail_choices`, `sandbox_profiles`, `blobs` where T2.3 did not make them. `Tool`: slug, description, source kind and settings, the descriptor (`ToolDescriptorPlan`: name, parameter schema, risk, timeout, result limit, retry), `registration_hash` over the canonical three, the credential kind and default, sharing. Registration validates the settings against the source's `SettingsSchema`, and refuses an argument that the settings do not place. The built-in tools seeded for each workspace as rows that can be disabled and not edited. `openapi`: a description uploaded as a blob, its operations listed, the chosen ones registered, each stored as an `http` source's settings. A tool from one HTTP request with placeholders. `tool_credentials` with kinds and public fields, the value through `ISecretWriter`; `POST /tools/{slug}:test` and `/credentials/{name}:test` through the source's `TestAsync`, answering outcome and status and never a secret. Deleting a tool that a live version pins is `studio.catalogue.in_use`, with the versions. `ICatalogueReader` for tools: only enabled tools the builder may use, with the policy's allowance marked, for `CNV-503`, `CNV-506` and `CNV-602` |
| Tests | The moved credential tests, adapted · `ToolRegistrationTests`: the hash changes with any of the three parts and with nothing else; settings outside the schema are refused · `OpenApiImportTests`: a description with path, query, header and body parameters gives tools whose calls reach a stub server as the description says; a `$ref` cycle and an operation without an identifier are handled · `ToolTestRouteTests`: the answer holds no secret and at most 2,000 characters of a body · `InUseTests` · `PinnedToolTests`: a tool edited after a publication does not change the published plan, and the canvas says the draft now uses a newer registration |
| Verify | `test-unit`, `test-component`, `test-security`, `openapi-check` |
| Done when | A tool is defined, given a credential and tried without code, and a published agent keeps the tool it was published with |

### T8.3 — MCP servers

**Requirements:** STU-CAT-4, STU-CAT-10 · **Design:** L02, section 5; L06, section 5; L05, section 3.1 · **Depends on:** T8.2, T4.6 · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: the MCP server registry of its Agents module (`mcp_servers`, the refresh, the tool list). `PrismAI.Agents.Mcp`; Prism-Agents' `TenantMcpServer` in its tenant settings; the runtime's use of them (T2.4) |
| Code | `McpServer`: address, headers as secret names, `default_risk`, `tool_risks`, `allowed_tools`, the list last read with its hash, the accepted hash. `POST /mcp-servers/{slug}:refresh`, which reads the server's list through `PrismAI.Agents.Mcp` with the outbound guard and stores it. A list whose hash differs from the accepted one is shown as a difference (tools added, removed, a changed description or schema) and takes effect only when an administrator accepts it: `POST …:accept` sets `accepted_tools_hash`. The projection's `Desired` for the target `agents` now includes every enabled server with its accepted hash, so that the runtime's builder finds the registration it needs. The leased job `mcp-refresh`, hourly, which reads and never accepts. The resolver's refusal `studio.mcp.tools_changed`; `CNV-603` |
| Tests | The moved registry tests, adapted · `McpAcceptanceTests`: a new server offers nothing until accepted; a server whose list changes keeps offering the accepted list to published agents only while the pinned hash still matches what the server answers, and otherwise offers none; the difference names what changed · `McpProjectionTests`: after acceptance, Prism-Agents' tenant settings hold the server with the hash; a disabled server is removed · `McpGuardTests`: a server at a private address is refused at registration and at refresh · runtime: an agent published against an accepted server calls its tool through the MCP double |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-security` |
| Done when | A change to an MCP server's tools is seen by a person before any agent sees it |

### T8.4 — Skills

**Requirements:** STU-CAT-6, STU-DEP-8 · **Design:** L02, section 5; L05, section 8 · **Depends on:** T4.3, T2.2 · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: `PrismRag.AI/Skills` (`FileManagerSkillsSource` and the provider's wiring). The skill tables are new: Prism-RAG keeps its own skill library for its templates |
| Code | `Skill`, `SkillVersion`, `SkillFile`. A version is the SHA-256 over the sorted pairs of path and blob hash, so that importing the same folder twice gives one version. Import as a folder or an archive: `SKILL.md` required, its front matter read (name, description, licence, compatibility) and checked against the Agent Skills form; paths without `..`, at most 400 characters; a size limit for a file and for a skill; files stored as content-addressed blobs with a reference count; `has_scripts` from the files' roles. An editor's save is an import of the edited files. `GET /skills`, versions, files; a difference between two versions by path. In the runtime: `StudioSkillsSource`, the moved source over the artefact reader's blob interface, and `StudioSkills.ProviderFor(workspace, skills, sandbox)`, attached by the agent builder as a context provider (STU-DEP-8): the list from the plan and the stored front matter; a skill's body on demand; a resource by path; a script as a tool call of risk `StateChanging` in the agent's sandbox with the files mounted read-only, and not offered without one. A context layer's skills travel to Prism-RAG in T10.3 |
| Tests | `SkillImportTests`: the version is stable across imports and operating systems' file orders; a path that climbs is refused; front matter that breaks the form is refused with the field · `BlobTests`: two skills that share a file store it once; a deleted version releases its blobs when nothing else refers to them · `StudioSkillsSourceTests`: listing reads no body; a resource outside the version's list is not served · runtime: an agent with a skill loads it when the scripted model asks, and runs its script in the fake sandbox under the approval policy for its risk; without a sandbox the script is absent and `CNV-507` said so at publication |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-security` |
| Done when | A skill is a versioned folder that an agent reads a piece at a time, and its scripts run only in a sandbox |

### T8.5 — Guardrail choices, sandbox profiles and prompts

**Requirements:** STU-CAT-7, STU-CAT-8, STU-CAT-11, STU-AGT-8, STU-AGT-9 · **Design:** L02, section 5; L05, section 8; L06, sections 5 and 9 · **Depends on:** T4.6, T2.5, T2.7 · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.5: sandbox administration of its Platform module. The guardrail pack of T2.5; the sandbox plan of T2.7. New: the rest |
| Code | `GuardrailChoice`: a guardrail of the registry with a stage, settings checked against the factory's schema, `on_finding`, `escalate_to`, `required`, and `registration_hash`. `GET /guardrails/types` from `GuardrailRegistry`, extensions included. A required choice reaches every agent through the compiler (T6.1) and is reported by `CNV-606`. `SandboxProfile`: isolation, limits, allowed destinations, idle limit, checked against the effective policy at save (`CNV-604` for a design that names a profile no longer within it). The projection's `Desired` for `agents` now carries the sandbox ceiling. `POST /sandboxes/{slug}:probe` and `:run` through `IAgentPlane.ProbeSandboxAsync` and `RunInSandboxAsync`, for trying code from Studio; `studio.plane.unsupported` where the runtime is not in process. The capability `sandbox`, from the agent plane. `Prompt` and `PromptVersion`: text with declared variables, numbered versions, a difference between two. `POST /prompts:draft` and `:improve`, one model call through the model plane with the feature `studio.prompt.assist`, answering a suggestion that the builder accepts or not |
| Tests | `GuardrailChoiceTests`: settings outside the schema refused; a required choice appears in every agent plan compiled afterwards, once · `SandboxProfileTests`: a profile above the ceiling is refused; lowering the ceiling flags the designs that use a profile now outside it · `SandboxTryTests`: code runs in the fake provider with the profile's limits; a destination outside the list is refused · `PromptTests`: versions; a variable used and not declared is a finding · `PromptAssistTests`: the suggestion is returned and nothing is saved; its cost is recorded under the feature |
| Verify | `test-unit`, `test-component`, `test-runtime` |
| Done when | Guardrails, sandboxes and prompts are named choices of a workspace, and the first two are enforced by Prism-Agents from what Studio projects |

### T8.6 — The catalogue's screens

**Requirements:** STU-CAT-1, STU-CAT-2, STU-CAT-3, STU-CAT-4, STU-CAT-6, STU-CAT-8, STU-CAT-9, STU-CAT-10, STU-AGT-4, STU-CNV-8, STU-UX-5 · **Design:** design 08, section 3; L10, sections 5 and 10 · **Depends on:** T8.1 to T8.5, T5.8 · **Size:** L

| | |
|---|---|
| Starts from | The moved client's screens for models, the playground, tools, credentials, MCP servers and skills, hidden since T5.7 |
| Code | `features/catalogue/`: Models (connections, defaults, routes with fallbacks, quotas, the connection check); the playground with up to four columns; Tools (the list with risk and whether a call needs approval under the workspace's policy, the OpenAPI import, the request builder, the test pane); Credentials and Secrets (write-only fields); MCP servers (the tool list, risks by tool, the difference to accept); Skills (import, a file tree, an editor, versions); Guardrails (choices, the required switch); Sandboxes (profiles, the try pane, hidden where the plane does not support it); Prompts. Policy, under Settings: what builders may use, with the deployment's bounds shown and anything beyond them disabled. On the canvas: the `catalogue:<kind>` selects of L10, section 5.1, now filled; a tool attachment shows its risk and approval; an item that policy withholds is shown disabled with the rule; the settings projection's flag "not yet in effect" beside what it concerns. The screens' entries in the feature list of T5.7 are removed |
| Tests | Component tests for each screen against the mock server · `SecretFieldTests`: a secret's value is in no store, no query cache and no rendered node after submission · `PolicyScreenTests`: a value outside the deployment's bound cannot be chosen · `CatalogueOnCanvasTests`: a withheld tool is disabled with its rule; a changed MCP server shows on the attachment · axe on every screen · browser (the tier of T9.2): an administrator's journey through the phase's exit |
| Verify | `test-web`, `web-lint`, `web-build` |
| Done when | The exit condition of the phase holds in the client |
