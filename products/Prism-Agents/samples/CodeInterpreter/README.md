# Code interpreter

The agent has the code tool, `execute_code`, which runs a program in a sandbox of the tenant and the session
([design 10, section 11](../../../../design/Prism-Agents/design/10-sandbox-and-files.md); SBX-12). The application stores `sales.csv` as a file
of the session; the model's program reads it and writes `chart.svg`; the runtime copies what the program left back as files of the run.

- **Needs:** nothing for the default run: the testing package's fake provider takes the sandbox's place (`StandIn.cs`). It runs no code: it
  interprets a script of directives and copies files in and out as a real provider does.
- **Run:** `dotnet run --project samples/CodeInterpreter`
- **Real Python:** `dotnet run --project samples/CodeInterpreter -- --container` uses the container provider: Docker or Podman, and its pinned
  Python image (`ContainerSandboxOptions.DefaultPythonImage`). The program uses the standard library alone, since the sandbox has no network.
  A real model (`Prism:Gateway:Secrets:anthropic`) writes Python, so use `--container` with one.
