# Samples

Each sample is a program that runs as it is: with no key it answers from Prism Gateway's scripted model, and it needs no network and no
service. Each README says what the sample needs for its real mode and how to run it. `build.ps1 test-samples` builds every sample and runs
each with the scripted model (`tests/Prism.Agents.SampleTests`); `build.ps1 test-samples -Integration` also runs the modes that need a
container engine or PostgreSQL.

| Sample | Shows | Real mode needs |
|---|---|---|
| [QuickStart](QuickStart) | An agent with one tool in a console program, in fewer than 20 lines ([the quick start](../docs/getting-started/quick-start.md)) | An Anthropic key |
| [Approvals](Approvals) | A tool that waits for a person's decision on the in-process host; approved and rejected | An Anthropic key |
| [DurableApprovals](DurableApprovals) | Approvals on Prism AI Workflow: the wait outlives its process, and a second process decides from the queue | PostgreSQL |
| [KnowledgeAgent](KnowledgeAgent) | Retrieval from Prism-RAG as the user, with sources and citations | A Prism-RAG workspace and a user's token |
| [CodeInterpreter](CodeInterpreter) | The code tool on the container provider: a file in, a chart out | Docker or Podman |
| [MultiAgent](MultiAgent) | Governed agents in the framework's sequential and concurrent workflows, under one budget | — |
| [ThirdPartyProvider](ThirdPartyProvider) | A third party's model provider registered with Prism Gateway, used with no change to the agent | — |
| [Server](Server) | The runtime's HTTP interface in an ASP.NET Core application, behind its authentication | An identity provider |
| [Evaluation](Evaluation) | An evaluation set scored by the built-in evaluators and compared with a baseline | — |

A key for every sample at once: `dotnet user-secrets --project samples/QuickStart set "Prism:Gateway:Secrets:anthropic" "<key>"` (the samples
share one store of user secrets), or the environment variable `Prism__Gateway__Secrets__anthropic`.

The samples use the in-memory stores, which are refused in production: `dotnet run` takes the development environment from each sample's
launch profile; run a built program with `DOTNET_ENVIRONMENT=Development`. `samples/Shared` holds what several samples compile in: the scripted
model's switch (`Offline.cs`) and a development authorizer (`ClaimsAuthorizer.cs`). Samples are not shipped packages.
