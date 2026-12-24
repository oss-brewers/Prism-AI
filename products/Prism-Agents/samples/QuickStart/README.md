# Quick start

An agent with one tool in a console program, in memory, on one model from Prism Gateway, in fewer than 20 lines of application code (DX-3;
[design 01, section 6](../../../../design/Prism-Agents/design/01-solution-structure-and-conventions.md)). The walk-through is
[the quick start](../../docs/getting-started/quick-start.md).

- **Needs:** the .NET 11 SDK. Nothing else: no database, no service, no key.
- **Run:** `dotnet run --project samples/QuickStart` prints `The weather in Pune: Sunny in Pune.`
- **A real model:** set `Prism:Gateway:Secrets:anthropic` (user secrets or `Prism__Gateway__Secrets__anthropic`), then run again.

With no key, `OfflineScript.cs` gives the scripted model its answers: a call of `weather`, then an answer with what the tool returned.
