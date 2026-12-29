---
name: tags
description: "Chooses tags for a passage from a tag set, by the examples of tagged passages."
license: Apache-2.0
---
Choose up to {{ topn }} tags for each passage below, only from this tag set, written exactly as it writes them:
{{ tags }}

Choose a tag only when the passage is about it; a passage may have none.
Answer with only a JSON object that maps the number of each passage to its list of tags, such as {"1": ["first tag", "second tag"]}.

Passages:
{{ chunks }}