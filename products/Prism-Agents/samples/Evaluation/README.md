# Evaluation

The support agent's evaluation set (`cases.json`) runs against the agent as the application composes it, each case a run; the built-in
evaluators score the end, the tools called and their order, the output and the budget; the report is compared with the committed baseline
(`baseline.json`), and a regression fails ([design 13, section 7](../../../../design/Prism-Agents/design/13-test-strategy-and-quality-gates.md);
EVL-3). A pipeline does the same with `prism-agents eval --fail-under`.

- **Needs:** nothing: the testing package's host, whose scripted model answers each case in order.
- **Run:** `dotnet run --project samples/Evaluation` prints each case's metrics, the score and the comparison; it exits 1 on a regression.
- **A new baseline:** run it from this folder with `-- --update-baseline`.

Against a real model, a pipeline records a cassette once (`AgentTestHost.WithCassette(path, CassetteMode.Record)`) and replays it offline on
every pull request.
