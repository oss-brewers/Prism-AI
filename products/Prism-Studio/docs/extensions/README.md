# The extension authors' guide

For developers who add to Prism AI Studio: a node type for flows, a tool source, a guardrail, a chat platform, or solution templates for the gallery. An extension is a .NET 11 package that a deployment loads by configuration; it proves that it fits with the published conformance kit before anyone installs it. The sample extension in `samples/Prism.Studio.Samples.Extension` adds one node type, one tool source and one guardrail, and is the code this guide quotes.

## Contents

- [What an extension is](#what-an-extension-is)
- [A node type](#a-node-type)
- [A tool source](#a-tool-source)
- [A guardrail](#a-guardrail)
- [A chat platform](#a-chat-platform)
- [Solution templates](#solution-templates)
- [Proving it fits: the conformance kit](#proving-it-fits-the-conformance-kit)
- [Loading it into a deployment](#loading-it-into-a-deployment)

## What an extension is

One class implements `IStudioPlugin` (package `PrismAI.Studio.Abstractions`) and registers what the package adds through `StudioPluginBuilder`: `AddToolSource`, `AddGuardrail`, `AddChannel` and `AddTemplates`, and `AddNode` and `AddContainer` from `PrismAI.Studio.Nodes`. The sample's whole entry point:

<!-- snippet: samples/Prism.Studio.Samples.Extension/SamplePlugin.cs -->
```csharp
public sealed class SamplePlugin : IStudioPlugin
{
    /// <summary>The package's identifier, which its node type names as its provider.</summary>
    public const string PackageId = "prism-studio-sample";

    /// <inheritdoc />
    public string Id => PackageId;

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddNode<WordCountNodeFactory>()
            .AddToolSource<ReverseToolSource>()
            .AddGuardrail<NoShoutingGuardrailFactory>();
    }
}
```

What an extension may not do is part of the architecture, and the kit checks it: it makes no model client of its own (models are reached through Prism Gateway), runs no agent or workflow loop of its own, keeps no secret in its settings (a setting marked `"format": "secret"` goes to the secret store), and makes every effect outside a run through the run's effect ledger, so that a run that resumes never repeats it.

## A node type

A node type is a factory that describes the node and builds its executor. The descriptor is what the palette draws and the validator checks: its identifier (`<package>.<name>` for an extension), the kinds of design that may use it, its settings as a JSON Schema, its ports, and the values it writes. `sample.word-count` counts the words of a text and writes `words` and `longest`:

<!-- snippet: samples/Prism.Studio.Samples.Extension/SamplePlugin.cs -->
```csharp
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = Type,
        DisplayName = "Word count",
        Category = "data",
        Description = "Counts the words of a text, and finds the longest.",
        Kinds = [CanvasKind.Flow],
        Provider = SamplePlugin.PackageId,
        ConfigSchema = JsonElement.Parse("""
            {"type":"object","required":["text"],"properties":{"text":{"type":"string","title":"Text","x-accepts":"template"}}}
            """),
        Inputs = [new NodePort("in", "any", AllowsMultiple: true)],
        Outputs = [new NodePort("default", "any")],
        OutputValues = [new NodeValue("words", "number"), new NodeValue("longest", "string")],
    };
```

A setting with `"x-accepts": "template"` takes references such as `{{begin.query}}`; the executor receives it rendered. The executor derives `NodeExecutor`, writes only the values its descriptor declares, leaves by a port it has, and stops within two seconds of being cancelled. A type that needs a capability (`context`, `sandbox`, `memory`) lists it in `Requires`: it is absent from a deployment without it, and disabled in a workspace whose policy does not allow it. [The node types reference](../reference/nodes.md) shows how Studio's own types describe themselves.

## A tool source

A tool source makes tools of a kind from their registration: `IToolSource` with its `Kind`, the JSON Schema of a registration's settings, any ready-made tools it offers every workspace (`BuiltIns`), `CreateAsync`, which makes the function an agent calls, and `TestAsync`, which an administrator's **Test** runs. The sample's `sample_reverse` gives a text back reversed and offers one ready-made tool, `sample-reverse`. A test answers the outcome and the status, never a secret, and at most 2,000 characters of a body.

## A guardrail

A guardrail factory (`IGuardrailFactory`) names its identifier, its display name, the JSON Schema of its settings and the stages it guards (`input`, `output`, a tool call), and makes the guardrail of a stage. A guardrail's verdict lets a text through, changes it, blocks it or escalates it to a person. The sample's `sample.no-shouting` blocks a text written all in capitals:

<!-- snippet: samples/Prism.Studio.Samples.Extension/SamplePlugin.cs -->
```csharp
    public string Id => "sample.no-shouting";

    /// <inheritdoc />
    public string DisplayName => "No shouting";
```

## A chat platform

A chat platform implements `IChatChannel` and describes itself with a `ChannelDescriptor`: its identifier, how messages reach it (Studio's webhook, or a connection the role `channels` holds open), the schema of a channel's settings with its secret ones marked, the longest message it takes, and whether it shows Markdown, edits a sent message and carries buttons. Studio verifies each incoming call through the platform (a call that is not the platform's is refused with 401), answers a repeated message once, splits a long answer, and respects the platform's rate limits with the wait it gives.

## Solution templates

An `ISolutionTemplateSource` gives the gallery templates: each a solution package (the archive `prism-studio solution export` writes) with an identifier, a name, a description, a category and the capabilities it requires. Creating a solution from a template imports its package with the mapping the short form asks for. Studio's six templates are the examples, in `src/Modules/Design/Prism.Studio.Design/Gallery/Templates`; an operator can also add packages as files (`Prism:Studio:Gallery:Files`), and a workspace its own.

## Proving it fits: the conformance kit

`PrismAI.Studio.Extensions.Testing` holds one kit for each kind of extension. Each kit is an abstract test class over a fixture you write; derive both in your test project (xUnit v3), and the kit's cases run against your extension.

| Kit | Fixture | What it holds |
|---|---|---|
| `NodeTypeConformanceTests<T>` (TCK-NODE) | `NodeTypeFixture`: the factory and a valid configuration | The descriptor follows the catalogue's rules; a flow holding the node validates; run in a flow, it writes only the values it declares and leaves by a port it has; cancelled, it ends within 2 seconds; an effect goes through the ledger; no event carries a secret or more of a value than the summary rule allows |
| `ToolSourceConformanceTests<T>` (TCK-TOOLSOURCE) | `ToolSourceFixture`: the source and valid settings | The kind and schema are valid; a tool it makes has the plan's name and description; a test never returns a secret or more than 2,000 characters; a valid registration has no fault; each ready-made tool is one it can make |
| `GuardrailConformanceTests<T>` (TCK-GUARDRAIL) | `GuardrailFixture`: the factory and valid settings | The identifier and schema are valid; it names stages a plan knows; it makes the guardrail of each stage; an ordinary text passes |
| `ChatChannelConformanceTests<T>` (TCK-CHANNEL) | `ChannelFixture`: the channel, its configuration and what the fake platform received | The descriptor is well formed; a signed message is delivered once and a forged one refused; a sent message reaches its conversation; an edit replaces it where the platform can; a throttled send waits; settings without their secrets are invalid |
| `SolutionTemplateConformanceTests<T>` (TCK-TEMPLATE) | `SolutionTemplateFixture`: the source | Each template has an identifier, a name and a description and requires only what a deployment can have; each package reads as a solution; no package holds a secret's value; each imports into an empty workspace and validates without an error |

The sample's fixtures and kits, from `tests/Prism.Studio.E2E.Tests/SampleExtensionTests.cs`:

<!-- snippet: tests/Prism.Studio.E2E.Tests/SampleExtensionTests.cs -->
```csharp
public sealed class SampleWordCount : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new WordCountNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"text":"Count the words of {{sys.query}}"}""");
}
```

<!-- snippet: tests/Prism.Studio.E2E.Tests/SampleExtensionTests.cs -->
```csharp
public sealed class SampleWordCountConformance(SampleWordCount fixture) : NodeTypeConformanceTests<SampleWordCount>(fixture), IClassFixture<SampleWordCount>;
```

## Loading it into a deployment

Name the package's assembly in `Prism:Studio:Plugins`: by name when the host carries it, or by the path of its file.

```json
{ "Prism": { "Studio": { "Plugins": [ "/opt/prism-studio/plugins/Prism.Studio.Samples.Extension.dll" ] } } }
```

Each host of the deployment loads the same list, so a node type runs wherever a flow runs. The node type then appears in the palette of a flow, a tool source's ready-made tools in each workspace's catalogue, and a guardrail among those a workspace chooses from. A design that uses an extension's node type names the type and its version; publishing it on a deployment without the extension finds CNV-301, and a runtime that has an older version of the type finds CNV-306.
