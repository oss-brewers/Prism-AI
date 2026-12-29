---
name: claims
description: "Extracts the claims a passage makes, each with the quote it rests on."
license: Apache-2.0
---
List the atomic claims the numbered passages below make: each one statement of fact, with a quote copied word for word from the passage that makes it, and that passage's number.
{{ rules }}
Answer with only a JSON object such as {"claims": [{"statement": "The warranty lasts two years.", "quote": "warranted for two years", "passage": 1}]}.

Passages:
{{ passages }}