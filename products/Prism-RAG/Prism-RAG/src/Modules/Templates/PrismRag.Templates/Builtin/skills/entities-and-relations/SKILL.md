---
name: entities-and-relations
description: "Extracts entities and the relations between them, for a knowledge graph."
license: Apache-2.0
---
Extract the entities and the relations between them that the numbered passages below state.
Entity types:
{{ entities }}
Relation types:
{{ relations }}
Use only these types. Give each entity's name as the passage writes it, what the passage says of it, and the passage's number; each relation by the names of its two entities.
{{ rules }}
Answer with only a JSON object such as {"entities": [{"name": "Ada Lovelace", "type": "person", "description": "A mathematician.", "passage": 1}], "relations": [{"from": "Ada Lovelace", "to": "Analytical Engine", "type": "wrote_about", "description": "She wrote the first program for it.", "passage": 1}]}.

Passages:
{{ passages }}