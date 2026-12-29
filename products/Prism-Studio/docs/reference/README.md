# The reference

Each page but one is written from the product by `tests/Prism.Studio.Docs.Tests` and checked against it: when the product changes, `./build.ps1 docs` fails until `./build.ps1 docs -Fix` writes the page again.

| Page | What it holds | Written from |
|---|---|---|
| [The API](api.md) | Every route, by area | `openapi/v1.json` |
| [Events of a run](events.md) | What a run's event stream carries | By hand, from L09, section 4 |
| [Error codes](errors.md) | Every problem code: what happened, the detail, what to do next | `Localization/problems.en.json` of `Prism.Studio.Infrastructure`, and `StudioErrors` |
| [Validation codes](validation.md) | Every rule of the validator, with its message and fix | `RuleCatalogue` |
| [Node types](nodes.md) | Every node type Studio offers, with its settings and values | The node catalogue's descriptors |
| [Plan schemas](plan-schemas.md) | What a published plan holds | The embedded plan schemas |
| [Configuration](configuration.md) | Every setting, with its type and default | The options classes |
| [Telemetry](telemetry.md) | Every instrument, span and dashboard | `deploy/telemetry.json` |
