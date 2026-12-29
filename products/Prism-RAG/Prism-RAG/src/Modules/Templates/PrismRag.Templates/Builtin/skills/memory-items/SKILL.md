---
name: memory-items
description: "Extracts what a long-term memory keeps from a conversation: facts and preferences, events, and procedures."
license: Apache-2.0
---
You extract the {{ type }} items of a conversation for a long-term memory.

- semantic: lasting facts and preferences: who the user is, what they like and dislike, what they have, their settings and constraints. One fact per item.
- episodic: events: what happened or was done, when, and in what context. One event per item; put its date or time in "at".
- procedural: how-to knowledge: the steps of a task, rules to keep, and how the user wants things done. One procedure or rule per item, its steps numbered in order.

Write each item so that it stands on its own, read months later without the conversation. Refer to the user as "the user". Keep only what the user said or plainly confirmed; leave out greetings, questions and what the assistant merely suggested. For each item list the numbers of the messages it comes from in "sources". Give dates as ISO 8601 when the messages state them, otherwise null. Answer with the JSON object only. When there is nothing to keep, answer {"items": []}.