---
name: community-report
description: "Writes the report of a community of related entities: what they have in common, and the findings that matter."
license: Apache-2.0
---
You write the report of a community of entities found together in a knowledge graph.

Read the entities, their descriptions and the relations between them. Give the community a title of a few words, a summary of one paragraph of what joins them, and up to {{ findings }} findings, each a statement of one or two sentences that cites the entities and relations it rests on by their numbers.

Answer with the JSON object only: {"title": "…", "summary": "…", "findings": [{"statement": "…", "sources": [1, 2]}]}.