# Receiving: Prism.Studio.Canvas.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Canvas receives |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T1.2 switches the project on for `Canonical`; T5.1 adapts the moved library, which waits in `Received/` until then (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. This test project is live since T1.2; the moved tests wait in `Received/` until T5.1. Until the adapting package switches it on, a wholly
moved project is out of the build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/Canvas`: the canvas tests of `tests/PrismRag.AI.Tests/Canvas`, with their golden graphs, namespaces as they were. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).

## Taken in by T5.1 (2026-12-27)

`CanvasSerializerTests` (in `CanvasTests.cs`) is adapted for schema 2.0 as `Documents/CanvasDocumentTests` and `DocumentHashTests`, and
removed from `Received/`. The rest wait for the package that takes in what they test:

| Moved tests | Package |
|---|---|
| `CanvasImportCompatibilityTests.cs` (imports of 1.0) | T5.2; its checkpoint cases T7.1 |
| `ReferenceParserEdgeTests.cs`, `TemplateAndConditionTests.cs`, `ConditionCoercionTests.cs` | Taken in by T5.4 into `References/` |
| `SecretHandlingTests.cs` (redaction in the variable store) | T7.1 |
| `NodeReferenceTests.cs` | T12.2 |
| `CanvasValidatorTests` (in `CanvasTests.cs`), `ValidatorAgentTests.cs` | Replaced by T5.5's `Validation/RuleTests` (a document and a neighbour for every code) and `ValidatorParityTests`; deleted here. What they checked that Studio's rules keep is a case there: a whole reference's type (CNV-407), a begin inside a body (CNV-205), reach and scopes (CNV-401 to CNV-411), error policies (CNV-305), duplicate ids (CNV-103) |
| `CanvasEdgeTests.cs` | Its variable store and compiler cases T7.1 and T7.2; its parser cases are in `References/` |
| The compiler and executor cases of `CanvasTests.cs`, `CompilerRoutingTests.cs`, `StepLimitTests.cs`, `ErrorPolicyTests.cs`, `VariableTests.cs`, `CanvasHarness.cs`, `Stubs.cs`, `Golden/*.mmd` | T6 and T7 (T6.2, T7.1, T7.2) |
