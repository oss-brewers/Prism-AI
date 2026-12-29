# A sample extension of Prism AI Studio

One package that adds one of each thing an extension adds most often (T12.2; STU-EXT-1, STU-EXT-2):

| What | Identifier | Does |
|---|---|---|
| A node type of a flow | `sample.word-count` | Counts the words of a text, and gives the count and the longest word |
| A tool source | `sample_reverse` | Makes tools that give a text back reversed; it offers one ready-made, `sample-reverse` |
| A guardrail | `sample.no-shouting` | Blocks a text written all in capitals, at the input and the output |

`SamplePlugin` registers the three through `StudioPluginBuilder`: `AddNode` (from `Prism.Studio.Nodes`), `AddToolSource` and `AddGuardrail`.

A deployment loads the package by naming its assembly in its configuration, by name when the host carries it, or by the path of its file:

```json
{ "Prism": { "Studio": { "Plugins": [ "/opt/prism-studio/plugins/Prism.Studio.Samples.Extension.dll" ] } } }
```

The node type then appears in the palette of a flow, the tool's ready-made entry in each workspace's catalogue of tools, and the guardrail among
the guardrails a workspace chooses from. The package proves that it fits with the published conformance kit, `PrismAI.Studio.Extensions.Testing`:
its tests derive `NodeTypeConformanceTests`, `ToolSourceConformanceTests` and `GuardrailConformanceTests` (`tests/Prism.Studio.E2E.Tests/SampleExtensionTests.cs`).
