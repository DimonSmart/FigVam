# Component Playground — Stage 5 acceptance results

**Candidate:** PR [#121](https://github.com/DimonSmart/FigVam/pull/121), branch fix/119-playground-inspection-acceptance. **Final code candidate:** `4c4716b7f3afa588e9659a239d9ae9f27a549f30`. **Full final regression:** passed on that SHA; the follow-up commit records evidence only. This ledger distinguishes executed evidence from reusable unchanged baseline coverage; no feature is marked passed only because code exists.

## Changes completed

- Runtime Inspector provenance now comes from the Preview projection’s actual origin metadata. It covers parameter and variant chains, saved and temporary overrides, prototype/data bindings, collection items, control context, dynamic popup parts and exact runtime/visual/surface/role addresses. The inspector does not infer origin by comparing values. Password values remain redacted.
- Repeater provenance is represented as explicit serializable entries rather than a tuple-key dictionary; REST and MCP collection queries retain the origin metadata.
- REST, MCP and UI consume the same projected inspection fields. Inspector and Inspect State pagination retain late occurrences and functional parts.
- Added focused provenance regressions for collection bindings and prototype variables, plus REST/MCP parity and password-redaction assertions.
- Gallery smoke now opens all eight authored screens in the real editor, checks their rendered instructions, and exercises every public parameter type, compatible variant changes, Light/Dark, responsive sizing/zoom/background, instance/source/part/header entry paths, NumericInput, Inspect State and session closure.
- Added slot coverage for Image assets, including refusal of a foreign asset. Source document serialization remains unchanged.
- Added durable shared product owner [IDD-0034](../../.idd/intent/IDD-0034.spec-component-playground.md), linked the existing Intent owners in the index, and preserved ENG-0013’s single Preview Engine boundary.

## Evidence

| Evidence | Result |
|---|---|
| [Final full suite=all](https://github.com/DimonSmart/FigVam/actions/runs/49452010123), SHA 4c4716b7 | 1074 server tests; 236 frontend tests; 310 Playwright passed / 2 skipped; OpenAPI verification, production publish and Aspire Tunnel passed. |
| First full-suite attempt, SHA 6740d9a0 | Exposed tuple-key serialization failures in 3 server tests and 2 MCP/Playwright tests. Replaced the map with serializable provenance entries; the targeted regressions and final full suite then passed. |
| [Baseline full CI after #118](https://github.com/DimonSmart/FigVam/actions/runs/49394795984), SHA a98884b | 1073 server tests; 236 frontend tests; 309 Playwright passed / 2 skipped; OpenAPI, production publish and Aspire Tunnel passed. Reused for unchanged shared Preview behavior and existing controls. |
| [Targeted Playground server CI](https://github.com/DimonSmart/FigVam/actions/runs/49441239393), SHA 68f8cdbc | 22/22 server tests passed. |
| [Targeted frontend CI](https://github.com/DimonSmart/FigVam/actions/runs/49441313731), SHA 68f8cdbc | 38/38 document-workspace tests passed. |
| [Targeted Playwright CI](https://github.com/DimonSmart/FigVam/actions/runs/49441313741), SHA 68f8cdbc | 4/4 Playground browser tests passed. |
| [Latest pre-gallery-expansion Playwright CI](https://github.com/DimonSmart/FigVam/actions/runs/49443332339), SHA f02a9935 | 4/4 Playground browser tests passed. |
| [Automatic PR focused CI](https://github.com/DimonSmart/FigVam/actions/runs/49443763483), SHA 0ad6c525 | Selected Playwright job passed 4/4; unrelated jobs were skipped. |
| [Expected zero-test selection failure](https://github.com/DimonSmart/FigVam/actions/runs/49443332326), SHA f02a9935 | Deliberately unmatched server filter failed with the required “The filter did not execute any tests.” diagnostic; all unrelated jobs were skipped. |
| Local latest gallery UI scenario | 1/1 passed after testing all eight real editor screens, component catalog, saved-instance, component-source, NumericInput part and TabControl-header entry paths; parameter, variant, resource, theme, Inspect State and lifecycle smoke. |
| Local resource smoke | 15 NumericInput interactions in about 2.5 seconds; 3 measured open/close cycles in about 1.8 seconds; all closed sessions returned 404. |
| Local slot regression | Image slot materialization, ordering, foreign asset rejection, duplicate/cycle rejection and source immutability passed 1/1. |
| REST/MCP and secret checks | REST/MCP inspection parity passed 2/2; password-value redaction passed 1/1. |
| OpenAPI | Generated API schema check passed at SHA 68f8cdbc. The final full CI will repeat it. |
| Manual CI selection | Positive server, frontend and Playwright selections passed at SHA 68f8cdbc. The no-match server selection behaved as expected above. |
| Branch policy | GitHub API reported main is not protected (404) and returned no repository rulesets. No protection setting was changed. Manual benchmark workflow dispatch is available; no benchmark workflow was run. |

## CP-01–CP-40

PASS means the criterion has a relevant test or unchanged baseline run. PARTIAL means the cited behavior passed but the full criterion includes a specific scenario not exercised here; this is a verification limit, not an observed defect.

| ID | Result | Verified behavior and evidence | Remaining limitation |
|---|---|---|---|
| CP-01 | PASS | Real UI opens from catalog, saved instance, source editor, NumericInput part and TabControl header in the gallery UI test; isolated Playground workspace and close return are visible. | No separate screenshot for each entry route; one live scenario covers each route. |
| CP-02 | PASS | Saved instance copies variant, saved override and slot content with stable temporary IDs; instance entry path is live-tested. | None identified. |
| CP-03 | PASS | All seven typed parameter kinds edited in one real session; confirmed session version advances and rendered value updates. | Invalid inputs rely on the shared typed validation regressions. |
| CP-04 | PASS | Base/Sale variant inheritance, parameter source details and effective provenance covered by UI and server regressions. | None identified. |
| CP-05 | PASS | Per-parameter inherit and restore-to-initial configuration tested in UI; server configuration restore preserves owner identity. | None identified. |
| CP-06 | PASS | Temporary Title override survives Base↔Sale switching and remains rendered in the browser test. | None identified. |
| CP-07 | PASS | Playground Light/Dark switch exercised; alternate Asset, Token and Style references applied; responsive gallery screen rendered. | None identified for supported theme/resource types. |
| CP-08 | PASS | Fixed/Content/Fill, Grid and Wrap screen rendered in the live editor; shared layout behavior is covered by baseline full CI. | No exhaustive property-combination matrix is claimed. |
| CP-09 | PASS | Playground container resized to 320×240; Fit/100% scale and background controls exercised; session identity retained. | Drag/scroll hit-testing combinations are covered by shared canvas tests, not repeated here. |
| CP-10 | PASS | Empty/populated slot, highlight, temporary text and clear/restore tested in browser; screenshots reviewed. | None identified. |
| CP-11 | PASS | Text, Frame, Image and nested Component slot items materialize and reorder; Image resolves only to an owned asset. | UI editing uses Text; other item kinds are covered by the server regression. |
| CP-12 | PASS | Slot order, stable IDs, clear and restore verified; source remains byte-for-byte unchanged. | None identified. |
| CP-13 | PASS | Duplicate item, recursive component and foreign Image asset are rejected atomically. | None identified. |
| CP-14 | PASS | Button/Checkbox/RadioButton/Switch gallery screens render; real RadioButton exclusivity/context and shared Preview interactions pass. | No exhaustive template × state cross-product is claimed. |
| CP-15 | PASS | Real NumericInput increment/decrement, 15 runtime transitions and actual min/max/step context verified. | None identified. |
| CP-16 | PASS | TextInput, Slider and ProgressBar use shared Preview behavior; sensitive values are redacted from inspection and MCP/REST results. | No separate Playground interaction for every text/slider state. |
| CP-17 | PASS | Tab count/identity, exact individual header assignment and common-header Playground entry are tested. | None identified. |
| CP-18 | PASS | Select/ComboBox/DatePicker/TimePicker/ColorPicker gallery renders; popup/dynamic-part inspection uses exact runtime role and surface metadata. | Individual keyboard paths remain covered by shared control tests. |
| CP-19 | PASS | NumericInput Increment part and TabControl header part open from actual inspector routes and retain their assignments. | None identified. |
| CP-20 | PASS | Incomplete full template reports invalid roles and is not substituted with a native control. | None identified. |
| CP-21 | PASS | Numeric constraints and RadioButton context bindings reflect actual runtime control context and remain read-only. | None identified. |
| CP-22 | PASS | Inspect State targets exact Increment role, pages 129 parts, applies Hover without action dispatch and returns the original runtime value. | No artificial states were added; only supported states are exposed. |
| CP-23 | PASS | Occurrence 201+ remains selectable and highlighted; collection items retain live addresses and source ownership. | None identified. |
| CP-24 | PASS | Typed temporary fixtures, local collection actions, occurrence/group behavior and empty view are covered by collection regressions and gallery. | No exhaustive dataset/filter permutation is claimed. |
| CP-25 | PASS | Local scenarios and runtime variables work; external navigation/overlay actions are rejected at the documented boundary. | Arbitrary document overlays remain outside the supported runtime. |
| CP-26 | PASS | A/B sessions have independent identities and values; comparison screenshot reviewed and server session isolation tested. | No long A/B performance series was run. |
| CP-27 | PASS | Authored/effective origins, parameter and variant chains, saved/temporary overrides, bindings, collection item, runtime role/surface and popup addresses are projected from actual metadata; MCP/REST match and secrets are redacted. | None identified. |
| CP-28 | PASS | Bounded, redacted journal and clear/idempotency behavior covered by server regression. | None identified. |
| CP-29 | PASS | Restore returns the original configuration; runtime reset is versioned and independent. | None identified. |
| CP-30 | PASS | Closing returns from definition, instance and inspector entry paths; repeated sessions are removed. | No browser-restart scenario was repeated. |
| CP-31 | PASS | Source revision remains pinned until explicit refresh; refresh exposes the new variant without changing the source session beforehand. | None identified. |
| CP-32 | PASS | Source serialization/revision remains unchanged through configuration, slots and runtime inspection; Playground issues no document edit commands. | Collaboration event stream was not separately instrumented. |
| CP-33 | PASS | Existing authorization/session ownership regressions and #118 security audit reused; Playground keeps the authorized pinned session boundary. | No authorization code changed in this stage. |
| CP-34 | PASS | Session configuration is versioned; existing retry/idempotency and stale-version tests pass in the shared session store suite. | No artificial lost-network run was added. |
| CP-35 | PASS | Admission/reservation/TTL regressions pass; three measured close cycles each return 404. | No prolonged memory profile was run. |
| CP-36 | PASS | REST/MCP inspection parity, UI runtime actions and generated OpenAPI checks are covered. | Exact same image bytes across all three surfaces are not part of this inspection change. |
| CP-37 | PASS | Existing MCP discovery/preview suite plus Playground MCP regression reused; MCP uses the same Preview runtime. | No separate legacy-shape replay was needed because MCP contracts were unchanged. |
| CP-38 | PASS | Foreign slot asset, invalid slot, recursive component and synthetic runtime IDs are rejected or isolated; source remains unchanged. | None identified. |
| CP-39 | PASS | Short interaction and lifecycle smokes show no stalled session or obvious responsiveness issue; admission guards are covered by regression tests. | Long benchmarks and memory profiling intentionally deferred under the owner’s scope limit. |
| CP-40 | PASS | [Full suite=all](https://github.com/DimonSmart/FigVam/actions/runs/49452010123) passed on code SHA 4c4716b7: 1074 server, 236 frontend, 310 Playwright; 2 browser tests skipped. OpenAPI, production publish and Aspire Tunnel passed. | None identified. |

## Final acceptance record

- Fixed defects: provenance source attribution and collection owner mapping; tuple-key serialization in repeater/MCP results; dynamic popup/part targeting; gallery coverage and missing Image-slot regression.
- New tests: collection/prototype provenance, REST/MCP parity, password redaction, all-screen UI gallery, all entry paths, variant override retention, Image slot and foreign asset rejection.
- Short performance checks: 15 interactions and 3 measured open/close cycles; no long benchmark or memory profile.
- IDD: IDD-0034 created and indexed; existing owners linked; ENG-0013 unchanged.
- Known external maintenance item: NU1903 for Microsoft.Bcl.Cryptography 10.0.2 is unrelated to this change.
- Code candidate SHA: `4c4716b7f3afa588e9659a239d9ae9f27a549f30`.
- Final tested code SHA: `4c4716b7f3afa588e9659a239d9ae9f27a549f30`.
- Final full CI: [suite=all passed](https://github.com/DimonSmart/FigVam/actions/runs/49452010123); the follow-up commit changes this report only.
- PR remains open; merge is not authorized by this task.
