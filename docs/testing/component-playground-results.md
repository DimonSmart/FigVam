# Component Playground — Stage 5 acceptance evidence (current)

**NOT ACCEPTED — #119 remains open.** Baseline inspected: main `f3317e8e2b9f1e337cb412456961721c3268986c`, #118 candidate `a98884b729e8ca3665d3cec08248af8a7a814fda`. The original Component Playground specification was recovered and compared against the repository. This is a current implementation inventory and verification ledger, not the historical all-BLOCKED table.

## Executed evidence

- **B**: [full CI after #118](https://github.com/DimonSmart/FigVam/actions/runs/49394795984), server 1073 passed, frontend 236 passed, browser 309 passed/2 skipped; OpenAPI, publish and Aspire tunnel successful. This is baseline evidence, not final candidate evidence.
- **P**: [PR #121 build](https://github.com/DimonSmart/FigVam/actions/runs/49407401824) on `76e72c7d84fd8e4d0cadae20714c0a236df35e05`: successful build and generated API checks; unrelated suites skipped.
- **F**: [focused Playwright](https://github.com/DimonSmart/FigVam/actions/runs/49408372560) on `4822b243229075e453b2894133b40861228adcb0`, components.spec.js / grep Playground: 3 passed, 1 failed, 25.1 seconds of test execution. Successful variant/A-B/refresh test, slot test and >200 inspector occurrence regression. Gallery generator, seven-parameter assertion and real NumericInput increment reached successfully, then Hover checkbox check failed (async controlled input did not change immediately). Corrected test to click and await the confirmed state. **R**: [focused rerun](https://github.com/DimonSmart/FigVam/actions/runs/49409464776) on `33c0846b1f5a81035ed05c19b7f29946453a2ecb` succeeded (4 passed, 29.2 seconds). [R browser artifacts](https://github.com/DimonSmart/FigVam/actions/runs/49409464776/artifacts/16816823914). [Real browser evidence and failure diagnostics](https://github.com/DimonSmart/FigVam/actions/runs/49408372560/artifacts/16816433094) (retention 7 days).
- Earlier full CI [49251719972](https://github.com/DimonSmart/FigVam/actions/runs/49251719972) and successful Wave 5/MCP Discovery benchmarks on 0f5794e are historical only. Earlier collection and preview benchmark results are preserved below. No new long performance run undertaken; changes are narrowly scoped to an existing projection's selection UI.

## CP-01–CP-40

Implementation status is a code-based assessment: I = Implemented, P = Partially implemented (known gap or incomplete requirement). Verification is the full criterion's status against the inspected baseline unless explicitly stated; NOT RUN means no complete scenario evidence, even where an executed subset passed. A FAIL is an observed test failure, not a missing implementation. B/P/F evidence identifiers above refer to actual runs. No row constitutes final acceptance of the PR.

Source/test abbreviations: APP = `src/FigVam.Application/Documents/`; WEB = `src/FigVam.Web/src/`; CPUI = WEB `features/components/playground-configuration.tsx`; VS = WEB `canvas/visual-screen.ts`; STORE = APP `PreviewSessionStore.cs`; DPD = APP `DocumentPreviewData.cs`; PROJ = APP `PreviewRuntimeProjection.cs`; DT = `tests/FigVam.Server.Tests/DocumentPreviewTests.cs` (method prefix ComponentPlayground unless otherwise specified); UI = `tests/FigVam.Ui.Tests/components.spec.js`; MCP = `src/FigVam.Server/Mcp/McpPreviewTools.cs`.

| ID | Requirement | Impl | Verification | Source / observed evidence | Remaining work |
|---|---|---|---|---|---|
| CP-01 | Five entry points / isolated workspace | I | NOT RUN | WEB features/components/components.tsx, component-detail.tsx, VS; UI library/detail path B,F | Exercise menu, authoring, saved instance, actual template inspector entry points |
| CP-02 | Saved instance variant, overrides, slots | I | NOT RUN | APP ComponentPlaygroundInstance.cs; DT CopiesSavedInstanceAndSlotContentWithStableTemporaryIds B | Browser launch from actual saved instance and compare projection |
| CP-03 | Seven typed parameter editors | I | NOT RUN | CPUI ValueEditor; gallery generator and seven definitions B,F | Edit valid/invalid values of all seven types, compare actual rendering |
| CP-04 | Base/inherited variants and provenance | P | NOT RUN | CPUI shows Base/variant/saved/temporary parameter sources; DT configuration test B | Full inherited chain, actual bound-property provenance CP-27 |
| CP-05 | Individual/all reset and Base semantics | I | NOT RUN | CPUI; UI variant/override/restore B,F; DT configuration and saved instance B | All reset plus ignore source override and variant inheritance matrix |
| CP-06 | Preserve compatible overrides across variants | I | NOT RUN | STORE, APP ComponentPlaygroundInstance.cs, CPUI; UI variant regression B,F | Explicit test of existing override surviving compatible variant switch |
| CP-07 | Theme, resources, background | I | NOT RUN | CPUI, VS; DT ConfigurationIsVersionedAndRestoreKeepsOwnerIdentity B | Light/Dark token/style/image resolution and background without mutation |
| CP-08 | Fixed/Fill/Content, min/max, Grid/Wrap, Auto Layout | I | NOT RUN | APP ComponentPlaygroundSizing.cs, DPD; DT RootSizeIsIndependentOfViewportAndProtectsPublicBindings B | Full root/viewport and layout matrix |
| CP-09 | Resize/Fit/100%, scale/scroll | I | NOT RUN | VS, CPUI; UI keyboard viewport resize B,F | Drag, Fit/100%, scroll and scaled hit testing |
| CP-10 | Empty/populated slot and highlight | I | NOT RUN | DPD SlotVisualNodes, WEB features/components/playground-slots.tsx; UI slot test B,F | Review screenshots and explicit populated-slot highlighting |
| CP-11 | Text/Frame/Image/nested component slot entries | I | NOT RUN | APP ComponentPlaygroundSlots.cs; DT SlotsCanBeEditedReorderedAndRestoredWithoutPersistingNodes B; UI Text B,F | Exercise each entry type including actual asset/nested layout |
| CP-12 | Reorder/move/remove/restore and stable IDs | I | NOT RUN | APP ComponentPlaygroundSlots.cs; DT reorder, stable IDs, clear B | Full UI order/move/restore, identity and source verification |
| CP-13 | Invalid slot/resource/cycle rejected | I | NOT RUN | APP ComponentPlaygroundSlots.cs; DT duplicate and recursion rejection B | Foreign asset/resource and invalid slot matrix |
| CP-14 | Button/Checkbox/RadioButton/Switch | I | NOT RUN | APP ComponentPlaygroundTemplate.cs, ComponentPlaygroundContext.cs; DT RadioGroupUsesRealExclusiveSelectionAndReportsContextBindings B | All four native/full/part roles and states in Playground |
| CP-15 | NumericInput input/limits/step/hover | I | NOT RUN | APP ComponentPlaygroundExistingControl.cs; DT NumericPartUsesRealIncrementAndLeavesDocumentUnchanged, ControlContextUsesActualNumericConstraints B; F actual gallery increment succeeded | Full limits, decrement, editable value and hover sequence; finish focused gallery regression |
| CP-16 | TextInput/Slider/ProgressBar/privacy | I | NOT RUN | PROJ redacts sensitive TextInput values; APP ComponentPlaygroundTemplate.cs; normal Preview suite B | Specialized Playground full/part/state matrix; verify no password leakage through every exposed surface |
| CP-17 | Common and individual TabControl headers | I | NOT RUN | APP ComponentPlaygroundExistingControl.cs, ComponentPlaygroundContext.cs; DT DemoTabCountPreservesRetainedIdentitiesAndSource, IndividualHeaderUsesTheExactAuthoredTabAssignment B | Browser verify both header assignments and state mapping |
| CP-18 | Select/ComboBox/DatePicker/TimePicker/ColorPicker | I | NOT RUN | APP ComponentPlaygroundTemplate.cs, DPD popup layout; DT derived disclosure inspection B | All five actual popup, keyboard, role, value and state workflows in Playground |
| CP-19 | NumericInput and another supported part | I | NOT RUN | APP ComponentPlaygroundTemplate.cs; DT NumericPartUsesRealIncrementAndLeavesDocumentUnchanged B, F actual increment | Different supported nonnumeric part, compare native interaction |
| CP-20 | Incomplete/incompatible diagnostics/fallback | I | NOT RUN | APP ComponentPlaygroundTemplate.cs; DT IncompleteFullTemplateIsNotSubstitutedByNativeControl B | Incompatible part and UI visual-only diagnostics |
| CP-21 | Control context, read-only bindings | I | NOT RUN | APP ComponentPlaygroundContext.cs; DT ControlContextUsesActualNumericConstraints, RadioGroupUsesRealExclusiveSelectionAndReportsContextBindings B | All applicable context fields/assignments in UI |
| CP-22 | Interactive/Inspect State/return without actions | P | NOT RUN (full matrix) | STORE, VS discoverStateTargets, CPUI; DT DerivedInspectionDoesNotDispatchEventsAndRestoresInteractiveValues, InspectStateUsesVisualFlagsWithoutExecutingRuntimeEvents, ManualVariantDoesNotReplaceInteractiveTemplateMappings B; gallery Hover and return R PASS | #121 additionally removes 128-target cutoff and pages functional parts, extends real browser regression to 129 buttons; new candidate needs rerun. Verify all supported dynamic states and A/B isolation |
| CP-23 | Nested repeated occurrence identity and targeting | I | NOT RUN | DPD, PROJ, APP ComponentPlaygroundInstance.cs; DT collection occurrence test B | Target nested/repeated and dynamic role occurrence in UI/REST/MCP |
| CP-24 | Dataset fixture/group/empty/selection | I | NOT RUN | DPD; WEB features/components/playground-data.tsx; DT CollectionActionsUseLocalOccurrencesAndBlockExternalTargets, FixtureAndInitialVariablesAreTemporaryAndTyped B | Full grouping/empty/selection/fixture flow against actual gallery |
| CP-25 | Local behavior, variables, external diagnostics | I | PASS (B, agreed boundary) | APP ComponentPlaygroundExistingControl.cs, DPD, STORE; DT RemapsLocalScenariosAndBlocksExternalNavigation, RuntimeVariableIsVersionedAndResetIndependently, CollectionActionsUseLocalOccurrencesAndBlockExternalTargets B | Reverify on final candidate; only control popup surfaces, no external document overlays |
| CP-26 | Independent A/B including theme/slot/runtime | I | NOT RUN | VS, STORE; UI different variants/sessions B,F; DT UsesPinnedIndependentPreviewSessionsWithoutChangingSource B | Change theme, slot, runtime in each side and verify other side |
| CP-27 | Actual property provenance and addressed inspector | P | NOT RUN | PROJ InspectEffectiveNodes, DPD InspectEffectiveNode, CPUI, VS; DT ControlContextUsesActualNumericConstraints and RootSizeIsIndependentOfViewportAndProtectsPublicBindings B; F >200 occurrence regression PASS | Baseline silently truncated at 200; #121 fixes reachability and visual/runtime/surface/role IDs. Remaining: actual authored and effective property provenance, binding/runtime variable/collection address, selected visual template/dynamic part (not merely owner) |
| CP-28 | Bounded redacted journal and clear | I | PASS (B) | STORE, MCP, CPUI; DT JournalIsBoundedRedactedAndClearedWithoutChangingRuntime verifies 100 limit, redaction, idempotency, clear/version | Reverify on final candidate |
| CP-29 | Runtime reset/config restore/one side | I | NOT RUN | STORE, VS; DT ConfigurationIsVersionedAndRestoreKeepsOwnerIdentity and RuntimeVariableIsVersionedAndResetIndependently B, UI restore B,F | Explicit isolated runtime/configuration reset of B |
| CP-30 | Close and restore complete editor context | I | NOT RUN | VS closePreview; UI library return B,F | Every source and selection/viewport/panel restoration |
| CP-31 | Pin revision, explicit refresh, deletion | I | NOT RUN | VS, STORE; UI pinned/new revision refresh B,F | Concurrent source deletion and failure/recovery cases |
| CP-32 | No source/history/Undo/Redo/collaboration mutation | I | NOT RUN | STORE, APP ComponentPlaygroundInstance.cs, DPD; DT UsesPinnedIndependentPreviewSessionsWithoutChangingSource and multiple serialized-source assertions B; UI source unchanged B,F | Explicit compare command history, Undo/Redo, collaboration event stream after all operations |
| CP-33 | Reader/editor/stranger/other actor/MCP grant/revoke | I | NOT RUN | STORE, src/FigVam.Server/Documents/PreviewSessionsController.cs, MCP; #118 authorization audit and DT SessionUsesOneAuthorizedRevisionAndNeverMutatesTheDocument B | Playground-specific actor/grant/revocation matrix |
| CP-34 | Stale version/op ID/lost response/rapid changes | I | NOT RUN | STORE, WEB canvas/preview-session-controller.ts; DT ConfigurationIsVersionedAndRestoreKeepsOwnerIdentity, WEB tests/preview-session-controller.test.ts B | End-to-end lost response and rapid updates with no duplicate effects |
| CP-35 | TTL, quotas, close, browser close/server restart | I | NOT RUN | STORE; DT StartAdmissionIsBoundedAcrossActorsAndRollsBackOnFailureOrCancellation, ComponentPlaygroundStartCorrelationClosesBeforeDuringAndAfterRegistration, IdleSessionsExpireAndCapacityEvictionDoesNotTouchTheDocument B | Actual browser close/restart, retained resource measurements CP-39 |
| CP-36 | REST/MCP/UI parity and image | I | NOT RUN | MCP, DPD, src/FigVam.Server/Mcp/HeadlessPreviewCapture.cs; DT/McpPreviewResultConsistencyTests.cs and ordinary Playground MCP regression B, UI B,F | Same configuration and action across all three, exact effective values and image |
| CP-37 | Progressive Discovery / compatibility | I | NOT RUN | MCP; existing MCP regression suite B | Playground-specific discover→inspect→interact workflow and legacy call shapes |
| CP-38 | Transient ID/foreign resources/invalid inputs | I | NOT RUN | STORE, APP ComponentPlaygroundSlots.cs; DT invalid config/slot and source unchanged B | Explicit document mutation with synthetic ID, cross-document asset and privilege checks |
| CP-39 | Targeted resource/performance scenarios | P | NOT RUN | STORE admission/reservation regression B; historical benchmarks below | Short text/number/viewport bursts, 10–20 interactions, 3–5 open/close, A/B + collection/nesting, compare counts/retained memory and latency; full quota factory-call guard and bounded concurrent starts; repeat allocation test only if justified |
| CP-40 | Full regression CI | I | PASS (B only) | B all applicable jobs green, 2 browser skips; P build green, F focused failed | Final suite=all on exact completed candidate, relevant short benchmarks |

## Prioritized remaining work

1. CP-27: address actual visual occurrences and server-owned authored/effective provenance; do not infer origin from equal values or expose secrets. Add repeat/nested/template and dynamic popup tests. CP-22: #121 addresses inspect-state reachability; verify supported derived/dynamic states.
2. CP-14–21: specialized-control matrix across native/full/part/template/state/context and ordinary Preview parity. CP-01–13, CP-23–26, CP-29–38: execute the missing targeted scenarios in the table rather than reimplementing existing features.
3. Gallery: generated eight screens and seven parameter definitions confirmed by B; F reaches actual part interaction on an isolated server. Inspect all eight, actual instructions and behavior, persistent user-accessible demo only after validation on intended test store. Do not equate generator source with visual acceptance. F artifact reviewed: empty/filled slot, distinct A/B, NumericInput and highlighted late occurrence are actual browser PNGs. R successfully exercises Inspect State and returns to Interactive; inspect R PNGs.
4. CP-39: use reduced scenario sizes per owner performance instruction. R-05 admission guard is confirmed by B; comparable post-fix allocation measurement not available. No evidence of new regression, no repeated expensive benchmarks without specific cause.
5. IDD: reviewed owners IDD-0004 (editor/workspace), 0005 (shared layout/geometry), 0006 (component/parameter and theme contracts), 0007 (temporary prototyping/data), 0008 (nonmutation/history/collaboration), 0010 (REST and contract compatibility), 0016 (MCP), 0025/0026/0031 (tab/header/control template and disclosure semantics), 0030 (popup vs document-overlay boundary), 0032 (local scenarios and runtime variable provenance), 0033 (collection addresses and off-page read-only). None explicitly mention Playground in the inspected baseline. Update actual owners via required IDD workflow after final semantics are verified; no independent normative edits. Preserve ENG-0013 unified Preview engine. No new product limits or alternate runtime.
6. Final acceptance: resolve missing checks, record final SHA, run suite=all, focused resource checks and verify all jobs and artifacts. Do not merge without explicit owner approval.

## CI policy and audit closure

#115 remains merged checkpoint; #116 remains merged, [verification report](https://github.com/DimonSmart/FigVam/pull/116#issuecomment-7715622762); #117 closed with [final report](https://github.com/DimonSmart/FigVam/issues/117#issuecomment-7715623717); #118 remains closed and #120 merged. F and R confirm the label-triggered playwright-focused selector ran only four selected tests and did not run unrelated jobs; R all four passed. Manual server positive/no-match, frontend selection, manual benchmark and protection checks remain pending. main protected=false, rulesets API empty, detailed branch protection request returned 403; owner must verify Settings > Branches and Rulesets. Connector lacks workflow dispatch. Google OAuth real provider callback explicitly excluded, not passed. Microsoft.Bcl.Cryptography 10.0.2 still reports NU1903; patched 10.0.16 available, dependency remediation separate.

## Environment and blockers

Local environment: Node 22.16, no .NET SDK, PowerShell, authenticated gh CLI; GitHub git remote DNS unavailable. Connector can edit files, create PRs, inspect CI and select Playwright by existing labels, but cannot run arbitrary/manual workflows. Required IDD skills not installed; follow AGENTS.md and https://github.com/DimonSmart/Intent-Driven-Development#quick-start; do not imitate required workflow. Browser access to a local FigVam instance not available. Neither final acceptance nor merge is authorized by this partial verification.

---

# Historical checkpoint records (superseded as current inventory)

The following preserves the original implementation history and old verification statements; dates/SHAs refer to earlier checkpoints only. The current matrix above supersedes the old all-BLOCKED table.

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
