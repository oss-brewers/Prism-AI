# Access and API keys

**Level:** Intermediate → Advanced · **Status:** Built (phase C6: callers as subjects in C6.2, document access on every path in C6.3); component tests that need PostgreSQL ran in C7.4 and pass

## In short

Prism-RAG has no user accounts, no passwords and no sign-in page. A caller presents either a **bearer token** of an identity provider the deployment trusts, or an **API key** that Prism-RAG issued. Either names a **tenant** (whose knowledge it may reach), a **subject** (who it is), its **groups**, and its **permissions**. Prism-RAG decides what the caller may do from those permissions, from **grants** on datasets and memories, and from the **access list** of each document, on every path: retrieval, answers, tools, the MCP server, graph reads and exports alike.

Users, their sessions, invitations and the screens where people manage them belong to the deployment's identity provider and to Prism AI Studio, not to Prism-RAG.

## Key ideas

| Idea | What it means |
|---|---|
| **Tenant** | The boundary of everything: datasets, templates, skills, memories, sources and keys belong to one tenant. A tenant is an identifier the credential carries (claim `tenant_id` by default); it is enforced in every query, by row-level security in PostgreSQL, and in the scope every search and blob call carries |
| **Subject** | Who the caller is, as the identity provider names it (claim `sub`): a person, an application, or the subject that made a key. Owners and actors are recorded by subject |
| **Groups** | The groups the credential names (claim `groups`); grants and access lists can name them |
| **Principal kind** | `user`, `app`, `key` or `service` |
| **Permission** | A tenant-wide right in the suite's form `rag.<resource>.<action>`; see the table below |
| **Grant** | A role (`reader`, `editor`, `owner`) on one dataset or memory, given to `user:<subject>` or `group:<group>` |
| **Access list** | The principals that may read a document, from its source's permission metadata (a SharePoint site's members, a drive's sharing); a document without one is readable by whoever may read its dataset |
| **API key** | `prk_<prefix>_<secret>`, stored as a hash, acting as the subject that made it, with permissions, an optional dataset scope and an optional expiry |

## Permissions

| Permission | Allows |
|---|---|
| `rag.knowledge.read` | Read every dataset, memory, template and skill of the tenant |
| `rag.knowledge.write` | Change every dataset, memory, template and skill of the tenant |
| `rag.knowledge.create` | Create datasets, memories, templates and skills (the creator owns them) |
| `rag.templates.publish` | Publish and retire templates |
| `rag.sources.manage` | Manage the tenant's data sources |
| `rag.admin.manage` | Administer the tenant: keys, limits, erasure, export, index maintenance, webhooks |

A token may carry the older names (`knowledge.read_all`, `knowledge.write_all`, `knowledge.create`, `templates.publish`, `sources.manage`, `knowledge.admin`) for one major version; Prism-RAG reads both and shows only the suite form. A token may carry roles instead, which `Prism:Rag:Access:RoleMap` maps to permissions over the built-in roles `owner`, `admin`, `editor` and `viewer`.

Without a tenant-wide permission, a caller reaches only what it owns or was granted. A dataset or memory that the caller may not read does not exist for it: it answers `404`, not `403`.

## Tokens of an identity provider

A deployment trusts one or more issuers:

```json
"Prism": { "Rag": { "Access": {
  "Issuers": [ { "Name": "studio", "Authority": "https://id.example.org", "Audience": "prism-rag" } ],
  "Claims": { "Tenant": "tenant_id", "Subject": "sub", "Groups": "groups", "Permissions": "prism_permission", "Roles": "roles" },
  "KnownTenantsOnly": false,
  "AllowApiKeys": true
} } }
```

| Setting | Meaning |
|---|---|
| `Issuers[].Name`, `Authority`, `Issuer`, `Audience` | Each issuer: a name of its own, the URL whose discovery document gives its signing keys (or a `SigningKey`), the value of its tokens' `iss`, and their `aud` (`prism-rag` by default). An issuer may override the claim names for its own tokens |
| `Claims` | The claim names, for every issuer that does not name its own |
| `RoleMap` | Roles of a token to permissions |
| `KnownTenantsOnly` | Refuse a tenant that the operator has not created (`access.tenant_unknown`) |
| `AllowApiKeys` | Whether keys are accepted; with no issuer and keys off, the host does not start |
| `KeyCacheLifetime` | How long a verified key is cached (60 seconds), and so how long a revocation may take to reach every host |

Prism AI Studio, or the organisation's identity provider, issues the tokens. A token without a tenant is refused with `access.tenant_missing`; a suspended tenant with `access.tenant_suspended`; a tenant being erased with `access.tenant_erasing` (`410`).

## API keys

A program that has no token of its own uses a key. The tenant's first key is made against the database, since no credential exists yet:

```sh
PrismRag.Migrator --bootstrap acme                 # or: prism-rag admin bootstrap --tenant acme
# Bootstrap key: prk_...
```

It administers the tenant (`rag.admin.manage`) and is shown once. Every other key is made with a credential over the API:

```json
POST /rag/v1/api-keys
{ "name": "ci-pipeline", "permissions": ["rag.knowledge.read"], "datasetScope": ["0195…"], "expiresAt": "2027-06-30T00:00:00Z" }
```

→ `{ "key": { "id", "name", "prefix", "permissions", "createdBy", … }, "secret": "prk_…", "value": "prk_…" }`: the key's value, shown this once. A key acts as the subject that made it and can never do more than that subject could; `datasetScope` limits it further. `GET /rag/v1/api-keys` lists the tenant's keys (never their values); `DELETE /rag/v1/api-keys/{id}` revokes one. A key is sent as `Authorization: Bearer prk_…`; the older form `prismrag_<prefix>_<secret>` is still accepted.

Keys also have **scopes**, the platform's older form of what a key may do (`datasets:read`, `datasets:write`, `agents:run`, `admin`), which the command-line tool still uses (`prism-rag key create --name ci --scope datasets:read`). The MCP server needs `datasets:read`; writing to a memory through it needs `agents:run`. A `write` scope includes the `read` scope of its area.

## Grants

```json
PUT /rag/v1/grants
{ "resource": { "kind": "dataset", "id": "0195…" }, "principal": "group:legal", "role": "reader" }
```

`DELETE /rag/v1/grants?resourceKind=dataset&resourceId=…&principal=group:legal` removes it. A dataset's or memory's grants are also listed and given under `/rag/v1/datasets/{id}/grants` and `/rag/v1/memories/{id}/grants`. A `reader` reads and retrieves; an `editor` also changes content and settings; an `owner` also grants and deletes.

## Document access lists

A connector that reads permission metadata (SharePoint, OneDrive, Google Drive, Confluence, GitHub and others) gives each document the principals of its source. `IPrincipalDirectory` maps them to the identity provider's subjects and groups; the default passes them through, so they match where the source's names equal the provider's (an e-mail address as subject, for example). A sync run counts the principals that mapped to nobody (`unmapped`). The document shows its list as `access` (`source`, `principals`, `unmapped`).

The list is applied inside the retrieval pipeline, at a step no strategy can skip, and in every tool and graph read: an entity's description, or a community report, is rebuilt from or limited to what the caller may read. A retrieval's response says whose access it applied (`identity`: the kind, the subject, and whether access lists were applied).

## Who am I

`GET /rag/v1/whoami` answers the caller's `tenant`, `kind`, `subject`, `groups`, `permissions` and `datasetScope`: the quickest check of what a credential is worth.

## Errors

| Code | Status | When |
|---|---|---|
| `access.unauthenticated` | 401 | No credential, or one that is not valid |
| `access.tenant_missing` | 401 | A token without a tenant |
| `access.forbidden` | 403 | An action the caller may not take on something it can see |
| `access.tenant_unknown`, `access.tenant_suspended` | 403 | — |
| `access.tenant_erasing` | 410 | The tenant is being erased |
| `not_found` | 404 | Also for a resource the caller may not read |

## Related

- [Administration](administration.md) · [Data sources](data-sources.md) · [Embedding Prism-RAG in a host](embedding-in-a-host.md) (a host's own authentication and authoriser) · [Security model](../architecture/security-model.md) · [Security hardening](../operate/security-hardening.md)
- Low-level design: [L09, access and security](../../../design/low-level-design/L09-access-and-security.md)
