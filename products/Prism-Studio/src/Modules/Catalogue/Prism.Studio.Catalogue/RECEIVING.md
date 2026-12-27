# Receiving: Prism.Studio.Catalogue

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tool, MCP server and credential parts of `Modules/Agents`; what remains of `Modules/Models` (instances, defaults, groups, the playground, speech synthesis); `PrismRag.AI/Skills` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T2.3 switches the project on as new code; T8.1 to T8.4 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Agents`: the tool, credential, MCP server and skill-space parts of the Agents module (application, domain and routes); `Received/PrismRag.AI/Skills`: the skill source of `PrismRag.AI` (`FileManagerSkillsSource`). What remained of the Models module did not come: Prism-RAG's C2.3 deleted the module whole, since its instances, defaults, groups, playground and speech synthesis worked only through the provider plugins it deleted; model settings are Prism Gateway's. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted (T8.3, 2026-12-27)

The tool, credential and MCP server code left in `Received/PrismRag.Agents` is finished. The MCP server registry (`Application/McpServers.cs`) is rewritten to Studio's patterns as `Mcp/` (`McpServerStore`, `McpServerService`, `McpServerEndpoints`, `McpRefreshService`, `McpServerProjection`): servers over Streamable HTTP only, since Prism-Agents' tenant servers are; header values as secrets that the registration names; the tool list read through Prism-Agents' MCP client and accepted by an administrator. The stdio transport, the per-tool timeout and approval settings, the server-list import and export, and the Agent node's activation of MCP tools are not carried over: Prism-Agents' MCP client connects a run's tools (T2.4). The rest of `Application/Tools.cs` (the credential store, the tool catalogue and activator, the approval wrapper, the loop guard, the result policy) and `Endpoints/ToolEndpoints.cs` are deleted: T8.2's `Tools/` replaces the credentials and the tool list, and Prism-Agents' tool pipeline the activation, the approvals, the loop guard and the result limits. The moved registry tests (`Prism.Studio.Design.Tests/Received/PrismRag.Agents.Tests/McpServerTests.cs`) are adapted into `Prism.Studio.Catalogue.Tests` and `Prism.Studio.Server.Tests` and deleted. What remains in `Received/` is the skill code, T8.4's.
