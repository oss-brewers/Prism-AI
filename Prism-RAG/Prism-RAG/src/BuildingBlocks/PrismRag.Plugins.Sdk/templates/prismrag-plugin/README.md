# Company.Plugin

A Prism-RAG plugin, created from the `prismrag-plugin` template.

- `Company.Plugin/` holds the plugin: the entry point in `PluginEntry.cs` and the implementation of the port in `Implementation.cs`. Every member that still has to be written throws `NotImplementedException`.
- `Company.Plugin.Tests/` holds its tests. Where the port has a conformance kit, the test class derives it: the plugin is finished when the kit passes.

## Building and testing

```
dotnet build
dotnet test --project Company.Plugin.Tests
```

## Using it in a host

Compiled in: reference the project from the host and add its assembly name to the host's plugin list (`build/Plugins.props` in the Prism-RAG source tree). Loaded from disk: copy the build output into `<DynamicDirectory>/company.plugin/` with a `plugin.json` of `{"id":"company.plugin","assembly":"Company.Plugin.dll"}`, and put the SHA-256 of the assembly on the allow-list.

Then enable it:

```json
{ "PrismRag": { "Plugins": { "Load": { "Enabled": ["company.plugin"] } } } }
```