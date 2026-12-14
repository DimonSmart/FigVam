# Component Playground — partial implementation results

Status: **NOT ACCEPTED — WIP**. This report records evidence available when the implementation under test was 3a326271b6ac32ca029b3bae2c068756183964d4. The initial server foundation was ad435092d519f13bb1b1b86dad17750d71beadd8; subsequent API and MCP changes require their own verification. PR: https://github.com/DimonSmart/FigVam/pull/115.

## Environment and observed checks

Local environment: Node.js 22.16 available, no .NET SDK, PowerShell or authenticated git CLI; GitHub git remote DNS unavailable. Source modifications were made using the GitHub connector. Local build, OpenAPI generation, browser/server execution, screenshots and gallery generation were not performed. Required IDD skills were not available; normative changes remain pending.

GitHub Actions initial foundation run https://github.com/DimonSmart/FigVam/actions/runs/49162200848: server restore, build, OpenAPI check and production publish succeeded; frontend build/unit tests and Aspire tunnel job succeeded; server and Playwright jobs cancelled when superseded. Individual command exit codes were not available in the step metadata. These successes do not verify the later API/MCP changes. Run https://github.com/DimonSmart/FigVam/actions/runs/49163238710 (3a326271b6ac32ca029b3bae2c068756183964d4) completed server build successfully; OpenAPI check failed with exit code 1 because the generated schema was stale. The three exact hunks from the actual generator output in job 151236867354 were applied to schema.generated.ts in the subsequent commit. Production publish and server tests were skipped after the contract failure. A passing recheck and full acceptance are not yet confirmed.

Added tests:
- ComponentPlaygroundUsesPinnedIndependentPreviewSessionsWithoutChangingSource
- OrdinaryComponentPlaygroundUsesRealRuntimeAndRendererOverMcpAndRest

No CP scenario is marked PASS without full evidence. BLOCKED below means implementation incomplete and/or required execution not available/confirmed; it does not mean an executed test failed.

| ID | Expected | Status | Observed / remaining |
|---|---|---|---|
| CP-01 | All five UI entry points and separate workspace | BLOCKED | Library menu/detail, authoring and instance entry points added; specialized inspector entry point missing |
| CP-02 | Existing instance, variant, overrides and slots | BLOCKED | Saved instance copying added; tests unverified |
| CP-03 | Seven typed parameter editors and validation | BLOCKED | Typed ValueEditor reused; matrix unrun |
| CP-04 | Base/inherited variants and override provenance | BLOCKED | No complete provenance workflow |
| CP-05 | Individual/all override reset and Base semantics | BLOCKED | Versioned configure, per-value/all reset and restore added; full matrix unrun |
| CP-06 | Switch variants while preserving compatible overrides | BLOCKED | Versioned configuration update added; matrix unrun |
| CP-07 | Light/Dark and resources/background | BLOCKED | Theme input exists; full workflow untested |
| CP-08 | Fixed/Fill/Content, min/max, Grid/Wrap, Auto Layout | BLOCKED | Shared layout used; matrix untested |
| CP-09 | Resize, Fit/100%, scale and scroll | BLOCKED | Workspace added; Fit/100% and scale missing |
| CP-10 | Empty/populated slot and highlight | BLOCKED | Slot editing added; runtime highlight missing |
| CP-11 | Text, Frame, Image and nested component slot entries | BLOCKED | Temporary slot editing added; full matrix unverified |
| CP-12 | Slot reorder/move/remove/restore and stable IDs | BLOCKED | Slot editing missing |
| CP-13 | Invalid slot/resource/cycle rejection | BLOCKED | Slot ownership, source IDs, recursion and resource checks added; full matrix unverified |
| CP-14 | Button, Checkbox, RadioButton, Switch | BLOCKED | One Checkbox smoke test added; full matrix unrun |
| CP-15 | NumericInput interactions and hover | BLOCKED | Real temporary control/template role support added; full matrix unrun |
| CP-16 | TextInput, Slider, ProgressBar and sensitive data | BLOCKED | Full matrix unrun |
| CP-17 | TabControl header templates | BLOCKED | Real temporary control/template role support added; full matrix unrun |
| CP-18 | Select, ComboBox, DatePicker, TimePicker, ColorPicker | BLOCKED | Real temporary control/template role support added; full matrix unrun |
| CP-19 | Partial templates for NumericInput and another role | BLOCKED | Real temporary control/template role support added; full matrix unrun |
| CP-20 | Incomplete/incompatible templates diagnostics | BLOCKED | Role validation and diagnostics added; incomplete static fallback missing |
| CP-21 | Control context properties and bindings | BLOCKED | Template context missing |
| CP-22 | Interactive/Inspect State switching | BLOCKED | Shared interactive workspace added; dedicated mode switching missing |
| CP-23 | Nested occurrence identity and targeting | BLOCKED | Shared runtime used; scenario unrun |
| CP-24 | Dataset collection/group/empty/selection | BLOCKED | Dataset input exists; full scenario unrun |
| CP-25 | Local behavior, overlays and external navigation | BLOCKED | Relevant authored scenarios explicitly rejected |
| CP-26 | Independent A/B copy and comparison | BLOCKED | Store isolation test added; comparison UI missing |
| CP-27 | Effective property/role/occurrence inspector | BLOCKED | MCP runtime reuse; full inspector absent |
| CP-28 | Bounded redacted event log and clear | BLOCKED | Playground log missing |
| CP-29 | Runtime reset, configuration restore, isolated A/B reset | BLOCKED | Runtime restart and initial configuration restore added; A/B reset missing |
| CP-30 | Close and restore editor context | BLOCKED | Workspace absent |
| CP-31 | Pinned revision and explicit refresh after concurrent edit | BLOCKED | Pinning test added; refresh missing |
| CP-32 | No document/history/Undo/Redo/collaboration mutations | BLOCKED | Revision/source checks added; complete scenario unrun |
| CP-33 | Reader/editor/stranger/other actor/MCP grant and revocation | BLOCKED | Store ownership reused; actor matrix unrun |
| CP-34 | Version conflict/idempotency/lost response/rapid updates | BLOCKED | Store regression test added; full scenario unrun |
| CP-35 | TTL/limits/close/browser/server restart | BLOCKED | Store limits reused; full scenario unrun |
| CP-36 | REST/MCP/UI parity and image | BLOCKED | REST/MCP smoke and real UI configuration tests added; unverified |
| CP-37 | Progressive Discovery and compatibility | BLOCKED | Compact MCP start added; full workflow unrun |
| CP-38 | Reject transient IDs/foreign resources/invalid inputs | BLOCKED | Invalid override test added; full scenario unrun |
| CP-39 | Load/resource benchmarks | BLOCKED | Measurements missing |
| CP-40 | Full regression and CI | BLOCKED | Latest CI not confirmed |

**PASS 0 / FAIL 0 / BLOCKED 40.** No visual artifacts or verified gallery. See component-playground-acceptance.md for reproduction. Re-run the whole matrix on the final implementation SHA.

## Follow-up verification and changes

Run 49163852555 (a519a901) confirmed the generated OpenAPI contract. Server test output: 1047 passed, 2 failed, 0 skipped (1049 total). The failures were PreviewRemoteDataTests.ExplicitRefreshEvaluatesRemoteDataAndRetainsOnlyEphemeralPayloads (new RuntimeDocument property serialized private preview data) and OrdinaryComponentPlaygroundUsesRealRuntimeAndRendererOverMcpAndRest (test called a batch-only create_component as a standalone tool). Fixed by excluding RuntimeDocument from JSON and creating the component through execute_batch. The fixes require rerun. Playwright was superseded, not accepted. Follow-up commits a0edb8da and 90a9e03f add temporary full/part/template owners (including tab header assignment), role validation, versioned configuration replacement and initial restore, stable screen/owner identity, MCP management and client session-controller entry points. Tests are added but no PASS is claimed until CI confirms their results. Incomplete template static fallback, full role matrix, source instances, context editor and workspace remain incomplete.

## Workspace continuation

Commits 232c5172 and 31deb998 connect the existing Preview renderer and session controller to the component library and detail panel, including typed temporary parameters, variant selection, template role selection, theme and viewport changes, restore, revision pinning and close. Configuration requests are serialized and document access revocation clears the active context. A real REST/UI regression test is added to components.spec.js. Run 49165515825 confirmed frontend, Aspire tunnel, server build, OpenAPI and production publish at ed4fada7; server/Playwright tests were superseded. Run 49166231142 confirmed frontend at 232c5172; latest UI and regression test need full CI. No CP scenario promoted to PASS. Source instance/control entry points, slots, full context, A/B, event log, gallery, IDD and full acceptance remain incomplete.

## Saved instance and slot continuation

Commits 584e5089 and 6b512a4d add saved-instance projection with stable cloned node IDs, source override precedence and authoring/instance entry points. They add temporary slot items (Source, Text, Frame, Image, Component), validation of ownership, resource scope and recursive dependencies, order/move/remove/reset UI, and regression tests. The nested component picker currently exposes the first 100 definitions; full discovery, live slot highlighting and specialized existing-control source remain incomplete.

Run 49166663635 (06307a87): frontend and Aspire tunnel passed; server build/OpenAPI passed. A server regression test failed at line 833 because it read an initial authored checkbox value from the sparse runtime change dictionary. Corrected to inspect the actual rendered initial value, exercise a Change event and assert that presentation preserves the changed value. The complete test run was superseded. Run 49167290811 (584e5089): frontend and Aspire tunnel passed; server build passed but OpenAPI generator identified the default-false required TypeScript member ignoreSourceOverrides; the exact generated change is applied in the subsequent fix. Run 49167876163 (6b512a4d): frontend and dependent builds failed because strict indexed access detected potentially undefined slot arrays. Corrected with explicit empty-array fallbacks and added a real UI slot test. All new behavior still requires successful CI and acceptance; no CP case is promoted to PASS. IDD skills remain unavailable (see AGENTS.md installation instructions).

## Existing control and interaction journal continuation

The next commits add a bounded server-owned interaction journal with explicit versioned clearing, redacted event metadata (no values, dynamic item keys or error payloads), MCP InspectJournal/ClearJournal and the Preview inspector UI. Existing controls can be used as the Playground source for a selected full/part template or common/individual TabControl header, preserving actual owner properties, child content, other template assignments and per-use overrides. Stable subtree copying is shared with saved instances and screen duplication. A password source control begins with a blank value. New tests cover the actual NumericInput step and bounded journal/clear semantics. Context editing, live slot highlighting, A/B comparison, scoped authored scenarios, complete effective runtime inspection, IDD and full acceptance remain incomplete. The new commits are not accepted until CI verifies them.

## Full CI at f0df9981 and comparison continuation

Run 49169343359: server **1056 passed / 0 failed / 0 skipped**, frontend and Aspire tunnel successful; Playwright **304 passed / 4 failed / 2 skipped**. The Playground variant test timed out on the ambiguous accessible label; added an explicit aria-label. The temporary slot UI regression passed. The other three failures (disclosure gallery, prototype behavior gallery, runtime collection benchmark), and the head-branch MCP discovery benchmark, reported RENDER_UNAVAILABLE despite Chromium install succeeding. Added fixed, sanitized launch-failure classification to investigate rather than weakening sandbox isolation or skipping tests. Root cause not yet established. A/B uses separate session controllers, a read-only rendering of the inactive confirmed session using the common layout/renderer, explicit activation, and release of the inactive session. Theme, viewport and configuration are independent. Zoom/Fit/background are local presentation choices. Tests and full acceptance still required.

Inspect State is now a versioned session operation using the existing semantic part-state projection (Default, Hover, Pressed, Focused and combinations); real actions are rejected while inspection is active. Derived states are still driven by the actual control context, not fabricated flags. Added context editor using actual profile fields, tab title/enabled/placement/default selection, source data binding read-only protection and blank password context, plus dataset selection (first 100 metadata entries only). Added server regressions for inspect mode and NumericInput context and an A/B UI regression. Tab count editing, forced derived-state projection, runtime occurrence inspection, local authored scenarios and full acceptance remain incomplete.

## Continuation: comparison, context, scenarios and inspection

Commits: a975aa61 (A/B, environment), 1f597a9b (Inspect State), 6bb86b42 (context), db4106a9 (local scenario projection), 1bce7b11 (addressed runtime inspector).

Full CI at f0df9981: server 1056 passed, frontend and Aspire successful; Playwright 304 passed, 4 failed, 2 skipped. The new variant test's exact label was corrected; the other three failures and the MCP discovery failure were RENDER_UNAVAILABLE. Chromium installation itself succeeded. The added launch classification is intentionally sanitized; root cause remains unconfirmed. No browser sandbox requirement was relaxed.

CI 49234053094: frontend and Aspire passed, server and Playwright superseded. CI 49235187197: frontend passed, server build passed but OpenAPI verification failed because PreviewScenarioEvent was ordered incorrectly. The generator's reported ordering is applied in the follow-up. Runtime inspector extends the existing behavior inspection endpoint, uses the shared effective-node projection and layout geometry, and highlights a concrete visual occurrence. It does not expose protected TextInput values. Local scenarios remap intra-occurrence control references and reject unsupported external or collection actions atomically; collection-action scenario projection, component-local document-overlay scenarios, fixture overrides and editable initial/runtime variables are not yet completed. Other missing coverage: explicit source refresh, complete derived-state matrix, empty-slot highlighting, full role diagnostics, paginated source discovery, gallery, IDD and acceptance/performance evidence. No CP row is promoted to PASS from an incomplete or superseded run.


## Continuation: source refresh, slot highlighting, demo gallery and recovery

Implementation head before this documentation update: `27bce6dda57b20b66f53e02ce63b0bfb28e2ea64`. Work remains in PR #115, not merged.

- 75314e15 applies the exact generated OpenAPI correction reported by CI 49236075400 (tested SHA 645d4345e73045e3e23412ce2fa37663e136ef4a). That run: frontend/Aspire passed, server build passed, OpenAPI failed; Playwright **305 passed, 3 failed, 2 skipped**. Remaining failures: disclosure controls gallery, prototype behavior gallery, runtime collection benchmark; all reported RENDER_UNAVAILABLE. MCP discovery benchmark 49236075352 also failed to capture. The root cause is not confirmed.
- 1424da4f: explicit source refresh, re-read definition/instance/control assignment on the latest revision, confirmation before discarding A/B configuration, localized diagnostics.
- 8f2e0f21: shared layout occurrence mapping for public slots, highlighting empty and populated slot containers, paginated layout response, browser regression assertions. **CI 49241180124** at 8f2e0f21800fdf2183c301e36d8efc853f6c9461: frontend, Aspire, server restore/build, Chromium installation, generated OpenAPI check and production publish succeeded. Server tests and Playwright superseded by newer commits. This confirms the API generation including the new slotVisualNodes property.
- 3553b929: reproducible eight-screen gallery generator via actual REST/MCP commands, seven public parameter types and test running against an isolated real server. Script syntax was checked; generation, demo rendering and control matrix are NOT yet verified.
- 27bce6dd: preserve a known session across failed reconciliation; explicit retry of definitely expired session keeps the original reset baseline; UI regression for revision refresh, A/B screenshot, sanitized Chromium failure category in browser test output. CI 49242536570 was started; no complete results yet.

### Current acceptance status and outstanding implementation

All CP-01–CP-40 remain **BLOCKED on the final revision** until full scenario evidence is available. The old CP table is historical, not a claim that the features added in later commits are absent. In particular CP-10 and CP-31 now have implementation and browser assertions; CP-26 has comparison UI; CP-25 has local scenario projection with atomic rejection of external actions; CP-27 and CP-28 have runtime occurrence inspection and a bounded journal. CP-40 failed on the previously tested 645d4345 revision as described above; the full matrix on the newer revision is not confirmed.

Known incomplete product scope: full template variant/derived state matrix and incomplete-template fallback, resize handles and independent root size controls, complete role/parameter provenance diagnostics, editable initial/runtime variables and temporary dataset fixtures, collection actions and component-local overlay scenarios, paginated discovery for all available datasets/components, all specialized template interactions and comparison lifecycle verification. Gallery screen contents and all seven public parameter types require execution of the generator against a working server; the gallery is not yet a verified demo. Full performance/resource measurements, all screenshots, CP matrix, IDD and green CI remain mandatory.

Local execution is blocked by unavailable .NET SDK, PowerShell and GitHub git remote DNS; the connector can change repository files and retrieve CI results, but cannot run the local .NET/Playwright suite. IDD skills required by AGENTS.md were not available; no existing Intent owner was modified independently. Install the project-required skills from https://github.com/DimonSmart/Intent-Driven-Development#quick-start and complete the normative update and verification with the prescribed workflow.

Reproduce using component-playground-acceptance.md and the CI links above. No failing tests were disabled, and no browser sandbox settings were weakened. Do not merge until the remaining implementation and acceptance are completed.

## Continuation after d5bd240a

Confirmed CI for d5bd240a (run 49242860731): 1059 server tests passed; frontend, Aspire and Wave 5 Preview Benchmark passed; Playwright: 306 passed, 3 failed, 2 skipped. The three failures returned RENDER_UNAVAILABLE. Investigation found the isolated-document overload of HeadlessPreviewCapture no longer implemented the ordinary seven-argument IScreenCaptureService method, so calls through the interface returned the default stub. Commit 21f3d574 restores the explicit interface implementation and adds regression tests. This is a code-level diagnosis, not yet a confirmed green browser run. The separate MCP discovery benchmark also needs rerunning; its pinned baseline may fail independently.

Additional implementation: 7d0585a (viewport presets and resizable demonstration tab list with stable retained identities); 4dd9e80 (paged component and Dataset discovery); fd2570f (temporary validated JSON fixture and typed initial variable overrides); 2a22bc2 (versioned global runtime variable editing over UI, REST and MCP). Server tests cover isolation, source preservation, type rejection, idempotency and runtime reset. Actual saved TabControl tabs retain their authored count; direct runtime editing of item-scoped variables still requires occurrence-aware addressing. Full verification of these changes is pending CI. No acceptance criterion is marked passed solely because code was committed. The full remaining acceptance matrix, including incomplete-template visual fallback, complete state coverage, collection-local behavior, performance evidence and IDD verification, remains open.


## Continuation after green baseline 0f5794e

CI at `0f5794e7f5e0ee1141eb99951ff0504ca6aceca8` ([49251719972](https://github.com/DimonSmart/FigVam/actions/runs/49251719972)) completed successfully: server **1062 passed / 0 failed / 0 skipped**, browser **309 passed / 0 failed / 2 skipped**, frontend and Aspire tunnel successful. Wave 5 Preview and MCP Discovery benchmarks also passed. This verifies the screenshot dispatch fix, gallery-generation regression and previously added implementation on that revision; it is not acceptance of every CP criterion.

Subsequent implementation:
- `0b98bfe3`: incomplete full-template design projection and explicit missing-role diagnostics; no functional fallback.
- `9d218159`: scoped collection actions and expressions, including local item/group context and rejection of external targets.
- `a2648640`: disposable derived-state inspection (checked/unchecked, disabled, tab selection, disclosure open/closed) with restoration of the Interactive snapshot and bounded memory.
- `8a7de394`: drag/keyboard viewport resize and regression tests for derived states and viewport resizing.
- `2b7447f8`: separate manual template variant inspection from the authored Interactive state mappings, through REST, MCP and the shared projection.
- `98385fa2`: explicit runtime collection occurrence addresses and validation.

CI run 49258743759 reported a failure in the new scoped collection regression: the authored repeater ID did not resolve to the live keyed collection occurrence. The explicit runtime addressing correction in 98385fa2 requires a rerun. Intermediate frontend checks passed; no new full green result is claimed. A regression for manual variant selection and Interactive restoration is included with this update.

Still pending: complete specialized-control and derived-state coverage (including dynamic item states), separate root size controls where appropriate, item-scoped runtime variable editing, supported component-local document overlays beyond control popups, full role/property provenance and radio-group demonstration coverage, authoritative IDD update, CP-01–CP-40 evidence and final resource measurements/screenshots. Required IDD skills and local .NET/browser execution remain unavailable in this environment. No normative Intent owner was edited independently; use the required workflow described in AGENTS.md. Do not merge. The historical table above is not a current feature inventory; no criterion is promoted to PASS without complete final-revision evidence.


## Continuation after failed CI 49260410881

At `3a5569ea`, server tests reported 1064 passed and one failed (ComponentPlaygroundCollectionActionsUseLocalOccurrencesAndBlockExternalTargets: SelectAll rejected the live collection); frontend and browser checks passed. Wave 5, W6 collection and MCP discovery benchmarks passed. Aspire tunnel stop timed out (DCP context deadline exceeded).
- `c4d23ba7`: preserve original structural owners in the transient document, but explicitly limit reachable runtime screens to the synthetic Playground screen. The earlier projection stripped source screens while retaining source nodes, invalidating node ownership during repeater revalidation. Added regression checks for the collection diagnostic and the reachability boundary. Also added bounded Aspire stop retry with actual Down and process-exit checks.
- `6ca6ed29`: independent instance dimensions and sizing modes, with public/bound properties protected, and UI/REST/MCP support.
- `c2e528de`: item-scoped runtime variable editing via validated live occurrence addresses; tests for record isolation, reset and unknown keys. Off-page records without a live occurrence remain read-only.
- `b5e4fa9a`: native peer in the RadioButton demonstration group, actual template assignment/context binding metadata, contract role inspection, and variant names in parameter sources.
- This update fixes CS0136 local-name collisions introduced in b5e4fa9a; adds actual projected scalar layout properties to Playground inspection and tests atomic rejection of external document overlay actions.

CI 49275751007 passed frontend, Aspire tunnel, server build, generated API verification and production publish. Server and browser tests were superseded, with no final test totals. CI 49277962035 passed frontend but failed C# compilation (CS0136 for assignment and tabs); the subsequent correction must be verified. No complete new green run is claimed.

Boundary decision: current model has control-owned popup surfaces but no component-owned document-overlay screen entity. Existing local disclosure popup surfaces remain supported; arbitrary document screens, external Navigate and OpenOverlay actions remain excluded with explicit diagnostics. No external screen is silently admitted or cloned into Playground.

Remaining acceptance: confirm all new regressions and full CI; expand the specialized-control/derived-state interaction matrix and full effective-value provenance including nested/dynamic roles, verify demo cases, CP-01–CP-40 evidence, final performance/resource checks and screenshots. IDD skills still unavailable; see AGENTS.md and the installation link above. Do not mark the historical acceptance matrix PASS or merge solely on the basis of implementation commits.
