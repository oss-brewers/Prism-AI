# Fixtures of the document-analysis parser

| Files | Source |
|---|---|
| `report.pdf`, `letter.pdf` | Copies of the PDF parser's fixtures (`tests/PrismRag.Plugins.Parsing.Pdf.Tests/Fixtures`) |
| `*.analysis.json` | The answer the service gives for each file, written by hand in the format of the service's analysis result (API version 2024-11-30, layout model): paragraphs with roles, tables with cells, figures with captions, bounding polygons in inches. They are not recordings of the live service. |

The test service answers each file with the analysis beside it, chosen by the SHA-256 of the file sent.
