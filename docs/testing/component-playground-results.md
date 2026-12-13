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
| CP-01 | All five UI entry points and separate workspace | BLOCKED | UI not implemented |
| CP-02 | Existing instance, variant, overrides and slots | BLOCKED | Definition source only |
| CP-03 | Seven typed parameter editors and validation | BLOCKED | Start-time validation only; UI absent |
| CP-04 | Base/inherited variants and override provenance | BLOCKED | No complete provenance workflow |
| CP-05 | Individual/all override reset and Base semantics | BLOCKED | Configuration mutation/reset missing |
| CP-06 | Switch variants while preserving compatible overrides | BLOCKED | Configuration update missing |
| CP-07 | Light/Dark and resources/background | BLOCKED | Theme input exists; full workflow untested |
| CP-08 | Fixed/Fill/Content, min/max, Grid/Wrap, Auto Layout | BLOCKED | Shared layout used; matrix untested |
| CP-09 | Resize, Fit/100%, scale and scroll | BLOCKED | Workspace absent |
| CP-10 | Empty/populated slot and highlight | BLOCKED | Slot editing/highlight missing |
| CP-11 | Text, Frame, Image and nested component slot entries | BLOCKED | Slot editing missing |
| CP-12 | Slot reorder/move/remove/restore and stable IDs | BLOCKED | Slot editing missing |
| CP-13 | Invalid slot/resource/cycle rejection | BLOCKED | Full configuration validation missing |
| CP-14 | Button, Checkbox, RadioButton, Switch | BLOCKED | One Checkbox smoke test added; full matrix unrun |
| CP-15 | NumericInput interactions and hover | BLOCKED | Specialized templates missing |
| CP-16 | TextInput, Slider, ProgressBar and sensitive data | BLOCKED | Full matrix unrun |
| CP-17 | TabControl header templates | BLOCKED | Specialized templates missing |
| CP-18 | Select, ComboBox, DatePicker, TimePicker, ColorPicker | BLOCKED | Specialized templates missing |
| CP-19 | Partial templates for NumericInput and another role | BLOCKED | Specialized templates missing |
| CP-20 | Incomplete/incompatible templates diagnostics | BLOCKED | Explicit unsupported source rejection only |
| CP-21 | Control context properties and bindings | BLOCKED | Template context missing |
| CP-22 | Interactive/Inspect State switching | BLOCKED | Workspace/mode switching missing |
| CP-23 | Nested occurrence identity and targeting | BLOCKED | Shared runtime used; scenario unrun |
| CP-24 | Dataset collection/group/empty/selection | BLOCKED | Dataset input exists; full scenario unrun |
| CP-25 | Local behavior, overlays and external navigation | BLOCKED | Relevant authored scenarios explicitly rejected |
| CP-26 | Independent A/B copy and comparison | BLOCKED | Store isolation test added; comparison UI missing |
| CP-27 | Effective property/role/occurrence inspector | BLOCKED | MCP runtime reuse; full inspector absent |
| CP-28 | Bounded redacted event log and clear | BLOCKED | Playground log missing |
| CP-29 | Runtime reset, configuration restore, isolated A/B reset | BLOCKED | Existing restart only; full scenario missing |
| CP-30 | Close and restore editor context | BLOCKED | Workspace absent |
| CP-31 | Pinned revision and explicit refresh after concurrent edit | BLOCKED | Pinning test added; refresh missing |
| CP-32 | No document/history/Undo/Redo/collaboration mutations | BLOCKED | Revision/source checks added; complete scenario unrun |
| CP-33 | Reader/editor/stranger/other actor/MCP grant and revocation | BLOCKED | Store ownership reused; actor matrix unrun |
| CP-34 | Version conflict/idempotency/lost response/rapid updates | BLOCKED | Store regression test added; full scenario unrun |
| CP-35 | TTL/limits/close/browser/server restart | BLOCKED | Store limits reused; full scenario unrun |
| CP-36 | REST/MCP/UI parity and image | BLOCKED | REST/MCP smoke test added; UI absent |
| CP-37 | Progressive Discovery and compatibility | BLOCKED | Compact MCP start added; full workflow unrun |
| CP-38 | Reject transient IDs/foreign resources/invalid inputs | BLOCKED | Invalid override test added; full scenario unrun |
| CP-39 | Load/resource benchmarks | BLOCKED | Measurements missing |
| CP-40 | Full regression and CI | BLOCKED | Latest CI not confirmed |

**PASS 0 / FAIL 0 / BLOCKED 40.** No visual artifacts or verified gallery. See component-playground-acceptance.md for reproduction. Re-run the whole matrix on the final implementation SHA.

## Follow-up verification and changes

Run 49163852555 (a519a901) confirmed the generated OpenAPI contract. Server test output: 1047 passed, 2 failed, 0 skipped (1049 total). The failures were PreviewRemoteDataTests.ExplicitRefreshEvaluatesRemoteDataAndRetainsOnlyEphemeralPayloads (new RuntimeDocument property serialized private preview data) and OrdinaryComponentPlaygroundUsesRealRuntimeAndRendererOverMcpAndRest (test called a batch-only create_component as a standalone tool). Fixed by excluding RuntimeDocument from JSON and creating the component through execute_batch. The fixes require rerun. Playwright was superseded, not accepted. Follow-up commits a0edb8da and 90a9e03f add temporary full/part/template owners (including tab header assignment), role validation, versioned configuration replacement and initial restore, stable screen/owner identity, MCP management and client session-controller entry points. Tests are added but no PASS is claimed until CI confirms their results. Incomplete template static fallback, full role matrix, source instances, context editor and workspace remain incomplete.
