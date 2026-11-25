# WP-0.9 — Layout model pack and PDF rendering: spike report

**Date:** 2026-11-25 · **Status:** measured, awaiting review · **Verdict:** `c-balanced` meets every acceptance measure on the generated page set, in a container of the reference worker's size, with a margin of two to three times on throughput, and is chosen as the default pack. That says the pipeline and the models work; it does not yet say they read real documents as well. On real layouts the chosen layout model finds 0.83 of the regions with the right class, and reading order, recognition and tables on real pages wait for the hand-labelled set. The fallback decision of the plan is not needed now and is left to that set.

This folder is a throw-away prototype. It is not in the solution, nothing in the product references it, and none of its code is meant to be kept. Its purpose was to find out, before the layout analyser is built in WP-5.2 and WP-5.3, whether permissively licensed models running in ONNX Runtime on a processor can meet NFR-QUAL-007 and NFR-PERF-011, whether the native libraries hold up on the platforms the product names, and whether a parent process survives what a native library can do to a child.

**Read sections 2.2 to 2.4 before the results.** The work package asks for sixty hand-labelled pages. This spike did not label pages by hand. It measured on sixty pages it generated itself, for which the truth is known exactly but which are easier than real documents, and on 59 pages of real documents labelled by people, for which only the regions are known. The quality figures are therefore evidence, not proof, that the targets are met.

## 1. What was built

| Part | Where | Content |
|---|---|---|
| Console harness | `src/`, `LayoutSpike.csproj` | One program with the commands `generate`, `run`, `trial`, `child`, `probe`, `inspect` and `overlay`. It takes its package versions from the solution's central list, so it measures the pinned versions: ONNX Runtime 1.32.0, PDFtoImage 5.4.0 (PDFium 152.0.7961), SkiaSharp 4.157.0, PdfPig 0.1.16 |
| Page pipeline | `src/Pipeline.cs` | Steps 1 to 7 and 14 of design document 05, section 6.2: open and classify, render, layout detection, text lines, region assignment, tables, reading order, emit. Steps 8 to 13 (paragraphs, captions, and everything that works across pages) are not part of what was measured |
| Model wrappers | `src/Models/` | Pre- and post-processing in managed code for two kinds of layout model, text detection, text recognition and two kinds of table model |
| Pack manifests | `packs/*.json` | Four candidate packs in the form section 7.2 proposes for the product: every file with its source at a fixed revision, its licence and its SHA-256 |
| Page generator | `src/Golden/` | Sixty pages with their truth: regions, reading order, the text of every line, the cells of every table |
| Scoring | `src/Metrics.cs` | The four quality measures of the work package, defined in section 3 |
| Containment trial | `src/ChildTrial.cs` | A parent that runs the harness as a child process under a memory limit and a time limit, kills it or sees it die, and starts another |
| Scripts | `fetch-assets.ps1`, `fetch-real-pages.ps1`, `measure.ps1`, `summarise.ps1` | Download and verify the models and fonts; fetch the real pages; run every measurement; print the tables of this report from the result files |
| Results | `results/*.json` | One file per run, with the figures of every page |

Nothing that is downloaded is committed: the models (496 MB for the four packs), the fonts (19 MB), the generated pages and the real pages live in `.assets/` and `.work/`, which git ignores.

## 2. What was measured on

### 2.1 Candidate packs

| Pack | Layout | Text detection | Text recognition | Table structure | Size of the files |
|---|---|---|---|---|---|
| `a-large` | docling-layout-heron (RT-DETR v2, 17 classes), 163 MB | PP-OCRv5 server, 84 MB | PP-OCRv5 server for Chinese and everything else, 81 MB; PP-OCRv5 mobile, Latin script, for English and German, 8 MB | Table Transformer, 110 MB | 446 MB |
| `b-compact` | PP-Structure PicoDet trained on PubLayNet (5 classes), 7 MB | PP-OCRv4 mobile, 5 MB | PP-OCRv4 mobile, Chinese and English, 10 MB | SLANet, English, 7 MB | 29 MB |
| `c-balanced` | as `a-large` | PP-OCRv5 mobile, 5 MB | PP-OCRv5 mobile for Chinese and everything else, 16 MB; PP-OCRv5 mobile, Latin script, 8 MB | Table Transformer, 110 MB | 302 MB |
| `d-balanced-sequence` | as `a-large` | as `c-balanced` | as `c-balanced` | SLANet, English, 7 MB | 199 MB |

`a-large` and `b-compact` mark the two ends: the best models that could be found, and the smallest. `c-balanced` and `d-balanced-sequence` differ only in the table model, so that the two kinds of table model can be compared with everything else equal.

A pack has more than one recogniser because no single small model reads every script: the Latin model does not know Chinese characters, and the Chinese model does not know `ä`, `ö`, `ü` or `ß`. The harness picks the recogniser by the language of the page, which the page set states. The product would take it from the language of the knowledge base.

### 2.2 The generated set: sixty pages with exact truth

The generator draws every page itself, so it knows where every region is, in which order the regions are read, what every line says and what every table cell holds. Nothing was labelled; nothing can be mislabelled.

| Kind | Digital | Scanned | What is on the page |
|---|---|---|---|
| Single column | 10 | 5 | Running head, sometimes a document title, headings, paragraphs, on half of the pages a list, page number |
| Two columns | 10 | 5 | The same in two columns; on half of the pages a title across both, on some a paragraph across both |
| Tables | 10 (5 bordered, 5 borderless) | 5 (3 bordered, 2 borderless) | A caption above each table; 3 to 7 columns and 3 to 8 rows below the header; a twelfth of the value cells empty; on half of the pages a header of two rows, with cells that span two columns and one that spans two rows; four of the ten digital pages have a second table. 21 tables in all |
| Figures | 10 | 5 | Charts and a picture without text, each with a caption below; in one column, in two, and across two |

Languages: English, German and Chinese, about a third of the pages each, in every kind. Fonts: Noto Sans, Noto Serif and Noto Sans SC.

A "scan" is a digital page rendered at 200 DPI, turned by between a quarter and seven tenths of a degree, blurred, put on paper that is not white, given noise, compressed as a JPEG of quality 72, and wrapped in a PDF that holds nothing but the picture. The truth boxes are turned with it.

**What this set does not have,** and why its figures flatter the models: real scanners and real paper (shadows, folds, punch holes, show-through, stamps, handwriting); skew of more than a degree, or a page lying on its side; the fonts, sizes and tight layouts of real publications; formulas, footnotes, marginal notes, tables of contents; tables with empty rows, nested headers, multi-line cells or rotated text; forms. Its text is thirty sentences per language, repeated. A model that scores 1.000 here has shown that the pipeline around it works, not that it reads real documents that well.

### 2.3 Real pages: regions only

Sixty rows were asked for from the test split of DocLayNet, a public data set of pages from financial reports, scientific articles, laws, tenders, manuals and patents, on which people marked the regions. Each row of the data set carries the page as a one-page PDF, so the pages go through the same pipeline as the generated ones. The sample is every eighty-third row of the split, which spreads it over the six kinds of document. One row could not be served by the data set's interface, twice, so 59 pages were measured.

These pages measure region detection on real layouts. They carry no reading order, no table cells and no text truth, so they say nothing about the other three measures. Whether the layout model of packs `a-large`, `c-balanced` and `d-balanced-sequence` saw the training split of this data set was not checked; its publisher describes its training data in a technical report this spike did not read. If it did, these pages are of a kind it has seen and its figures here flatter it. The model of `b-compact` was trained on PubLayNet, pages of scientific articles, so most of these pages are of a kind it has not seen.

The data set marks every item of a list as a region of its own; the design has one region per list. Before scoring, the items are merged into lists by the same rule the pipeline applies to a model that marks items.

### 2.4 What is still missing

**The hand-labelled golden set of sixty pages does not exist.** It needs a person: to choose real documents that the project may redistribute, among them real scans in three languages, and to mark regions, reading order and table cells on them. Until it exists, NFR-QUAL-007 is not shown to be met on real documents, and `tests/fixtures/layout-golden` stays empty.

## 3. How it was measured

**Region F1.** A region the pipeline emits is right when a truth region of the same class overlaps it with an intersection over union of at least 0.5; each truth region can be matched once. The figure is the F1 over all classes together. The pipeline's regions include the paragraphs it forms itself from lines that no detected region holds (step 5).

**Reading-order accuracy.** NFR-QUAL-007 names the measure but does not define it. This report uses the share of pairs of regions that follow each other in the truth and also follow each other in the output: for every two body regions that are neighbours in the true reading order, the text of the second must come directly after the text of the first, and the first must not be split by other text. It is judged on the text, line by line, so it does not matter whether the model drew one box around two paragraphs or two. Headers and footers are left out, and so are regions without text. A page with twelve regions has eleven such pairs. The result files also hold the laxer pairwise measure (the share of all pairs of regions that are in the right relative order).

**Character accuracy.** One minus the number of character edits divided by the number of characters in the truth, summed over all lines of a page. An output line is compared with the truth line it overlaps most; text that belongs to no truth line counts as inserted. Both sides are brought to Unicode compatibility form with single spaces. It is reported for scanned pages, where it measures recognition. On digital pages the same figure measures the reading of embedded text and is reported separately.

**Table cell F1.** A cell is right when a cell at the same row and column, with the same spans, holds the same text (ignoring white space). Empty cells count. The figure is the F1 over the cells of all tables; a table that is not found, or found without a structure, has all its cells missed. The result files also hold the structure-only figure, which ignores the text.

**Throughput.** One process, one page at a time, eight threads inside ONNX Runtime. On Windows the process is held to the first eight logical processors of the machine; on Linux the container is limited to eight processors and 16 GiB, the reference worker of the non-functional requirements. Loading the models and the first page of each kind and language are timed separately and not counted, because the first run of a model pays for its start. Pages per minute is sixty seconds divided by the mean time of a page.

**Memory.** The peak working set of the process over the whole run.

**Machine.** Intel Core i7-12700H (6 performance and 8 efficiency cores, 20 logical processors), 32 GB, Windows 11; the Linux figures come from a container on the same machine (Docker 29.5.3, Ubuntu 24.04, .NET 10.0.15), whose quota of eight processors may be served by any of the twenty, and whose 16 GiB limit is a little more than the 15.5 GiB of Docker's virtual machine. **Not measured: Linux on arm64, and a real machine of the reference size.** See section 8.

## 4. Results

The quality figures are the same on Windows and on Linux, page for page: the pipeline is deterministic and the two builds of the native libraries compute the same results. The tables of sections 4.1 to 4.4 are therefore given once. Every figure below comes from `results/`, printed by `summarise.ps1`.

### 4.1 Quality on the generated set

| Pack | Pages | Region F1, digital | Region F1, scanned | Reading order, digital | Reading order, scanned | Pages in perfect order | Character accuracy, scanned | Cell F1, digital | Cell F1, scanned | Tables found |
|---|---|---|---|---|---|---|---|---|---|---|
| a-large | 60 | 0.994 | 0.977 | 1.000 | 1.000 | 60 of 60 | 0.999 | 0.936 | 0.992 | 21 of 21 |
| b-compact | 60 | 0.824 | 0.724 | 0.980 | 0.982 | 53 of 60 | 0.946 | 1.000 | 0.749 | 21 of 21 |
| c-balanced | 60 | 0.994 | 0.990 | 1.000 | 1.000 | 60 of 60 | 0.993 | 0.936 | 0.992 | 21 of 21 |
| d-balanced-sequence | 60 | 0.994 | 0.990 | 1.000 | 1.000 | 60 of 60 | 0.992 | 1.000 | 0.875 | 21 of 21 |

Over all 21 tables, the cell F1 is 0.953 for `c-balanced` and 0.962 for `d-balanced-sequence`. On digital pages the embedded text is read with a character accuracy of 0.9997 by the three packs with the transformer layout model and 0.9984 by `b-compact`. What remains are the traditional form and the bullet of finding 3, and, in one table, the two-row header cell whose words were put into the cell below it.

### 4.2 Characters by language, cells by kind of table

| Pack | English | German | Chinese | Bordered tables, all pages | Borderless tables, all pages | Cell structure F1, all pages |
|---|---|---|---|---|---|---|
| a-large | 1.000 | 1.000 | 0.996 | 1.000 | 0.876 | 0.987 |
| b-compact | 0.957 | 0.938 | 0.935 | 0.950 | 0.866 | 0.955 |
| c-balanced | 1.000 | 1.000 | 0.954 | 1.000 | 0.876 | 0.987 |
| d-balanced-sequence | 1.000 | 1.000 | 0.942 | 0.995 | 0.907 | 0.987 |

The Latin recogniser reads the English and German scans without an error. The Chinese recogniser of `c-balanced` misses one character in twenty; the server-size one of `a-large` one in two hundred and fifty, at five times the time (section 4.5).

### 4.3 Region F1 by class on the generated set

| Pack | title | text | list | table | figure | caption | header | footer | All classes | Any class |
|---|---|---|---|---|---|---|---|---|---|---|
| a-large | 1.000 | 0.984 | 1.000 | 1.000 | 1.000 | 0.925 | 1.000 | 1.000 | 0.988 | 0.994 |
| b-compact | 0.952 | 0.823 | 0.833 | 0.977 | 0.955 | 0.000 | 0.000 | 0.000 | 0.793 | 0.956 |
| c-balanced | 1.000 | 0.991 | 1.000 | 1.000 | 1.000 | 0.925 | 1.000 | 1.000 | 0.992 | 0.998 |
| d-balanced-sequence | 1.000 | 0.991 | 1.000 | 1.000 | 1.000 | 0.925 | 1.000 | 1.000 | 0.992 | 0.998 |

The model of `b-compact` has no classes for captions, headers and footers, so those are counted as missed; the "any class" column shows what it finds regardless of class. Captions are where the transformer model errs: it calls some of them text.

### 4.4 Region detection on real pages

Measured on Windows only, since the platforms do not differ in quality.

| Pack | Pages | title | text | list | table | figure | caption | header | footer | formula | All classes | Any class | Taken for scans |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| b-compact | 59 | 0.701 | 0.578 | 0.200 | 0.895 | 0.438 | 0.000 | 0.000 | 0.000 | 0.000 | 0.505 | 0.691 | 3 |
| c-balanced | 59 | 0.862 | 0.847 | 0.568 | 0.944 | 0.871 | 0.912 | 0.849 | 0.843 | 0.750 | 0.833 | 0.893 | 3 |

Truth regions per class: title 96, text 357, list 50, table 17, figure 52, caption 28, header 50, footer 46, formula 30.

b-compact, region F1 by kind of document: financial reports 0.524 (21 pages); government tenders 0.559 (3 pages); laws and regulations 0.578 (9 pages); manuals 0.553 (9 pages); patents 0.416 (6 pages); scientific articles 0.408 (11 pages).

c-balanced, region F1 by kind of document: financial reports 0.873 (21 pages); government tenders 0.879 (3 pages); laws and regulations 0.756 (9 pages); manuals 0.938 (9 pages); patents 0.735 (6 pages); scientific articles 0.826 (11 pages).

On real layouts `c-balanced` finds 0.833 of the regions with the right class, against 0.992 on the generated set; lists (0.568) and formulas (0.750) are the weakest classes, patents and laws the weakest kinds of document. `b-compact` finds half. Three pages were treated as scans; the data set holds scanned patents, so that may be right. Reading order, text and tables are not measured on these pages: they have no truth for them.

### 4.5 Throughput and memory on the reference worker's size

In a Linux container limited to eight processors and 16 GiB:

| Pack | Threads | Digital, ms per page (mean, median, slowest) | Digital, pages/min | Scanned, ms per page (mean, median, slowest) | Scanned, pages/min | Peak working set, MiB | Models load, ms | First pages (warm-up), ms |
|---|---|---|---|---|---|---|---|---|
| a-large | 8 | 1,032, 790, 2,319 | 58.2 | 26,176, 7,480, 100,622 | 2.3 | 3,490 | 8,244 | 113,115 |
| b-compact | 8 | 501, 307, 1,607 | 119.6 | 3,687, 3,789, 4,198 | 16.3 | 1,177 | 3,796 | 14,955 |
| c-balanced | 8 | 1,033, 761, 2,067 | 58.1 | 4,823, 4,559, 8,284 | 12.4 | 2,003 | 6,974 | 16,722 |
| d-balanced-sequence | 8 | 1,098, 815, 2,405 | 54.7 | 4,206, 4,252, 5,429 | 14.3 | 1,844 | 5,588 | 17,653 |

The same work measured more than once varies: in the four runs of `c-balanced` on Linux with eight threads (the main run and three variants of section 4.7), between 49.2 and 58.1 digital and between 11.9 and 14.2 scanned pages a minute. Loading the models takes longer in the container (7 s for `c-balanced`) than on Windows (1.6 s), because they are read through the container's mount of the Windows file system.

On Windows, held to the first eight logical processors (the four performance cores):

| Pack | Threads | Digital, ms per page (mean, median, slowest) | Digital, pages/min | Scanned, ms per page (mean, median, slowest) | Scanned, pages/min | Peak working set, MiB | Models load, ms | First pages (warm-up), ms |
|---|---|---|---|---|---|---|---|---|
| a-large | 8 | 1,006, 675, 2,353 | 59.6 | 22,872, 7,256, 79,871 | 2.6 | 3,395 | 1,855 | 96,040 |
| b-compact | 8 | 506, 252, 1,618 | 118.6 | 4,104, 4,168, 4,947 | 14.6 | 1,097 | 891 | 13,970 |
| c-balanced | 8 | 1,102, 772, 2,361 | 54.5 | 4,458, 4,505, 5,101 | 13.5 | 1,939 | 1,610 | 15,827 |
| d-balanced-sequence | 8 | 1,051, 722, 2,358 | 57.1 | 4,524, 4,616, 5,094 | 13.3 | 1,792 | 1,286 | 16,087 |

### 4.6 Where the time goes

Mean milliseconds per page, Linux container:

| Pack | Pages | embedded-text | render | layout | lines | text-detection | text-recognition | tables | order |
|---|---|---|---|---|---|---|---|---|---|
| a-large | digital | 34 | 44 | 788 | 0 | — | — | 165 | 0 |
| a-large | scanned | 1 | 114 | 945 | — | 4,131 | 20,817 | 167 | 0 |
| b-compact | digital | 35 | 39 | 275 | 1 | — | — | 151 | 0 |
| b-compact | scanned | 1 | 110 | 328 | — | 621 | 2,489 | 139 | 0 |
| c-balanced | digital | 36 | 44 | 804 | 1 | — | — | 146 | 1 |
| c-balanced | scanned | 1 | 121 | 1,086 | — | 840 | 2,557 | 219 | 0 |
| d-balanced-sequence | digital | 40 | 45 | 835 | 1 | — | — | 177 | 0 |
| d-balanced-sequence | scanned | 1 | 117 | 992 | — | 735 | 2,206 | 155 | 0 |

On digital pages the layout model is four fifths of the time. On scanned pages text recognition is half of it with the mobile models and four fifths with the server models.

### 4.7 Variants of `c-balanced` and `d-balanced-sequence`

Linux container:

| Run | Region F1 | Reading order | Pages in perfect order | Cell F1, digital | Cell F1, scanned | Cells, bordered | Cells, borderless | Digital, pages/min | Scanned, pages/min | Peak working set, MiB |
|---|---|---|---|---|---|---|---|---|---|---|
| c-balanced-4-threads | 0.992 | 1.000 | 60 of 60 | 0.936 | 0.992 | 1.000 | 0.876 | 38.5 | 12.5 | 2,002 |
| c-balanced-given-tables | 0.992 | 1.000 | 60 of 60 | 0.936 | 0.992 | 1.000 | 0.876 | 51.2 | 14.2 | 2,001 |
| c-balanced-no-arena | 0.992 | 1.000 | 60 of 60 | 0.936 | 0.992 | 1.000 | 0.876 | 49.2 | 12.7 | 1,147 |
| c-balanced-no-columns | 0.992 | 0.665 | 38 of 60 | 0.936 | 0.992 | 1.000 | 0.876 | 51.8 | 11.9 | 2,003 |
| d-balanced-sequence-given-tables | 0.992 | 1.000 | 60 of 60 | 1.000 | 0.920 | 1.000 | 0.935 | 43.5 | 14.3 | 1,842 |

- **Given tables:** the table regions are taken from the truth, so the table model is measured on its own. `c-balanced` scores the same, so the layout model is not what limits it; `d-balanced-sequence` gains on scans (0.875 to 0.920), so its weakness there is partly the boxes it is given.
- **No columns:** reading order with the simple top-to-bottom, left-to-right rule of the design falls to 0.665, with 38 of 60 pages right. The rules of finding 4 are what make the order right.
- **No arena:** the peak falls from 2,003 to 1,147 MiB with no measurable loss of speed in the container. On Windows the same switch cost scanned pages a third of their speed (13.5 to 8.2 pages a minute) and saved 1,043 MiB. Finding 7.
- **Four threads:** digital pages slow from 58.1 to 38.5 pages a minute; scanned pages do not change. Why was not looked into.

### 4.8 Containment trial

Linux container:

Resident limit 3072 MiB, managed heap limit 1024 MiB. The parent survived: True. Every scenario ended as expected: True.

| Scenario | What happened | Child exit code | Peak resident, MiB | New child ready, ms | Next page done after, ms | As expected |
|---|---|---|---|---|---|---|
| ordinary page | answered | stayed alive | 707 | — | 1,039 | yes |
| crash: native-fault | no answer; exit seen after 53 ms | 139 | 608 | 168 | 9,633 | yes |
| crash: abort | no answer; exit seen after 46 ms | 134 | 599 | 176 | 10,037 | yes |
| crash: stack-overflow | no answer; exit seen after 90 ms | 134 | 609 | 189 | 10,130 | yes |
| broken input, whole pipeline: empty file | answered with the error PdfDocumentFormatException | stayed alive | 599 | — | 1,024 | yes |
| broken input, renderer alone: empty file | answered with the error PdfInvalidFormatException | stayed alive | 614 | — | 1,024 | yes |
| broken input, whole pipeline: random bytes | answered with the error PdfDocumentFormatException | stayed alive | 608 | — | 1,082 | yes |
| broken input, renderer alone: random bytes | answered with the error PdfInvalidFormatException | stayed alive | 604 | — | 1,191 | yes |
| broken input, whole pipeline: PDF cut off in the middle | answered with the error PdfDocumentFormatException | stayed alive | 609 | — | 1,018 | yes |
| broken input, renderer alone: PDF cut off in the middle | answered with the error PdfInvalidFormatException | stayed alive | 609 | — | 1,030 | yes |
| broken input, whole pipeline: PDF with its cross-reference table damaged | answered with the error PdfDocumentFormatException | stayed alive | 613 | — | 1,197 | yes |
| broken input, renderer alone: PDF with its cross-reference table damaged | answered with the error PdfInvalidFormatException | stayed alive | 606 | — | 1,054 | yes |
| broken input, whole pipeline: PDF header followed by random bytes | answered with the error PdfDocumentFormatException | stayed alive | 593 | — | 988 | yes |
| broken input, renderer alone: PDF header followed by random bytes | answered with the error PdfInvalidFormatException | stayed alive | 612 | — | 1,012 | yes |
| native memory without end | killed after 2222 ms | 137 | 3092 | 167 | 8,538 | yes |
| managed memory without end | answered with the error OutOfMemoryException | stayed alive | 1566 | — | 990 | yes |
| a request that never returns | killed after 5027 ms | 137 | 606 | 160 | 8,409 | yes |

On Windows every scenario ended the same way (`results/trial-windows-x64.json`): the parent survived, a new child was ready within 185 ms, and the next page was done within 2.6 s. On Linux the next page takes longer, 8 to 10 s, because the new child loads its models through the slow mount of section 4.5. The watchdog, which looks every 25 ms, killed the child 20 MiB above its limit. The managed-heap limit made the runtime throw `OutOfMemoryException` inside the child, which answered with the error and stayed alive.

### 4.9 Linux on arm64

Two pages ran with `c-balanced` in an arm64 container under emulation, and gave exactly the results they give on x64: every region, reading-order pair, character and cell. The native libraries for arm64 load and compute the same. Their speed was not measured; the emulator's times (204 s and 431 s a page) mean nothing.

## 5. Acceptance

Judged for `c-balanced`, the chosen pack (section 7.1), on the figures of the Linux container. As the plan now says, the two quality measures are judged on the generated set, where passing is necessary but not sufficient: they must be judged again on the hand-labelled set.

| Measure | Pass when | Result | Verdict |
|---|---|---|---|
| Reading-order accuracy | ≥ 0.95 | 1.000: all 60 pages in perfect order, digital and scanned, in three languages | Pass on the generated set. Not measured on real pages |
| Table cell F1 | ≥ 0.90 | 0.953 over 21 tables: 0.936 on digital pages, 0.992 on scanned ones; borderless digital tables 0.840 | Pass on the generated set. The borderless digital tables fall short; finding 13 would bring all tables to 0.997 |
| Throughput on the reference worker | ≥ 6 pages/min scanned, ≥ 20 digital | 12.4 scanned and 58.1 digital; at worst 11.9 and 49.2 in the repeated runs | Pass, by twice the target and more, in a container of the reference worker's size on a laptop |
| Peak memory per process | ≤ 3 GiB | 2,003 MiB; 1,147 MiB without the runtime's arena | Pass |
| Licences | All models and native assets permissive and redistributable or downloadable | Every model and native library is under Apache-2.0, MIT or BSD-3-Clause and can be downloaded. One file, the Table Transformer, is a third party's conversion whose page states no licence of its own (section 6.2) | Pass, on condition that the product exports that file from the MIT-licensed original or hosts its own copy |
| Crash containment | Parent survives child crash and memory-limit kill | On Windows and Linux the parent survived a fault in native code, an abort, a stack overflow, the memory watchdog, the heap limit, the time limit and ten broken inputs; a new child was ready in under 200 ms | Pass |

The other packs:

| Pack | Against the six measures | What else the figures say |
|---|---|---|
| `a-large` | Fails throughput on scanned pages (2.3 a minute) and peak memory (3,490 MiB) | The best Chinese recognition (0.996), and nothing else better than `c-balanced` |
| `b-compact` | Passes all six on the generated set: reading order 0.981, cell F1 0.920 | Finds 0.79 of the regions with the right class on the generated set and half of them on real pages; reads 0.946 of the characters of scans; misses a quarter of the cells of scanned tables. It passes the letter of the measures and is not a usable default |
| `d-balanced-sequence` | Passes all six: cell F1 0.962 | Its table model misses an eighth of the cells of scanned tables (0.875) |

## 6. Licences

Every licence below is what the publisher states on the package or on the model's page; none was checked by a lawyer.

### 6.1 Native libraries and their wrappers

| Component | Version | Licence | Platforms shipped in the package |
|---|---|---|---|
| ONNX Runtime (`Microsoft.ML.OnnxRuntime`) | 1.32.0 | MIT | Windows x64 and arm64, Linux x64 and arm64 with glibc only, macOS on arm64 only |
| PDFium (`bblanchon.PDFium.*`, through `PDFtoImage`) | 152.0.7961 | Apache-2.0 packages of a BSD-3-Clause library | Windows, Linux with glibc or musl, x64 and arm64, macOS |
| `PDFtoImage` | 5.4.0 | MIT | managed |
| SkiaSharp, with `SkiaSharp.NativeAssets.Linux.NoDependencies` | 4.157.0 | MIT | Windows, Linux x64 and arm64, macOS |
| PdfPig | 0.1.16 | Apache-2.0 | managed |

### 6.2 Models

| Model | Used in | Licence stated | Where the ONNX file comes from |
|---|---|---|---|
| docling-layout-heron | a, c, d | Apache-2.0 | The publisher's own ONNX export |
| PP-OCRv5 mobile text detection | c, d | Apache-2.0 | The publisher's own ONNX export |
| PP-OCRv5 mobile text recognition; the same for Latin script | a (Latin), c, d | Apache-2.0 | The publisher's own ONNX exports |
| PP-OCRv5 server text detection and recognition | a | Apache-2.0 | The publisher's own ONNX exports |
| Table Transformer, structure recognition | a, c | MIT for the original model | **A third party's conversion, whose page states no licence.** The product should export the file from the original itself, or host its own copy |
| PP-Structure layout (PicoDet, PubLayNet) | b | Apache-2.0 | A third party's conversion, itself under Apache-2.0 |
| PP-OCRv4 mobile text detection and recognition | b | Apache-2.0 | A third party's conversion, itself under Apache-2.0 |
| SLANet table recognition, English | b, d | Apache-2.0 | A third party's conversion, itself under Apache-2.0. The publisher now offers its own ONNX exports of this model family, which this spike did not try |

All of them may be downloaded, and all but the Table Transformer conversion carry a licence that allows redistribution. None is put in the repository; the product downloads a pack on request and verifies it (design document 05, section 6.3).

Not looked at: the licences of the data the models were trained on. A layout model built on a detector family that is published under the AGPL was seen on the model hub and left out for that reason.

### 6.3 Fonts and pages

The fonts of the generator are under the SIL Open Font Licence 1.1 and are downloaded, not committed. The real pages are downloaded, not committed; their data set is described by its authors as available under CDLA-Permissive-1.0, and the model hub lists its licence as "other". That must be settled before any of those pages is redistributed.

## 7. Decisions

### 7.1 The default pack

**`c-balanced`** — the transformer layout model, the mobile-size text models, and the object table model — is the default pack. `packs/c-balanced.json` is its manifest.

| Against | Why not |
|---|---|
| `a-large` | Better on no measure but Chinese recognition (0.996 against 0.954), at five times the time of a scanned page and over the memory limit |
| `b-compact` | Twice as fast on digital pages, but it finds half the regions of real pages and has no classes for captions, headers and footers |
| `d-balanced-sequence` | The same in everything but tables: better on digital pages, worse on scanned ones. Finding 13 proposes to take the better of the two table models for each kind of page; until that is built and measured on the hand-labelled set, the object model, which is the better of the two on scans and above the bar on both kinds, is the safer single choice |

Two refinements are proposed for WP-5.2 and should be decided on the hand-labelled set, not here: the table model per kind of page (finding 13, 0.997 cell F1 on the generated set), and the server-size recogniser for Chinese only, which would raise Chinese recognition on scans from 0.954 to 0.996 at the cost of the time of section 4.5 for Chinese scans alone.

### 7.2 The form of the manifest

`packs/c-balanced.json` is the manifest of the chosen pack, in the form proposed for `ModelPackManifest` in WP-5.2. It differs from the sketch in design document 05, section 6.3 in four ways, each forced by something the spike met:

| The design says | The manifest has | Why |
|---|---|---|
| One recognition model with its dictionary | A list of recognisers, each naming the languages it serves; `*` serves the rest | No small model reads every script (section 2.1) |
| Normalisation per model | A `kind` per model, which fixes the tensor layout, the normalisation and the decoding, plus the few values that vary within a kind | The five kinds met here differ in far more than mean and deviation: one takes bytes and returns finished boxes, another returns four scales of distance distributions, a third writes HTML tokens |
| A class map | The model's own labels in index order, and a map from each label to a class of the design; a label that is not mapped is dropped | Models have 5, 10, 11 or 17 classes, none of them the ten of the design |
| A dictionary file | A dictionary file, or the configuration file of the model when the publisher keeps the dictionary there, or nothing when it is inside the model file | All three occur |

Every file entry carries `source` (a URL at a fixed revision), `licence` and `sha256`. `fetch-assets.ps1` and the `run` command both refuse a file whose checksum differs.

### 7.3 Pre- and post-processing parameters

These are the values every figure in this report was measured with.

| Stage | Parameter | Value | Note |
|---|---|---|---|
| Render | Resolution; longest side | 200 DPI; at most 4,000 px | As the design. An A4 page is 1,654 × 2,339 px |
| Embedded text | Word box | From the baseline and the point size of the letters: 0.78 of the size above the baseline, 0.24 below | Not from the glyph boxes: see finding 2 |
| Embedded text | Radical code points | Replaced by their unified ideographs | Finding 3 |
| Layout, transformer | Input | The page resized to 640 × 640 without keeping its shape, as bytes; the model returns boxes, labels and scores for 300 queries | |
| Layout, small detector | Input | 608 × 800, scaled to 0–1, ImageNet mean and deviation, red first; the paper made white first | Finding 5 |
| Layout | Confidence; suppression | Regions below 0.4 dropped; of two regions with IoU ≥ 0.5, or one lying 90 % inside the other, the one with the better score stays, a class other than text counting 0.05 more | The containment rule is an addition to the design |
| Layout | List items | Regions of class list that follow each other within 14 pt and share half their width become one list | For models that mark items |
| Digital or scanned | Coverage | Digital when at least 70 % of the area of the text regions holds embedded words | As the design. No page was misclassified |
| Text detection | Input | Longer side at most 1,280 px, sides rounded to multiples of 32, ImageNet mean and deviation, blue first | The publisher's configuration says 960; 1,280 was chosen for 200 DPI pages and not compared with 960 |
| Text detection | Core threshold; line score; growth | 0.3; 0.6; 1.5 | The publisher's values. A core of fewer than 6 px, or thinner than 3 px, is dropped |
| Text detection | Direction of a line | The principal axis of its core, when the core is at least three times as long as thick and within 15° of level | The reference fits a minimum-area rectangle; this is a simpler stand-in. Upright text is not handled |
| Text recognition | Input | Line turned level, height 48 px, width in proportion up to 3,200 px, (value / 255 − 0.5) / 0.5, blue first; 8 lines to a batch, sorted by shape, padded with zeros | The publisher's values |
| Text recognition | Line confidence | Lines below 0.5 dropped | |
| Region assignment | Lines | A recognised line belongs to the region that holds at least half its area | As the design |
| Region assignment | Words | An embedded word belongs to the region that holds its centre; failing that, to a region it is level with and within 1.5 line heights of | The second half is an addition: finding 6 |
| Tables, object model | Input; threshold | The region and 8 pt around it; shorter side to 800 px unless the longer would pass 1,000 px; ImageNet mean and deviation, red first; objects below 0.5 dropped | |
| Tables, object model | Grid | Of overlapping rows (or columns) the best stays; the edge between neighbours moves to the middle of their gap; a spanning cell takes the cells it covers by half; header rows are the leading rows a header object covers by half | |
| Tables, sequence model | Input | The region and 4 pt around it; longer side to 488 px, padded to 488 × 488; ImageNet mean and deviation, blue first | |
| Tables, sequence model | Cell boxes | Shares of the width and height of the table image | Not of the padded square: getting this wrong puts every word in the wrong cell |
| Tables | Words into cells | Object model: the cell that holds the word's centre. Sequence model: the cell box the word overlaps most, or the nearest | The sequence model boxes the text of a cell, not the cell |
| Reading order | Rules | Section 7.4, finding 4 | Replaces the column clustering of the design |
| ONNX Runtime | Sessions | One session per model, 8 threads inside an operation, sequential execution, all graph optimisations, the runtime's memory arena on | Finding 7 |

### 7.4 Findings the design must take up

1. **On Linux the pinned packages do not run together.** `PDFtoImage` 5.4.0 asks for version 4.150.1 of the native SkiaSharp library for Linux; SkiaSharp 4.157.0 refuses to load anything below 4.157 and throws on the first bitmap. Windows is not affected, because there the native library comes with SkiaSharp itself. `SkiaSharp.NativeAssets.Linux.NoDependencies` 4.157.0 is now pinned in the central package list, and a project that renders must reference it. This is the kind of gap risk R-11 names, and it shows that the per-platform pipeline of WP-5.2 is needed from the first day.
2. **PdfPig returns glyph boxes without height for one font.** On the Chinese pages, set in Noto Sans SC (an OpenType font with compact-format outlines), every glyph box came back as a line on the baseline. Words then have no area and sit outside every test of overlap. The baseline and the point size are right, so the pipeline builds word boxes from those. Step 4 must not rely on glyph boxes.
3. **Embedded Chinese text comes back as radicals.** A font shares one glyph between a radical and the ideograph of the same shape, and the PDF maps the glyph to the radical: `⻋` for `车`, `⼈` for `人`. The text looks right and matches nothing in a search. The pipeline replaces code points of the two radical blocks by their unified ideographs, from the table of the Unicode Character Database. One character in the corpus still came out as its traditional form (`戶` for `户`), because the table knows only one ideograph per radical, and the bullet that starts the items of Chinese lists came out as a middle dot (`·` for `•`), by the same sharing of a glyph. The generator writes its PDFs with Skia, the library Chromium-based browsers print to PDF with, so pages saved from a browser are likely to show the same; that was not tried.
4. **Reading order by clustering column extents failed; two ordering rules work.** The first implementation followed step 7 as written: find columns by clustering the horizontal extents of regions, treat full-width regions as separators. A short centred title joined a column and widened it, after which the real columns were taken for full-width regions; one two-column page came out with 5 of 25 pairs right. The implementation that replaced it orders regions by two rules — a region comes before one below it when the two share width; a region comes before one to its right unless a region between the two in height lies across both — and takes the topmost region that the rules allow next. The second rule holds only for regions that stand in columns, that is, when something in the column of the first is level with something in the column of the second; without that, a short heading at the left margin is read before a centred title above it. With these rules every page of the generated set is in perfect order. The variant run without them shows what they are worth.
5. **A small layout model trained only on rendered pages is blind on scans.** The layout model of `b-compact` took every scanned page for one figure. A probe that applied one kind of damage at a time showed the cause: not the turn, not the blur, not the grey paper, but the grain, even at a third of the strength. Making the paper white before detection (everything within three standard deviations of the commonest brightness becomes white) restores it. The transformer model is not affected. The manifest therefore has a `flattenPaper` switch per layout model.
6. **Region boxes cut words off.** The small layout model draws its boxes tight, and the last word of a line often has its centre outside. Left alone, those words become paragraphs of their own and disturb the order. A word that is level with a region and within a line height and a half of it is given to that region.
7. **The memory arena of ONNX Runtime is a trade of memory for speed.** Line images differ in width from batch to batch, and the arena keeps the largest it has seen. On Windows it made scanned pages about two thirds faster; in the Linux container it made no measurable difference and cost 850 MiB (section 4.7). The session pool of WP-5.2 should make it a setting per model and decide its default on the reference worker.
8. **The server-size text models are not usable on a processor.** Section 4.5: the slowest scanned Chinese page takes over a minute and a half with them, and the process passes the memory limit of 3 GiB. The pack that uses them is the quality reference and nothing more.
9. **Some model files make ONNX Runtime print hundreds of warnings on load** about unused initialisers. The log level of a session must be set to errors, or the parser host's output is flooded.
10. **SkiaSharp 4 marks the path-building methods of `SKPath` and one overload of `DrawText` as obsolete.** With warnings as errors the product code must use `SKPathBuilder` and the overload with a text alignment from the start.
11. **The publisher of the text models now offers its own ONNX exports,** each with a configuration file that states the pre- and post-processing values. The product should take its files from there, not from third-party conversions; packs `a`, `c` and `d` already do, for the text models.
12. **Text inside a figure belongs to the figure, unless there is too much of it.** The axis labels and legends of a chart are text inside a figure region. Given to the body, they became paragraphs of their own between real paragraphs: on the real pages, keeping them with the figure raised the region F1 of `c-balanced` from 0.770 to 0.839. But a small layout model on scans sometimes takes a block of text for a figure, and that text was then lost: in a run with this rule alone, `b-compact` read 0.483 of the characters of scanned Chinese pages. A figure region whose text lines cover a quarter or more of its area is therefore not a figure: it is dropped, and its lines are placed as lines without a region are. With both rules `b-compact` reads 0.935 of those characters, and `c-balanced` scores 0.833 on the real pages.
13. **Neither table model is best on every page, and the pipeline knows which is which.** The object model reads the tables of scanned pages almost perfectly (cell F1 0.992) and misses on borderless digital tables (0.840); the sequence model reads every digital table perfectly (1.000) and fails on borderless scanned ones (0.624). The pipeline has decided whether a page is digital or scanned before it reaches step 6. Computed from the two runs, which differ in nothing else, a pack that used the sequence model on digital pages and the object model on scanned ones would score 0.997 over all 21 tables. A pack should be able to name a table model per kind of page.
14. **ONNX Runtime has no build for musl.** The package carries native libraries for Linux with glibc, on x64 and arm64, and none for musl, which Alpine images use; nor for macOS on Intel. The container image of the parser host must therefore be glibc-based. The chiselled Ubuntu base that document 13 of the plan names is; an Alpine base would not be. A development machine with an Intel Mac cannot run the layout pipeline.

### 7.5 Amendments proposed to design document 05

None of these has been made. They are for the review to accept or reject.

| Where | Proposed change |
|---|---|
| 6.2, step 1 | Embedded text is normalised on reading: radical code points become their unified ideographs |
| 6.2, step 4 | For digital regions, word boxes come from baselines and point sizes, not from glyph boxes |
| 6.2, step 3 | Add: a region that lies 90 % inside a kept region is dropped; a model's list items are merged into lists; a manifest may ask for the paper to be made white before detection |
| 6.2, step 5 | Add: an embedded word that is level with a region and within 1.5 line heights of its side belongs to it |
| 6.2, step 7 | Replace the description of column clustering by the two ordering rules of finding 4 |
| 6.3 | A pack names one or more recognition models, each with the languages it serves; a model entry has a kind, its labels and a class map; the dictionary may be a file, a configuration file or inside the model. A fifth, optional kind of entry may follow: see section 8 on page direction |
| 6.2, step 6 | A pack may name one table-structure model for digital pages and another for scanned ones (finding 13) |
| 6.2, step 9 | Text inside a figure region stays with the figure and is not body text, unless it covers a quarter or more of the region, which is then not a figure (finding 12) |
| 6.3, session management | The memory arena is a setting per model |
| 5, parser host | Its image is glibc-based, on x64 and arm64 (finding 14) |
| NFR-QUAL-007 | Define reading-order accuracy as in section 3 of this report, or otherwise; as written it cannot be verified |

### 7.6 The thresholds of design document 05, section 6.2

Every threshold of steps 1 to 7 was used as the design gives it: 200 DPI and at most 4,000 px; regions below a confidence of 0.4 dropped; suppression at an intersection over union of 0.5; a page digital when embedded words cover 70 % of its text regions; a line in the region that holds half of it. None was tuned. They are confirmed only in the sense that the targets were met with them on the generated set; whether other values do better on real documents is a question for the hand-labelled set.

Four values are new and should join `PdfLayoutOptions`, each with a golden test as the design asks: the 90 % containment of step 3, the 14 pt gap within which list items join, the 1.5 line heights of finding 6, and the quarter of a figure's area that text may cover (finding 12).

## 8. What this spike did not do

| Not done | Why | Who or what closes it |
|---|---|---|
| The hand-labelled golden set of 60 pages | It needs a person's choice of documents and a person's labels | A person, before `LayoutAnalyzerGoldenTests` of WP-5.2 can mean anything |
| Quality on real scans | Follows from the above. The generated scans are clean by comparison | The golden set |
| Linux on arm64, measured | No arm64 machine was available. Two pages, a digital Chinese page with a table and a scanned English page, ran with `c-balanced` in an arm64 container under emulation and gave exactly the scores they give on x64, region for region, character for character and cell for cell. That shows the arm64 native libraries load and compute the same; the times (204 s and 431 s a page) are the emulator's and mean nothing | The pipeline matrix of WP-5.2 |
| A real machine of the reference size | The Windows figures are from four performance cores of a laptop with two threads each; the Linux figures from a container with a quota of eight processors on the same laptop | `LayoutThroughputBench` of WP-5.2 on the pipeline's runner, and once on a machine of the reference size |
| Several pages at once | Every figure is one page at a time in one process. NFR-PERF-011 speaks of one worker, which may run several parser hosts; then memory is per process and throughput is shared | WP-5.1 and WP-5.2 |
| Steps 8 and 10 to 13 of the pipeline | Paragraph merging, caption attachment, and everything across pages are logic without a model, and nothing in them was in doubt | WP-5.3 |
| Pages that lie on their side or upside down; upright text | The generated scans are turned by less than a degree. The publisher of the text models offers small models for the direction of a page and of a line; a pack would name them as a fifth kind of entry | WP-5.2 |
| Formulas, footnotes, tables of contents, forms | Not in the generated set | The golden set |
| Languages other than three | The Latin recogniser claims 32 languages; two were tried | The golden set, and the evaluation of WP-5.2 |
| An input that crashes PDFium | None was found or built. Five kinds of broken file were all refused with an error. The crashes of the trial are made by the child on request | Fuzzing in the security tests of a later phase, if wanted |
| A hard limit set by the operating system (job object, control group) | The design names a heap limit and a watchdog, and those were tried | WP-5.1, if the watchdog's overshoot is not acceptable |
| The publisher's own ONNX exports of the table model, its larger layout models, and quantised files | Time. The quantised Table Transformer is a quarter of the size | WP-5.2 |
| A graphics processor | Out of scope: NFR-PERF-011 is about processors | — |

## 9. Reproducing the measurements

```
cd spikes/layout
./fetch-assets.ps1          # models and fonts, 515 MB, each checked against its SHA-256
./measure.ps1               # builds, generates the pages, measures every pack and runs the trial on this machine
./measure.ps1 -Linux        # the same in a Linux container limited to 8 processors and 16 GiB (needs Docker)
./fetch-real-pages.ps1      # sixty real pages with labelled regions
./summarise.ps1             # prints the tables of section 4 from results/
```

`dotnet bin/Release/net10.0/layout-spike.dll run --pack packs/c-balanced.json --models .assets/models --set .work/golden --pages s03 --verbose --diff --dump --overlay .work/overlay` shows one page in full: its regions in reading order, the lines whose text differs from the truth, and a picture of the page with the regions drawn on it.
