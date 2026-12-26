# Fixtures of the email parsers

| Files | Source | Licence |
|---|---|---|
| `*.eml` | Written for this project; the PDF attached to `pdf-attachment.eml` is `tests/PrismRag.Testing/Fixtures/Documents/report.pdf` | Apache-2.0, as the project |
| `poi-*.msg` | The test data of [Apache POI](https://github.com/apache/poi/tree/trunk/test-data/hsmf), copied unchanged and renamed | Apache-2.0 |

| Here | Apache POI |
|---|---|
| `poi-quick.msg` | `hsmf/quick.msg` |
| `poi-simple.msg` | `hsmf/simple_test_msg.msg` |
| `poi-attachment-pdf.msg` | `hsmf/attachment_msg_pdf.msg` |

Each file has its golden parsed document beside it (`.parsed.json`), written with `PRISM_RAG_UPDATE_GOLDEN=1` and reviewed.
