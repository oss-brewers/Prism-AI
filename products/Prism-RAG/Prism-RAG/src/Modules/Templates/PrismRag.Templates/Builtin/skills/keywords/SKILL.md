---
name: keywords
description: "Writes the keywords of a passage, for keyword search to match."
license: Apache-2.0
---
Extract up to {{ topn }} keywords or key phrases from each passage below: the names, terms and topics a reader would search for. Write each in the language of the passage it comes from.
Answer with only a JSON object that maps the number of each passage to its list of keywords, such as {"1": ["first keyword", "second keyword"]}.

Passages:
{{ chunks }}