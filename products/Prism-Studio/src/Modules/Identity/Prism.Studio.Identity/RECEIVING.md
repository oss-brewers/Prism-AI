# Receiving: Prism.Studio.Identity

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Modules/Identity` (35 files, 10,300 lines) with its contracts and `PrismRag.Identity.Tests` |
| Moved by | Prism-RAG's work package C3.4 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T4.1; its workspace code goes on to `Prism.Studio.Workspaces` in T4.2 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (T4.1, 2026-12-26)

Received by copy, not by `git mv`, on the owner's instruction of 2026-12-26: Prism-RAG's Identity module at the monorepo's commit `39aec9bd`, which
Prism-RAG keeps until its C3.4 deletes it. Namespaces renamed (`PrismRag.Identity` to `Prism.Studio.Identity`), the building blocks pointed at
`Prism.Studio.Kernel` and `Prism.Studio.Infrastructure`, and the code adapted to Studio (STATUS, section 5, T4.1). What waits for T4.2 (workspaces,
members, invitations, user administration, account deletion, group roles) is in `Received/T4.2`; the grants and the permission service for T4.3
are in `Received/T4.3`; neither is compiled. The API keys and embed tokens, Studio's own since T4.7, and the knowledge bridge were not kept.

## User administration (2026-12-30)

The operator's user administration of `Received/T4.2` (`UserAdministration.cs`, `UserAdministrationEndpoints.cs`) is Studio's own now:
`Application/AccountAdministration.cs` and `Endpoints/AccountAdministrationEndpoints.cs` map `/api/v1/admin/users`. The received files stay
uncompiled, as a record: they read workspaces and memberships from the Identity context, which the Workspaces module keeps in Studio (it answers
`IAccountWorkspaces`), delete through a job Studio does not have (an account's deletion is announced by `identity.user_deleted`, as SCIM's), and
create accounts and set passwords, which an operator of Studio does not do. The received routes over workspaces are `AdminWorkspaces` in the
Workspaces module since T4.2.
