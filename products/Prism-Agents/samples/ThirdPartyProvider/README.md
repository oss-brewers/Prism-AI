# A third party's model provider

A provider is Prism Gateway's `IChatModelProvider`, registered on the gateway's builder with a connection; the agent names a model of that
connection and nothing else (MDL-3; [design 05](../../../../design/Prism-Agents/design/05-model-gateway.md)). Budgets, usage, retries and the
step journal work as they do for a vendor's model. `ParrotModelProvider.cs` repeats the last message and reports its tokens as words.

- **Needs:** nothing; the provider answers in process.
- **Run:** `dotnet run --project samples/ThirdPartyProvider` prints the answer and the model call the gateway reported.
