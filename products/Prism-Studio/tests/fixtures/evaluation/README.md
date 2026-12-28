# Evaluation sets in the component's form

The example sets of `PrismAI.Agents.Evaluation`, copied from Prism-Agents so that Studio's tests read them without reaching into another product:
`support-orders.json` is its sample (`samples/Evaluation/cases.json`), `guide-support-orders.json` the set of its testing guide, and `refunds.json`
the set document of its own tests, with every expectation. `orders.jsonl` is one case on each line, written as Studio writes JSON Lines, so that an
export of its import is the same text. `EvaluationSetTests` reads each with Studio's reader and with the component's, and checks that an export
reads back unchanged.
