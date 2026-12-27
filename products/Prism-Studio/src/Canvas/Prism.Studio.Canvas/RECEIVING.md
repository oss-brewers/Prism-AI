# Receiving: Prism.Studio.Canvas

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `BuildingBlocks/PrismRag.AI/Canvas/*` (19 files, 5,050 lines) and the canvas tests of `tests/PrismRag.AI.Tests` |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T1.2 switches the project on for `Canonical`; T5.1 adapts the moved library, which waits in `Received/` until then (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. This project is live since T1.2 (for `Canonical`), so the moved library is taken into `Received/` and is never compiled until T5.1 moves it
into place. Until the adapting package switches it on, a wholly moved project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/Canvas`: the canvas library of `PrismRag.AI/Canvas` (19 source files: model, serializer, validator, compiler, references, node catalogue, executor base, condition evaluator, templates, variables), with its namespaces as they were (`PrismRag.AI.Canvas`). Its thirteen built-in pipeline documents stayed in Prism-RAG as test fixtures (`tests/fixtures/pipelines`). Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).

## Taken in by T5.1 (2026-12-27)

| Moved file | Where it went, or which package takes it |
|---|---|
| `CanvasModel.cs` | Replaced by the 2.0 document in `Prism.Studio.Abstractions/Canvas` (L01, section 2); deleted here |
| `CanvasSerializer.cs` (with `CanvasUpgrader`) | Replaced by `Documents/CanvasReader.cs`, `CanvasWriter.cs` and `CanvasSchema.cs`; the upgrade chain is T5.2's `CanvasUpgrade`; deleted here |
| `CanvasCompiler.cs` | Set aside in `Legacy/`, which is never compiled and nothing references: T6 writes the compilers to plans, T7.2 takes its builder half into the runtime |
| `NodeCatalog.cs` | Replaced by T5.3's `Nodes/NodeCatalogue.cs` (by kind and capability, from descriptor sources); deleted here. Its container compilers are T6 and T7's |
| `References.cs`, `TemplateRenderer.cs`, `ConditionEvaluator.cs` | Taken in by T5.4 as `References/ReferenceParser.cs` (held to L03's grammar), `References/TemplateRenderer.cs` (the tags of L03, 10,000 steps) and `References/RuleComparisons.cs` (the comparisons, under L03's operators, for `RuleEvaluator`) |
| `ReferenceValidator.cs` | Replaced by T5.5's pass 4 over `Reach`; deleted here. Its checks of a whole reference's type and of a begin inside a body are CNV-407 and CNV-205 now |
| `ReferenceResolver.cs` | T7.1, with `VariableStore`: it resolves references at run time |
| `NodeReference.cs` | The generated node reference page: T12.2, with the documentation |
| `CanvasValidator.cs` | Replaced by T5.5's `Validation/` (one class for each rule of L03, section 3.1, passes 1 to 6); deleted here |
| `BuiltInPipelines.cs` | T5.2, as fixtures of schema 1.0 |
| `NodeExecutor.cs`, `Variables.cs` (`VariableStore`), `ErrorPolicy.cs`, `ItemBodies.cs`, `RunInputExecutor.cs`, `RunStepCounter.cs`, `DebugSeedNode.cs`, `AgentRuns.cs` | T7.1, into `Prism.Studio.Nodes`; out of this project's build until then |
