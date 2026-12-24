using Prism.Agents.Hosting;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The context an instance of the run graph is started with (design 08, sections 3.2 and 3.4): the run's cursor, and nothing that is
/// content. Messages, tool results and counters live in the stores of Prism-Agents.</summary>
/// <param name="Cursor">Where the run starts: its first step.</param>
public sealed record AgentRunContext(RunCursor Cursor);
