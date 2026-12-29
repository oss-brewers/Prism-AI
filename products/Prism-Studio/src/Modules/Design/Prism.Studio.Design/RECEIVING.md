# Receiving: Prism.Studio.Design

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the authoring half of `Modules/Agents`: agents with a draft and versions, the draft lock, the autosave route |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T5.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Agents`: the authoring half of the Agents module: the module's registration and options, agents with their canvas, versions, publishing, templates (with the twelve embedded agent templates), import and export, and the data lifecycle; the domain of agents; the agent and publishing routes; and the module's persistence (`AgentsInfrastructure.cs`, the one context of the whole module, which the Apps and Catalogue parts used too). Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Switched on by T5.6 (2026-12-27)

The module is written on Studio's own patterns (Npgsql through `StudioDataSource`, row-level security, `IPermissionService`), and takes the
moved code's shapes: a draft with its revision and lock, saved as it is edited, and the autosave route. The moved code, which is Prism-RAG's
EF Core persistence of agents, stays in `Received/` for T9.1, which reconciles it (its agents, versions, publishing, templates, import and
export) with the solutions and designs of `Designs/`. Its twelve agent templates are T12.2's gallery.
