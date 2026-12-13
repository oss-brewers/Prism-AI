# Workspaces and accounts

**Level:** Beginner → Advanced · **Status:** Partly available — local accounts, bootstrap, workspaces, members, invitations, roles and API keys are available now (Phase 1, awaiting review); embed tokens exist in the platform but have no API route until publishing arrives with WP-6.11 (release R3); external sign-in, account deletion and the uploader rule arrive with WP-9.1 (R3); two-step verification (authenticator apps, passkeys, recovery codes, workspaces that require it) and provisioning over SCIM with WP-10.1 (R5, in review)

## In short

Everyone who uses Prism-RAG has an **account** and signs in with an email address and a password. Work happens inside **workspaces**: a workspace is a shared space with its own members, and everything you create later (datasets, assistants, agents) belongs to one workspace. Every user gets a personal workspace and can be invited into others. Programs talk to Prism-RAG with **API keys**, and public web pages that embed an assistant use **embed tokens**.

## Key ideas

| Idea | What it means |
|---|---|
| **Account (user)** | A person, identified by an email address. Passwords are never stored, only a one-way hash of them. |
| **Platform administrator** | A user who administers the whole installation (runtime settings, audit log). The first one is created by **bootstrap**; there are no default accounts. |
| **Workspace** | The boundary of everything: members, and later datasets, assistants, agents, memories, model configuration and usage. Data of one workspace is never visible from another. See the [glossary](../reference/glossary.md). |
| **Personal workspace** | The workspace every user receives at registration, named `Personal` until renamed. You own it. |
| **Role** | What a member may do in a workspace: **Owner**, **Admin**, **Editor** or **Viewer**. A workspace has exactly one owner. |
| **Invitation** | An offer, sent by email, to join a workspace with a role. It grants nothing until the invited person accepts it. |
| **Sharing scope** | A setting on shareable resources (datasets, agents, pipelines, memories, search apps): **Private** (only the creator) or **Workspace** (all members, by role). The rule is enforced today; the resources that carry it arrive in later phases. |
| **API key** | A secret string a program sends instead of a password. It belongs to one user in one workspace, carries **scopes** that limit what it may do, and can expire. |
| **Embed token** | A signed, expiring token that opens exactly one published assistant, agent or search app, and only from web pages on origins you list. |
| **Session** | What a browser holds after signing in: a cookie named `__Host-prismrag_session` (`prismrag_session` where the deployment allows plain HTTP) that carries only a random key; the session itself is kept on the server, so signing out ends it at once. |

```mermaid
flowchart LR
    U[User] -- member with a role --> W1[Personal workspace]
    U -- member with a role --> W2[Team workspace]
    W2 --> D[Datasets, assistants, agents...<br/>later phases]
    U -- creates --> K[API key<br/>bound to one workspace]
    K -. acts with the user's role .-> W2
```

## Getting started on a new installation

A fresh installation has **no account at all**. While no user exists, the API host writes a warning to its log with a one-time **bootstrap code**:

```text
No user exists yet. Create the first administrator with the bootstrap code <code> at POST /api/v1/auth/bootstrap. The code works once.
```

Create the first platform administrator in one of three ways:

1. **In the browser**: open the web client's `/bootstrap` page, enter the code, your email, name and password.
2. **With the CLI**:

   ```powershell
   prismrag admin bootstrap --server https://rag.example.com --code <code> --email admin@example.com --display-name "Admin"
   ```

   The password is asked for, or read from standard input with `--password-stdin`.
3. **With the API**: `POST /api/v1/auth/bootstrap` with `{ "code", "email", "password", "displayName" }`. It answers `201 Created`.

The code is used only once every other field is valid, so a mistyped name does not waste it. Once any user exists, bootstrap answers `auth.bootstrap_unavailable`. For automated installs an operator can fix the code in advance with `PrismRag:Identity:BootstrapCode` instead of reading it from the log.

The administrator gets a personal workspace like every other user.

## Accounts and signing in

### Registration

Whether people can create their own accounts is set by `PrismRag:Identity:Registration`:

| Mode | Who can register |
|---|---|
| `Closed` (default) | Nobody. Accounts come from bootstrap and from platform administrators (the admin console's **Users** page). |
| `Open` | Anyone with an email address. |
| `InvitationOnly` | Only people holding a pending invitation to a workspace for their own address; the registration request carries the invitation token. |

Registration answers `202 Accepted` whether the address is new or already taken, so that the answer reveals nothing about who has an account; the owner of a taken address is emailed instead. A closed registration answers `auth.registration_closed`.

### Signing in and out

- **Browser**: the `/sign-in` page. A session lasts **8 hours** from your last request and at most **7 days** in total.
- **CLI**: `prismrag auth login --server https://rag.example.com --email you@example.com` (the password is asked for, or read with `--password-stdin`; an account with a second factor is then asked for the authenticator app's code or a recovery code, or takes it from `--code`). `prismrag auth status` shows who you are; `prismrag auth logout` ends the session.
- **API**: see [Signing in from a script](#signing-in-from-a-script) below.

A failed sign-in always answers the same error, `auth.invalid_credentials`, whatever the reason.

### Signing in through another provider

An operator can offer sign-in through Microsoft Entra ID, Google, GitHub or any OpenID Connect provider ([configuration](../operate/configuration.md#identity-prismragidentity)). The sign-in page then shows a **Continue with …** button for each; the provider signs you in and sends you back where you were going. The first time, Prism-RAG opens an account for the address the provider vouches for, or links the provider to the account that already has that address; after that, the provider's own id for you signs you in, even if your address there changes. An address the provider does not say it verified opens and links nothing (`auth.external_email_unverified`). An account opened this way has no password; its address counts as confirmed. After **5** failed attempts the account is locked for **15 minutes**. The authentication routes also allow at most **10 requests a minute** from one client address.

Outside a development environment every credential must travel over HTTPS; a request over plain HTTP is refused with `auth.https_required`.

### Two-step verification

A **second factor** keeps an account safe when its password is guessed or stolen (FR-ID-005). Set one up on your **Profile** page, under *Two-step verification*:

- **Authenticator app** (TOTP, RFC 6238): *Set up an authenticator app* shows a secret and an `otpauth://` setup link. Type the secret into the app (Microsoft Authenticator, Google Authenticator, 1Password, Bitwarden and the like), or open the link on the device that has it, then type the six-digit code the app shows. A code works for about 90 seconds (the current 30-second step and one either side, for clocks that drift) and only once. The profile shows the secret as text; a QR code is not drawn yet.
- **Passkey** (WebAuthn): *Add a passkey* asks the browser to make one on this device or a security key. Passkeys are registered and checked by ASP.NET Core Identity's passkey support; only the public key is kept. A passkey is a second factor after the password here; signing in with a passkey alone is not offered.
- **Recovery codes**: setting up your first second factor shows **ten recovery codes**, once. Each signs you in once if you lose your second factor; keep them somewhere safe. *Make new recovery codes* replaces them all.

Setting up your **first** second factor ends every other session of yours; the session you set it up in carries on with the second factor recorded. From then on, signing in takes two steps: the password (or an external provider), then the code, a recovery code or the passkey on the same page. Removing your last second factor removes the recovery codes too, and signing in takes the password alone again. A wrong code counts as a failed sign-in towards the lockout (**5** failures lock the account for **15 minutes**). If you lose every second factor and every recovery code, a platform administrator can reset them (the admin console's **Users** page, *Reset two-step verification*).

The authenticator app's secret is kept in the platform's secret store; the account's row keeps only the store's reference, the hashes of the unused recovery codes and the last code's time step.

### Workspaces that require a second factor

A workspace's **owner** can require a second factor of its members (the **Members** page, *Require two-step verification*; `PUT /api/v1/workspaces/{workspaceId}/mfa-policy`). The owner needs a second factor first (`workspace.mfa_enrol_first`), and a personal workspace cannot require one (`workspace.personal_fixed`). Once required:

- A member **without a second factor is blocked**: every request in the workspace — named in `X-Workspace-Id` or in the route — is answered **403 `workspace.mfa_required`**. The member stays a member and still sees the workspace in their list (with `requireMfa: true`), and the web client says why it is closed and links to the profile. Their own profile, signing out and other workspaces are not affected.
- A session opened **without** the second factor (before the member set one up) is blocked the same way until the member signs in again with it.
- An **API key** is blocked while its owner has no second factor; once they set one up, the key works again.
- Setting up a second factor lets the member in at once, on every host (the decision is cached for at most a minute and evicted on every change).

### Passwords

| Rule | Value |
|---|---|
| Minimum length | 12 characters (`PrismRag:Identity:MinimumPasswordLength`) |
| Maximum length | 128 characters |
| Other | Must not be the email address |

- **Change** your password: `POST /api/v1/me/password` with the current and new password.
- **Forgotten password**: the `/forgot-password` page (or `POST /api/v1/auth/password/reset-request`) emails a single-use link valid for **60 minutes**; the `/reset-password` page (or `POST /api/v1/auth/password/reset`) sets the new password. A reset ends your existing sessions.
- **Email confirmation**: a single-use link valid for **24 hours**, which opens the `/confirm-email` page (or `POST /api/v1/auth/email/confirm`). When SMTP is configured, an account signs in only once its address is confirmed: the right password with an unconfirmed address answers `auth.email_unconfirmed`, and the sign-in page then offers a new link (`POST /api/v1/auth/email/resend`, answered alike whether or not the account exists).

Emails are sent only when SMTP is configured (`PrismRag:Identity:Smtp:*`, see the [reference](#configuration)). Without SMTP no email leaves the installation.

### Your profile

The **Profile** page (or `GET` and `PATCH /api/v1/me`) shows and changes:

| Field | Values |
|---|---|
| `displayName` | 1 to 100 characters |
| `locale` | A language and region such as `en-GB` |
| `timeZone` | An IANA time zone such as `Europe/London` |
| `theme` | `system`, `light` or `dark` |

The profile also reports `emailConfirmed` and `isPlatformAdmin`. The avatar of FR-ID-041 (up to 4 MB) is not part of the profile yet.

### Language, region and time zone

The web client speaks **English, German, French, Spanish and Arabic** (FR-ADM-013); Arabic is laid out right to left. The German, French, Spanish and Arabic texts were written by the project and await review by native speakers.

| You choose | On the Profile page | What it changes |
|---|---|---|
| **Language and region** (`locale`) | Each language listed in its own name: British English, American English, Deutsch (Deutschland), Français (France), Español (España), العربية | The language of every page, and how dates and numbers are written: `en-GB` writes 7 Dec 2026, 14:05; `en-US` writes Dec 7, 2026, 2:05 PM |
| **Time zone** (`timeZone`) | An IANA name such as `Europe/London`; a new account starts at `UTC` | The zone every date and time is shown in |

The choice follows you to every browser you sign in from, and applies as soon as you save it. A locale of a language the client does not speak, such as `pt-BR` set through the API, shows English with that region's formats.

Before you sign in — on the sign-in page, a public chat page or an embedded widget — the page uses, in this order: the `locale` of its address (the widget passes its `data-locale`), the language this browser showed last, then the browser's own language.

The language also reaches the server: the client sends it as `Accept-Language`, so the **titles of error messages** and the **emails** the platform sends (confirming an address, resetting a password, an invitation) are in it. The detail of an error message is still in English. A client of your own gets the same by sending `Accept-Language`; without it, English.

What else the client does for accessibility, and the 20 screens it is checked on, is on [Accessibility and languages](../reference/accessibility.md).

## Workspaces

### Roles

| Action | Owner | Admin | Editor | Viewer |
|---|---|---|---|---|
| Use shared datasets, assistants, agents, search apps | ✔ | ✔ | ✔ | ✔ |
| Create resources; upload, parse, edit and delete documents and chunks in shared datasets | ✔ | ✔ | ✔ | — |
| Edit configuration of shared datasets, agents, pipelines, memories | ✔ | ✔ | ✔ | — |
| Delete a shared resource; change its sharing scope | ✔ | ✔ | own only | — |
| Manage model providers, default models, connectors, channels | ✔ | ✔ | — | — |
| Invite and remove members; change roles; rename the workspace | ✔ | ✔ | — | — |
| View usage and audit log | ✔ | ✔ | — | — |
| Delete or transfer the workspace | ✔ | — | — | — |

The role applies to the resources you made yourself too: a member demoted to Viewer can still read what they created but can no longer change it. A **Private** resource is invisible to everyone but its creator, whatever their role.

### Grants on a resource

Beyond its sharing scope, a dataset, agent, pipeline, memory or search app can be **granted** to a member of the workspace or to a group provisioned by your identity provider (FR-ID-024, WP-10.2), with a role: **Viewer** (read and use it), **Editor** (also change it and what is in it) or **Admin** (also delete it, change its sharing scope and manage its grants). A grant only adds: a Viewer granted *Editor* on a dataset edits that dataset, and a private dataset granted to a member is found and listed for them. A grant to a group reaches its members who belong to the workspace, and no one outside it. Whoever may change the resource's sharing scope manages its grants — in the web client, the **Grants** section of a dataset's settings; through the API, `GET` and `POST /api/v1/{datasets|agents|pipelines|memories|search-apps}/{id}/grants` (granting a principal again changes its role) and `DELETE …/grants/{grantId}`; `GET /api/v1/groups?search=` lists the groups.

### Documents restricted at their source

A document a connector brought in may carry who may read it at its source (see [Data sources](data-sources-and-channels.md#how-synchronisation-behaves)). Such a document is shown — in answers, searches, agent tools, the MCP server and the dataset's document list — only to the users and groups its source names, to the workspace's owners and admins, and to the dataset's owner. The documents list shows its access: *every reader of the dataset*, or *restricted at its source* with how many users and groups it names.

### Creating and switching workspaces

- **Create**: any signed-in user can create a workspace and becomes its owner (`POST /api/v1/workspaces` with `{ "name" }`, 1 to 100 characters).
- **List**: `GET /api/v1/workspaces` lists the workspaces you belong to, your personal one first, each with your role. In the CLI: `prismrag workspace list`.
- **Switch**: in the web client, use the workspace switcher in the navigation. In the CLI, `prismrag workspace use <id or name>` (or `personal`) makes later commands act in that workspace. In the API, send the workspace id in the `X-Workspace-Id` header; without the header a signed-in user acts in their personal workspace.

Naming a workspace you are not a member of answers `404`, never `403`, so that workspace ids reveal nothing.

### Members and invitations

The **Members** page lists members and pending invitations. Owners and admins can:

| Task | API |
|---|---|
| Invite someone by email, with role `admin`, `editor` (default) or `viewer` | `POST /api/v1/workspaces/{workspaceId}/invitations` with `{ "email", "role" }` |
| List invitations | `GET /api/v1/workspaces/{workspaceId}/invitations` |
| Revoke a pending invitation | `DELETE /api/v1/workspaces/{workspaceId}/invitations/{invitationId}` |
| Change a member's role | `PATCH /api/v1/workspaces/{workspaceId}/members/{userId}` with `{ "role" }` |
| Remove a member | `DELETE /api/v1/workspaces/{workspaceId}/members/{userId}` |

Every member can list members (`GET .../members`) and leave (`POST /api/v1/workspaces/{workspaceId}/leave`).

How an invitation travels:

1. The inviter creates it. If the installation sends email, the link goes only to the invited address. If it does not, the response carries a `link` that the inviter passes on.
2. The invitee opens the link (the web client's `/accept-invitation` page), signs in or registers with **that same address**, and accepts (`POST /api/v1/invitations/{token}/accept`) or declines (`POST /api/v1/invitations/{token}/decline`).
3. Acceptance makes them a member with the invited role. An invitation is valid for **7 days**; inviting the same address again revokes the older invitation, so only the newest link works.

Invitation states: `pending`, `accepted`, `declined`, `revoked`, `expired`.

Membership changes take effect with the very next request on every host: a removed member is refused at once, even though memberships are cached for up to a minute.

### Ownership, transfer and deletion

- The **owner** cannot be removed, cannot leave and cannot have their role changed. To step down, transfer the workspace: `POST /api/v1/workspaces/{workspaceId}/transfer` with `{ "userId" }` makes another member the owner, and the previous owner becomes an admin.
- **Delete** a workspace (owner only): `DELETE /api/v1/workspaces/{workspaceId}` answers `202 Accepted`. Members and invitations end at once; a background job then removes the workspace's index records, files and rows, and records `workspace.deletion_completed` in the audit log. The audit log keeps its records of the workspace for its retention period.
- A **personal** workspace cannot be transferred, and can be deleted only when its owner has another workspace.

### Deleting your account

The **Profile** page, or `DELETE /api/v1/me` with `{ "email", "password" }` (your address typed again, and your password if you have one), deletes your account. Workspaces you own besides your personal one must be transferred or deleted first; until then the deletion answers `account.owns_workspaces` and names them. You are signed out at once and nothing can sign in as you; in the background your personal workspace is deleted, you leave every other workspace, your keys, sessions and conversations are removed, and your name and address are erased from what stays in shared workspaces, which keeps your id as its author. Your address can then register again, as a new account.

### Documents you uploaded

If you lose access to a dataset, because you left its workspace or it became private to someone else, you keep read, rename and delete rights on the documents you uploaded to it, by their id: `GET`, `PATCH` and `DELETE /api/v1/documents/{documentId}`. You see nothing else of the dataset.

## API keys

An API key lets a program act as you in one workspace, with no more rights than your role there, and only within its scopes.

### Creating, listing and revoking keys

Keys are managed **from a signed-in session only**, never with another key, so a leaked key cannot create more keys. Each user sees and revokes only their own keys, in the current workspace.

| Where | Create | List | Revoke |
|---|---|---|---|
| Web client | **API keys** page | **API keys** page | **API keys** page |
| CLI | `prismrag key create --name ci-pipeline --scope datasets:read --scope chat:use [--expires 2027-01-31]` | `prismrag key list` | `prismrag key revoke <id> [--yes]` |
| API | `POST /api/v1/api-keys` | `GET /api/v1/api-keys` | `DELETE /api/v1/api-keys/{keyId}` |

The full key is shown **once**, in the create response. Copy it then: the database keeps only a short prefix and a hash of the secret, so nobody can show it again. A revoked key stops working with the next request.

### Scopes

| Scope | Allows |
|---|---|
| `datasets:read` | Reading datasets and searching them |
| `datasets:write` | Changing datasets and documents; implies `datasets:read` |
| `chat:use` | Using chat assistants |
| `agents:run` | Running agents |
| `admin` | Everything the owner's role allows, including routes that name no scope |

A route that names no scope accepts only keys with `admin`; every route available today names none. The scopes for datasets, chat and agents come into use as those features arrive. A key can also carry a **resource scope**, a list of `kind:id` entries; such a key sees nothing outside that list. The resource scope can be set through the API (`resourceScope`); the CLI has no option for it yet.

### Using a key

Send it as a bearer token:

```bash
curl -H "Authorization: Bearer prismrag_<prefix>_<secret>" https://rag.example.com/api/v1/me
```

A key belongs to its workspace: requests with it act there, and an `X-Workspace-Id` header naming another workspace is refused (`workspace.mismatch`). A key stops working when its owner leaves the workspace. Requests with a key need no anti-forgery token.

Key errors: `auth.key_invalid` (malformed, unknown, wrong secret, or the owner is no longer a member), `auth.key_revoked`, `auth.key_expired` (all `401`), and `auth.session_required` (`403`) when a key tries to manage keys.

## Embed tokens

*Partly available: the token, its storage and its validation exist; the routes that issue tokens and the public routes that accept them arrive with publishing — WP-6.11 for agents and WP-6.14 for assistants (release R3), WP-7.9 for search apps (R4).*

An embed token is designed for a public web page that shows one of your assistants, agents or search apps. As built:

- It is issued by an editor or above for one resource of kind `assistant`, `agent` or `search_app`, with a list of **allowed origins** (such as `https://example.com`, scheme and host only) and an expiry in the future.
- It is shown once; only its hash is stored. It is sealed by the host's Data Protection keys, so a tampered token opens nothing.
- It is accepted only by the public routes under `/api/v1/public/*`, only for its own resource, and only from a request whose `Origin` is one of its allowed origins. Anything else answers `auth.embed_token_invalid`.
- The public routes allow **30 requests a minute** per token and client address (`ratelimit.public_embed_per_minute`).

See [Chat assistants](chat-assistants.md) and [APIs, SDKs and the CLI](apis-sdks-and-cli.md) for the publishing features that will use them.

## Signing in from a script

A browser session needs an anti-forgery token on every state-changing request, sign-in included. A script with `curl` and a cookie jar:

```bash
BASE=https://rag.example.com
# 1. Fetch the anti-forgery token (also sets its cookie).
TOKEN=$(curl -s -c jar -b jar $BASE/api/v1/auth/antiforgery | jq -r .token)
# 2. Sign in.
curl -s -c jar -b jar -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"email":"you@example.com","password":"..."}' $BASE/api/v1/auth/sign-in
# 3. The token belongs to the session it was issued in: fetch a new one after signing in.
TOKEN=$(curl -s -c jar -b jar $BASE/api/v1/auth/antiforgery | jq -r .token)
curl -s -c jar -b jar -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"name":"Research"}' $BASE/api/v1/workspaces
```

An account with a second factor answers the sign-in with `401 auth.second_factor_required` and a short-lived cookie; finish with the code (same jar, a fresh anti-forgery token is not needed until after it):

```bash
curl -s -c jar -b jar -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"method":"totp","code":"123456"}' $BASE/api/v1/auth/second-factor
```

For programs, prefer an API key: no cookies, no anti-forgery token. The [client libraries](apis-sdks-and-cli.md#client-libraries) handle both for you.

## Designed, not yet built

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| Private assistants and conversations | Assistants and their conversations are private to their creator unless shared (FR-ID-023) | WP-4.6, WP-4.7 (R1) |
| OAuth access tokens for programs | JWT bearer tokens from a configured authority, mapped to a user by subject, workspace from `X-Workspace-Id` | Design 07 §2; not assigned to a work package in the traceability matrix |

## Reference

### Endpoints available now

| Method and path | Who | Purpose |
|---|---|---|
| `GET /api/v1/auth/antiforgery` | Anyone | Anti-forgery token and the header to send it in (`X-CSRF-TOKEN`) |
| `POST /api/v1/auth/sign-in` | Anyone | Sign in; `204` and the session cookie |
| `POST /api/v1/auth/sign-out` | Anyone | End the session; `204` |
| `POST /api/v1/auth/register` | Anyone, by registration mode | `202` |
| `POST /api/v1/auth/password/reset-request` | Anyone | `202` |
| `POST /api/v1/auth/password/reset` | Holder of a reset token | `204` |
| `POST /api/v1/auth/email/confirm` | Holder of a confirmation token | `204` |
| `POST /api/v1/auth/email/resend` | Anyone | `202` |
| `GET /api/v1/auth/external` | Anyone | The external providers offered |
| `GET /api/v1/auth/external/{provider}/start`, `…/callback` | Anyone, in a browser | Sign in through a provider; `302` |
| `POST /api/v1/auth/bootstrap` | Holder of the bootstrap code, while no user exists | `201` |
| `GET`, `PATCH /api/v1/me` | Signed in | Profile |
| `POST /api/v1/me/password` | Signed in | Change password; `204` |
| `DELETE /api/v1/me` | Signed in | Delete the account; `202` |
| `GET /api/v1/me/mfa` | Signed in | Your second factors |
| `POST /api/v1/me/mfa/totp`, `POST …/totp/confirm`, `DELETE …/totp` | Signed in | Set up an authenticator app (secret and `otpauth://` link), confirm it with a code (the recovery codes the first time), remove it |
| `POST /api/v1/me/mfa/recovery-codes` | Signed in, with a second factor | New recovery codes |
| `POST /api/v1/me/mfa/passkeys/options`, `POST /api/v1/me/mfa/passkeys`, `DELETE /api/v1/me/mfa/passkeys/{passkeyId}` | Signed in | WebAuthn creation options, register the browser's credential, remove a passkey |
| `GET`, `POST /api/v1/auth/second-factor` | A sign-in waiting for its second factor | The methods it can be finished with; finish with `{"method":"totp"\|"recovery_code","code":…}`; `204` and the session cookie |
| `POST /api/v1/auth/second-factor/passkey/options`, `POST /api/v1/auth/second-factor/passkey` | A sign-in waiting for its second factor | WebAuthn request options; finish with the browser's assertion |
| `PUT /api/v1/workspaces/{workspaceId}/mfa-policy` | Owner, with a second factor | Require a second factor of the members, or no longer |
| `GET`, `PATCH`, `DELETE /api/v1/documents/{documentId}` | A member who may read or edit the dataset, or the document's uploader | One document by its id |
| `GET`, `POST /api/v1/workspaces` | Signed in | List, create |
| `GET /api/v1/workspaces/{workspaceId}` | Member | Read |
| `PATCH /api/v1/workspaces/{workspaceId}` | Owner, admin | Rename |
| `DELETE /api/v1/workspaces/{workspaceId}` | Owner | Delete; `202` |
| `POST /api/v1/workspaces/{workspaceId}/transfer` | Owner | Transfer ownership |
| `POST /api/v1/workspaces/{workspaceId}/leave` | Member (not the owner) | Leave |
| `GET /api/v1/workspaces/{workspaceId}/members` | Member | List members |
| `PATCH`, `DELETE /api/v1/workspaces/{workspaceId}/members/{userId}` | Owner, admin | Change role, remove |
| `GET`, `POST /api/v1/workspaces/{workspaceId}/invitations` | Owner, admin | List, invite |
| `DELETE /api/v1/workspaces/{workspaceId}/invitations/{invitationId}` | Owner, admin | Revoke |
| `POST /api/v1/invitations/{token}/accept`, `/decline` | The invited user, signed in | Accept, decline |
| `GET`, `POST /api/v1/api-keys`; `DELETE /api/v1/api-keys/{keyId}` | Signed in with a session | Own keys in the current workspace |

`POST /api/v1/workspaces` accepts an `Idempotency-Key` header (see [API conventions](apis-sdks-and-cli.md#rest-api-conventions)). The exact schemas are in [`openapi/v1.json`](../../openapi/v1.json).

### Audited actions

Each of these writes one record to the [audit log](administration.md#audit-log), with its actor, target and outcome: `auth.sign_in`, `auth.external_sign_in` (a refused one with the reason's code), `auth.sign_out`, `auth.password_reset`, `auth.password_change`, `auth.bootstrap`, `workspace.create`, `workspace.rename`, `workspace.delete`, `workspace.transfer`, `workspace.member_leave`, `workspace.member_role_change`, `workspace.member_remove`, `workspace.member_invite`, `workspace.invitation_revoke`, `workspace.invitation_accept`, `workspace.invitation_decline`, `api_key.create`, `api_key.revoke`, `account.delete`, `auth.second_factor`, `mfa.totp_enable`, `mfa.totp_disable`, `mfa.passkey_register`, `mfa.passkey_remove`, `mfa.recovery_codes_regenerate`, `workspace.mfa_policy_change`, and a change of a resource's sharing scope as `<kind>.sharing_change` (for example `dataset.sharing_change`). The deletion jobs record `workspace.deletion_completed` and `account.deletion_completed` when they finish.

### Error codes

| Code | Status | Meaning |
|---|---|---|
| `auth.invalid_credentials` | 401 | Sign-in failed, for whatever reason |
| `auth.registration_closed` | 403 | Self-registration is not open |
| `auth.bootstrap_unavailable` | 409 | A user already exists |
| `auth.bootstrap_code_invalid` | 401 | Wrong bootstrap code |
| `auth.token_invalid` | 400 | An emailed link is unknown, used or expired |
| `auth.required` | 401 | Sign in first |
| `auth.https_required` | 400 | A credential over plain HTTP outside development |
| `auth.antiforgery_failed` | 400 | Missing or invalid `X-CSRF-TOKEN` |
| `user.password_mismatch` | 400 | The current password is wrong |
| `auth.email_unconfirmed` | 403 | Confirm the address first (only when SMTP is configured) |
| `auth.external_provider_unknown` | 404 | The provider is not offered |
| `auth.external_state_invalid`, `auth.external_email_unverified`, `auth.external_failed` | — | Sent back to `/sign-in?error=` by a sign-in through a provider: it did not start in this browser or took too long; no verified address; the provider refused or its answer could not be checked |
| `account.owns_workspaces` | 409 | Transfer or delete the workspaces you own first |
| `account.deletion_unconfirmed` | 400 | The address or password typed to confirm a deletion is wrong |
| `workspace.required`, `workspace.not_found`, `workspace.forbidden` | 400, 404, 403 | No workspace named; not a member or no such workspace; role too low |
| `workspace.owner_fixed`, `workspace.personal_fixed` | 409 | Owner or personal-workspace rules |
| `workspace.member_not_found`, `workspace.already_member` | 404, 409 | Membership |
| `workspace.invalid`, `workspace.unauthenticated`, `workspace.mismatch`, `workspace.not_member` | 400, 401, 403, 404 | `X-Workspace-Id` problems: not an id; nobody signed in; the key belongs to another workspace; not a member |
| `invitation.not_found`, `invitation.expired`, `invitation.other_address` | 404, 409, 403 | Invitation problems |
| `auth.key_invalid`, `auth.key_revoked`, `auth.key_expired` | 401 | API key problems |
| `auth.session_required` | 403 | Keys are managed from a session |
| `api_key.not_found` | 404 | No such key of yours |
| `auth.embed_token_invalid` | 401 | Embed token refused |
| `permission.forbidden`, `resource.not_found` | 403, 404 | The authorization service's two refusals |
| `auth.second_factor_required` | 401 | The password was right; finish at `/api/v1/auth/second-factor` |
| `auth.second_factor_expired` | 401 | No sign-in waits for a second factor in this browser, or it waited more than 5 minutes |
| `auth.second_factor_invalid` | 401 | The code or passkey is wrong, used already, or the account cannot sign in now |
| `mfa.code_invalid`, `mfa.not_started`, `mfa.not_enrolled` | 400, 409, 409 | Setting up an authenticator app: wrong code; nothing being set up; new recovery codes need a second factor |
| `mfa.passkey_invalid`, `mfa.passkey_not_found` | 400, 404 | The browser's passkey did not check out (origin, relying party, challenge); no such passkey of yours |
| `workspace.mfa_required` | 403 | The workspace requires a second factor you do not have, or that this session was not opened with |
| `workspace.mfa_enrol_first` | 409 | Set up your own second factor before requiring one |

The status of each code comes from its error kind (design 07 §1.3); where this table and [`openapi/v1.json`](../../openapi/v1.json) differ, the description is right.

### Configuration

Options of the Identity module, under `PrismRag:Identity` (environment variables use `__`, for example `PrismRag__Identity__Registration=Open`). Durations use the .NET `TimeSpan` format.

| Key | Default | Meaning |
|---|---|---|
| `Registration` | `Closed` | `Closed`, `Open` or `InvitationOnly` |
| `MaximumFailedSignIns` | `5` | Failed sign-ins before lockout |
| `LockoutDuration` | `00:15:00` | Lockout length |
| `SessionSlidingExpiration` | `08:00:00` | Session lifetime after the last request |
| `SessionAbsoluteExpiration` | `7.00:00:00` | Longest session |
| `PasswordResetLifetime` | `01:00:00` | Reset link lifetime |
| `EmailConfirmationLifetime` | `1.00:00:00` | Confirmation link lifetime |
| `InvitationLifetime` | `7.00:00:00` | Invitation lifetime |
| `MinimumPasswordLength` | `12` | Shortest password |
| `PublicBaseUrl` | — | Address of the web client, used in email links, such as `https://rag.example.com` |
| `BootstrapCode` | — (generated) | A fixed bootstrap code for automated installs |
| `Smtp:Host` | — | SMTP server; without it no email is sent |
| `Smtp:Port` | `587` | |
| `Smtp:EnableSsl` | `true` | |
| `Smtp:From`, `Smtp:UserName`, `Smtp:Password` | — | Sender and credentials |

Runtime settings that affect accounts (changed without restart, see [Administration](administration.md#runtime-settings)): `ratelimit.authentication_per_minute` (default 10).

### Credential formats and storage

| Credential | Format | Stored as |
|---|---|---|
| Password | — | Argon2id hash (19 MiB, two passes, one lane, a random 16-byte salt per password) in the PHC string format `$argon2id$v=19$m=…,t=…,p=…$<salt>$<hash>`, upgraded at the next sign-in when the cost rises |
| Session | Cookie `__Host-prismrag_session` (`prismrag_session` where plain HTTP is allowed) holding a random key | SHA-256 of the key, beside the server-side session record |
| API key | `prismrag_<prefix>_<secret>`: an 8-character letters-and-digits prefix and a 43-character base64url secret (32 random bytes) | Prefix and SHA-256 of the secret, compared in constant time; last use written at most once a minute; name up to 100 characters |
| Embed token | Sealed by ASP.NET Core Data Protection | SHA-256 of the token, with its resource, allowed origins and expiry |
| Emailed tokens, invitation tokens | Random | SHA-256 |

Before release 1.0 passwords were hashed with PBKDF2, which is not memory-hard as FR-ID-002 asks. Such a hash still verifies, and the next successful sign-in replaces it with an Argon2id one; so does a sign-in with an Argon2id hash of a lower cost than the current one.

### How a request finds its workspace

1. If the credential is bound to a workspace (an API key), that workspace; a header naming another is refused.
2. Otherwise the `X-Workspace-Id` header, after checking membership (`404` for a non-member).
3. Otherwise, for a signed-in user, their personal workspace.
4. Otherwise no workspace: the request sees no workspace's data.

Isolation is enforced twice: by the application, and by PostgreSQL row-level security on every table with a `workspace_id`. See [Security model](../architecture/security-model.md).

## Related

- [APIs, SDKs and the CLI](apis-sdks-and-cli.md) · [Administration](administration.md) · [Glossary](../reference/glossary.md) · [Security model](../architecture/security-model.md) · [Security hardening](../operate/security-hardening.md)
- Requirements: [FR-ID](../../../product/02-functional-requirements.md#1-identity-and-workspaces-fr-id), [role matrix](../../../product/02-functional-requirements.md#11-role-matrix)
- Design: [authentication](../../../design/07-api-security-operations.md#2-authentication), [authorization](../../../design/07-api-security-operations.md#3-authorization)
- Work packages: [Phase 1](../../../implementation/02-phase-1-platform-core.md) (WP-1.7 to WP-1.10), [status](../../../implementation/STATUS.md)
- Code: [Identity module](../../src/Modules/Identity/)
