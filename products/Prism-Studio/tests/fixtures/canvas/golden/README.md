# Golden canvas documents

Each file holds a design document, the deployment's capabilities, and the findings that validation passes 1 to 4 give for it
(L03, section 3.3), ordered by pass, node, pointer and code, compared ordinally. `../catalogue.json` is the node catalogue they are
validated against, by kind.

The web client's `ValidatorParity.test.ts` checks its validator against them; the server's `ValidatorParityTests` (T5.5) checks
`CanvasValidator` against the same files, so that the two give the same findings, code for code and pointer for pointer.
