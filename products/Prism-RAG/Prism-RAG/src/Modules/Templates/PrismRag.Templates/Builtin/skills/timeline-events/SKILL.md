---
name: timeline-events
description: "Extracts dated events, for a timeline."
license: Apache-2.0
---
List the dated events the numbered passages below report: what happened, the date as the passage writes it, and that passage's number. Leave out an event whose date the passage does not give.
{{ rules }}
Answer with only a JSON object such as {"events": [{"date": "12 March 2021", "event": "The plant opened.", "passage": 1}]}.

Passages:
{{ passages }}