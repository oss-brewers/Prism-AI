---
name: questions
description: "Writes the questions a passage answers, so that a question finds it."
license: Apache-2.0
---
Write up to {{ topn }} questions that each passage below answers, as a reader of the document would ask them. Write each question in the language of the passage it comes from, and only questions the passage answers itself.
Answer with only a JSON object that maps the number of each passage to its list of questions, such as {"1": ["First question?", "Second question?"]}.

Passages:
{{ chunks }}