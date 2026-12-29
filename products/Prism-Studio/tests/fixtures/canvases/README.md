# Golden canvas documents (T5.1)

Design documents of schema 2.0, at least three of each kind, each with the canonical bytes (`<name>.canonical.json`) and hash
(`<name>.sha256`) that `Prism.Studio.Canvas` gives it (L03, section 1). `GoldenDocumentTests` reads each document, writes it back and
checks both against the committed files, so that a change to the canonical form or the hash is seen in review.

Some carry what a newer client may write (unknown members, `x-ui*` extension data, a number written as `1000.0`), which the canonical form
keeps or leaves out as L03 has it. To write the committed files again after a deliberate change, run the tests with
`PRISM_STUDIO_UPDATE_GOLDEN=1` and review the diff.

`v1/` (T5.2) holds documents of schema 1.0 and their expected 2.0 form.
