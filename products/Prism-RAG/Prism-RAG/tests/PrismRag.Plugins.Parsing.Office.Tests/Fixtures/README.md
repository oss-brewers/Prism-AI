# Fixtures of the office parsers

| Files | Source | Licence |
|---|---|---|
| `*.docx`, `*.xlsx` without a prefix | Written for this project | Apache-2.0, as the project |
| `poi-*.doc`, `poi-*.xls`, `poi-*.ppt`, `poi-*.pptx` | The test data of [Apache POI](https://github.com/apache/poi/tree/trunk/test-data) (`document/`, `spreadsheet/`, `slideshow/`), copied unchanged and renamed | Apache-2.0 |

The copies of Apache POI's files, by their names there:

| Here | Apache POI |
|---|---|
| `poi-footnote.doc` | `document/footnote.doc` |
| `poi-lists-margins.doc` | `document/lists-margins.doc` |
| `poi-table-merges.doc` | `document/table-merges.doc` |
| `poi-sample.xls` | `spreadsheet/SampleSS.xls` |
| `poi-two-sheets.xls` | `spreadsheet/TwoSheetsOneHidden.xls` |
| `poi-with-formula.xls` | `spreadsheet/SimpleWithFormula.xls` |
| `poi-text-shapes.ppt` | `slideshow/text_shapes.ppt` |
| `poi-with-textbox.ppt` | `slideshow/with_textbox.ppt` |
| `poi-with-comments.ppt` | `slideshow/WithComments.ppt` |
| `poi-sample.pptx` | `slideshow/sample.pptx` |
| `poi-sample-show.pptx` | `slideshow/SampleShow.pptx` |
| `poi-shapes.pptx` | `slideshow/shapes.pptx` |

Each file has its golden parsed document beside it (`.parsed.json`), written with `PRISM_RAG_UPDATE_GOLDEN=1` and reviewed.
