# Multi-agent sample

Governed agents in the framework's own orchestrations (WP-7.4; [design 04, section 10.4](../../../../design/Prism-Agents/design/04-agent-runtime.md)).

- `AgentWorkflowBuilder.BuildSequential` and `BuildConcurrent` take each `PrismAgent` as they take any `AIAgent`: no adapter code.
- Each turn of each agent is a run of its own, journalled and limited on its own.
- `AgentWorkflowTree` gives the workflow's runs one budget: each run records the workflow as its parent and reserves from what the
  workflow has left.

The sample answers from the scripted model of `Prism.Agents.Testing`, so it runs with no model and no network:

```
dotnet run --project samples/MultiAgent
```
