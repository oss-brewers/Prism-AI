# The administrators' guide

For workspace administrators and owners: who belongs to a workspace and what they may do, what the workspace's designs may use, what it may spend, and how long it keeps what it leaves behind. Everything here is under **Settings** in the browser, and under `/api/v1/workspaces/{workspace}` in [the API](../reference/api.md). The deployment's operator sets the ceilings this guide works within; see [the operators' guide](../operators/README.md).

## Contents

- [Members and roles](#members-and-roles)
- [Groups and grants](#groups-and-grants)
- [Policy](#policy)
- [The catalogue](#the-catalogue)
- [Secrets and credentials](#secrets-and-credentials)
- [Keys and embed tokens](#keys-and-embed-tokens)
- [Quotas and usage](#quotas-and-usage)
- [Retention and privacy](#retention-and-privacy)
- [The audit trail](#the-audit-trail)
- [Moving a workspace](#moving-a-workspace)

## Members and roles

A member holds one role in the workspace. Each role can do what the one before it can, and more.

| Role | Can |
|---|---|
| `viewer` | Read and use what is shared: open designs read-only, use apps, see runs they may see |
| `builder` | Also make and change designs, catalogue items and apps, try and publish, decide their own tests' approvals when the policy lets them |
| `admin` | Also manage members, groups, grants, the policy, keys, quotas and retention |
| `owner` | Everything, including deleting the workspace. A workspace always keeps one owner (`studio.workspace.last_owner`) |

**Invite** a person by their email address with a role: they receive a link that is valid for seven days by default (`Prism:Studio:Identity:InvitationLifetime`) and become a member when they accept it signed in with that address. An invitation that expired, was revoked or was used answers `studio.invitation.invalid`: send a new one. Changing a member's role, or removing them, takes effect at their next request.

A workspace whose provisioning has not finished, or that an operator suspended, is read-only for its members and answers `studio.workspace.not_active` to a change.

## Groups and grants

**Groups** give a role to many people at once. A group is either one of the identity provider's (its members come with each person's sign-in or by SCIM provisioning) or one of Studio's own, whose members you set. A person's role is the highest of their own and their groups'.

A **grant** gives a person or a group a role on one resource only: a solution, a design or an app. Use it to let a viewer build in one solution, or to keep an app's settings to the people who own it. A grant never lowers what a person's workspace role allows.

## Policy

The workspace's policy decides what its designs may use. It can only narrow the deployment's policy, which the operator sets: a value above the deployment's ceiling is refused with `studio.policy.exceeds_deployment`, naming the rule, the value asked and the value allowed.

| Part | Decides |
|---|---|
| Models | The connections and models designs may choose |
| Tools | The highest risk of a tool (`ReadOnly`, `StateChanging`, `Destructive`), the tools allowed by name, the hosts a tool may reach, and the hosts of MCP servers |
| Sandbox | Whether sandboxes may be used, the least isolation, and the widest limits of processors, memory, time and output |
| Limits | The ceiling of an agent's or a flow's tokens, time and tool calls |
| Approvals | By a tool's risk: who must approve a call, how many approvers, how long they have and what happens when nobody decides |
| Context | Whether context layers may be used, and through which bindings |
| Publishing | Whether making a version live needs a second person's approval |
| Content | Whether runs may capture content for tracing, and whether tests obey the policy |

Before saving a stricter policy, **Preview** lists the apps whose live version it would refuse, with the findings over what each runs. A live version keeps running under the policy it was published with; its next publication is checked against the new one, and the validator's pass 6 (CNV-601 to CNV-608) says what no longer fits. Two administrators editing the policy at once cannot overwrite each other: the second save answers `studio.policy.version_changed`.

The policy reaches each component as its own settings; **Provisioning** shows whether each has the latest yet.

## The catalogue

The catalogue holds what designs use, kept once for the workspace. A design pins the version of each item it uses when it is published, so changing an item never changes a live version: publish again to take the change.

| Item | What to know |
|---|---|
| Models | Connections to providers with their credentials, routes with fallbacks, and the default route by kind. **Check** tests a connection without showing its credential |
| Tools | Registered from one HTTP request with placeholders, from an operation of an OpenAPI description, or from a source an extension brings. Each has a risk. **Test** tries it and shows at most 2,000 characters of the answer, never a secret |
| MCP servers | Registered at an address the outbound guard allows. A server offers nothing until you accept its list of tools; when the list changes, it is refused until you accept the new one (`studio.mcp.tools_changed`) |
| Skills | Imported from an archive or a folder, with versions and differences. A skill that runs scripts needs a sandbox |
| Prompts | Versions of a prompt's text, with the variables it declares |
| Guardrails | The workspace's choices from the guardrails the deployment offers, each with its settings |
| Sandbox profiles | The isolation and limits a sandbox gets, within the policy. **Probe** shows what the provider gives |
| Context bindings | Connections to Prism-RAG, at an address on the operator's list. **Check** tests one against Prism-RAG's health and version |

An item that a live version pins cannot be deleted (`studio.catalogue.in_use`, with the versions): publish those designs without it first. Disabling a tool or an MCP server stops new publications that name it.

## Secrets and credentials

A **secret** is a value a design refers to by name, such as a token a flow's HTTP request sends. A **tool credential** is a secret of a kind a tool reads (a bearer token, a key in a header, a user name and password). Their values go to the secret store when you set them and are never shown again, not to you, not in a run, not in an export. **Test** a credential through a tool that reads it: you see the outcome and the status, never the value.

## Keys and embed tokens

An **API key** lets a program call the workspace's API and its apps with `Authorization: Bearer <key>`. It acts with the role you give it. Its value is shown once, when it is made: keep it in the program's secret store. Revoke a key that leaked; a revoked key is refused at once.

An **embed token** opens one chat app from the pages of the origins you list, for visitors who are not members. Each visitor sees only their own conversations. The page loads the launcher script from `/api/v1/public/launcher.js`, with the integrity hash `/api/v1/public/launcher` gives.

## Quotas and usage

The operator sets each workspace's quota of tokens and cost. Within it, set the workspace's own cap under **Models**; a cap above the operator's is refused. When a quota is reached, the model's calls are refused with Prism Gateway's quota code until the period ends.

**Usage** shows the workspace's model usage from Prism Gateway's ledger, by day, model, connection, app, design and version; a cost that is not priced is shown as such rather than as zero. Export it as CSV with `format=csv`.

## Retention and privacy

**Retention** sets how many days the workspace keeps each thing it leaves behind, within the deployment's bounds: runs, sessions, transcripts, uploads, the draft's history, webhook calls and old versions. Versions that are live are always kept.

A **privacy request** exports or deletes one person's data across Studio and every component, as an operation you follow to its end. When a part cannot finish, the request says which, and can be retried.

## The audit trail

Every change in the workspace is recorded: who, what, on which resource, from which run, and when. The records form a chain: **Verify** checks that none was altered or removed over a period. **Export** writes the records of a period as a file, as an operation to follow.

## Moving a workspace

**Export** the workspace as a package: its solutions, its catalogue without any secret, its policy and its retention. **Import** it into another workspace, here or in another deployment: the designs arrive as drafts, and each secret and credential is set again by name. A single solution moves the same way; see [the builders' guide](../builders/README.md#a-delivery-pipeline).
