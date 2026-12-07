# Accessibility and languages

**Level:** Beginner → Advanced · **Status:** Available now — the web client in five languages, right-to-left layout, and the automated audit of the top 20 screens (WP-9.11, release R3); the German, French, Spanish and Arabic texts await review by native speakers

## In short

Prism-RAG's web client aims to meet the **Web Content Accessibility Guidelines (WCAG) 2.2 at level AA** (NFR-UX-001) and speaks five languages: English, German, French, Spanish and Arabic, the last written right to left (FR-ADM-013). Every build checks it: an automated accessibility audit runs on the 20 screens people use most, in the light and the dark theme; journeys J1 (a first cited answer) and J3 (building an agent) are completed with the keyboard alone; a pseudo-language shows any text that is not translated; and Arabic is checked for its right-to-left layout. This page states what is covered, how it is checked, and what is known not to be done yet.

## What you can rely on

| Area | What the client does |
|---|---|
| Keyboard | Every action of the top 20 screens is reachable with Tab and Shift+Tab; tabs, menus and lists follow the arrow-key patterns of the WAI-ARIA authoring practices; the agent canvas has its own documented keys (arrow keys between nodes, Enter to configure, `c` to connect, Delete). A **Skip to the main content** link is the first stop of every signed-in page |
| Focus | Focus is always visible; a dialog takes focus when it opens and gives it back when it closes; focus order follows the reading order, right to left in Arabic |
| Labels | Every control has a name a screen reader reads; a setting's explanation is tied to its field as a description |
| Contrast | Text and controls meet the AA contrast ratios in both themes; links use the design system's link colours, which meet them on the dark theme too |
| Announcements | Streaming answers, upload and ingestion progress are live regions; an error is announced as it appears (`role="alert"`) and an empty list or a saved form as a status |
| Motion | With the system's *reduce motion* setting on, nothing animates: the design system's motion tokens are zero and every transition and animation is stopped |
| Size | Chat, the assistant list and the public pages work from **360 px** wide, the navigation folded behind a **Menu** button; the management screens from **1,024 px** (NFR-UX-003) |
| Errors | An error says what failed, what happened, what to do next, and the trace id to quote to support (product 04, section 3, rule 10) |
| Empty states | An empty list says so and what to do next, such as "There are no datasets in this workspace yet. Create a dataset to upload documents and ask questions of them." (NFR-UX-007) |

## The top 20 screens

These are the screens of journeys J1 and J3 and the daily work around them. The audit, the pseudo-localisation check and the right-to-left check visit each one; the list is the one in `tests/PrismRag.UI.E2E/Screens.cs`.

| # | Screen | Address |
|---|---|---|
| 1 | Sign in | `/sign-in` |
| 2 | Forgot password | `/forgot-password` |
| 3 | Home | `/` |
| 4 | Datasets | `/datasets` |
| 5 | Documents of a dataset | `/datasets/{id}` |
| 6 | Chunk viewer | `/datasets/{id}/documents/{documentId}/chunks` |
| 7 | Retrieval test | `/datasets/{id}/test` |
| 8 | Dataset settings | `/datasets/{id}/settings` |
| 9 | Assistants | `/chat` |
| 10 | Chat | `/chat/{assistantId}` |
| 11 | Assistant settings | `/chat/{assistantId}/settings` |
| 12 | Agents | `/agents` |
| 13 | Agent templates | `/agents/templates` |
| 14 | Agent canvas | `/agents/{id}` |
| 15 | Agent runs | `/agents/{id}/runs` |
| 16 | Model providers | `/settings/models` |
| 17 | Profile | `/profile` |
| 18 | Members | `/members` |
| 19 | API keys | `/api-keys` |
| 20 | System status (administrators) | `/admin/status` |

## How it is checked

| Check | Where | When |
|---|---|---|
| Accessibility rules in markup (`jsx-a11y`) | ESLint, `./build.ps1 verify` | Every change |
| Hard-coded and concatenated text, formatting in the browser's language | ESLint rules `localisation/no-hard-coded-text`, `no-concatenated-text`, `no-locale-default-format` | Every change |
| Every key in every language, no unused key, placeholders and plural forms | `LocalizationCompletenessTests` (web unit tests) | Every change |
| Component accessibility in the test DOM | `axe-core` in the web unit tests | Every change |
| WCAG 2.2 AA rules on the top 20 screens, light and dark | `AccessibilityAuditTests` (browser) | `./build.ps1 test-ui`, nightly |
| J1 steps 4–7 and J3 with the keyboard alone | `AccessibilityAuditTests` | `test-ui`, nightly |
| No text outside the resource files on the top 20 screens | `PseudoLocalizationTests` | `test-ui`, nightly |
| Right-to-left layout and snapshots in Arabic | `RtlLayoutTests` | `test-ui`, nightly |
| Chat and public pages at 360 px; management at 1,024 px | `ResponsiveTests` | `test-ui`, nightly |
| J1 and J3 in Chromium, Firefox, WebKit, Chrome and Edge | `BrowserMatrixTests` | Nightly |

The browser audit uses the axe rules (`Deque.AxeCore.Playwright`, development only, MPL-2.0, recorded in [design 08, section 5](../../../design/08-frontend-design.md#5-third-party-libraries)). An automated audit finds about half of what a person finds; release criterion E3-6 also asks for a manual review with a screen reader, which is the release manager's to record.

## Languages

| Language | Code | Direction | Review |
|---|---|---|---|
| English | `en` | Left to right | Source language |
| German | `de` | Left to right | Awaits a native speaker's review |
| French | `fr` | Left to right | Awaits a native speaker's review |
| Spanish | `es` | Left to right | Awaits a native speaker's review |
| Arabic | `ar` | Right to left | Awaits a native speaker's review |

How you choose your language is on [Workspaces and accounts](../guide/workspaces-and-accounts.md#language-region-and-time-zone); how a language is added is on [Adding a language](../contributing/adding-a-language.md).

## Known limits

- The **translations** other than English were written by the project and have not yet been reviewed by native speakers.
- **Messages from the server** — the detail of an error, validation messages, the configuration forms that plugins describe (field titles of node types, connectors, providers) — are in English; the title of every error, and the emails the platform sends, are translated. Plugin names (providers, connectors, channels) are shown as their plugins give them; the built-in node types and agent templates are translated by the client.
- **Previous major versions** of the browsers join the nightly matrix only where the pipeline provides their executables (`PRISMRAG_BROWSER_PREVIOUS_CHROMIUM` and so on); until then the matrix covers the current versions.
- **Visual snapshots** of the right-to-left screens are kept for Windows and Chromium; another platform records its screenshots without comparing them until its own baselines are committed.

## Reporting a problem

Report an accessibility problem as an issue in the repository with the screen, the browser, the assistive technology and what happened; it is treated as a defect of the screen it is on.

## Related

- [Workspaces and accounts](../guide/workspaces-and-accounts.md) · [Adding a language](../contributing/adding-a-language.md) · [Quality gates](../contributing/quality-gates.md)
- Specifications: FR-ADM-013 and NFR-UX-001…007 in [product 02](../../../product/02-functional-requirements.md) and [product 03](../../../product/03-non-functional-requirements.md); [design 08, section 7](../../../design/08-frontend-design.md#7-theming-localisation-accessibility); WP-9.11 in [implementation 10](../../../implementation/10-phase-9-general-availability.md)
