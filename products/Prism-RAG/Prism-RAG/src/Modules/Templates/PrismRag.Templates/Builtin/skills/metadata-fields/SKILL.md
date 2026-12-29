---
name: metadata-fields
description: "Fills a document's metadata fields from its text, each by its name, type and description."
license: Apache-2.0
---
Read the excerpts of a document below and fill in the fields this JSON Schema describes. Use only what the document says, write values in the language of the document, and leave out a field the document does not tell.
Answer with only a JSON object.

Schema:
{{ schema }}

Excerpts:
{{ chunks }}