# Provenance

Original HEAD: 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898
Pre-existing uncommitted changes: tests/FigVam.Ui.Tests/fixtures.js, tests/FigVam.Ui.Tests/playwright.navigation.config.js, tests/FigVam.Ui.Tests/screen-navigation.bench.js, docs/performance/screen-navigation/exploratory-baseline.md and exploratory JSON results; prior Factory cancellation moved temporary state to results. Preserve these as pre-existing, not Factory changes.

Pending owner: idd-engineering-change. Authorization: complete request.md section 12 requests durable engineering constraints to prevent repeated navigation performance problems. Before: managed engineering paths clean at HEAD.

Engineering owner completed: success; added ENG-0009 and updated INDEX allocator. Mechanical validation: canonical names/headings, sections, applicability, index rows and allocator checked; no archive; git diff --check passed. Original request section 12 authorizes the new navigation guardrail. No other Engineering rules changed.

Pending owner: idd-intent-change. Authorization: original request sections 9 and 12; operation add, existing owner IDD-0013; before state is original HEAD.

Product owner completed: operation add, existing owner IDD-0013. Added requested local navigation performance targets and reproducible browser verification, preserving security, integrity and API/MCP contracts. Existing operational goals remain unchanged. The full request and implementation-specific architecture remain authoritative in request.md; architecture details are not product intent.

Effective preflight boundary: Engineering management success and Product Intent covered. No new product decision is required. Existing security, revision history, collaboration, editing and layout contracts remain in force. Existing exploratory work is pre-existing; it is not the required baseline. Original baseline remains 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898.

Pending Worker 1: load generator task in plan.md; scope test infrastructure and performance measurement documentation only, no production changes before baseline; pre-existing exploratory artifacts must be preserved. Original HEAD unchanged. Authorized current IDD changes: ENG-0009, engineering INDEX and IDD-0013; no other managed changes. Await trusted terminal before checkpoint.

Worker 1 checkpoint closed: trusted normal terminal, authorized files tests/FigVam.Navigation.Fixtures/* and docs/performance/screen-navigation/fixtures.md; verified baseline remains 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898 and no production changes. Required Small/Medium/Large and custom deterministic checks completed. Pending Worker 1 resolved.

Pending Worker 2: browser benchmark harness task in plan.md; test infrastructure and performance documentation only, no production changes before baseline; preserve pre-existing exploratory artifacts. Original baseline unchanged; Worker 1 completed. Await trusted terminal before checkpoint.

Worker 2 checkpoint closed: trusted normal terminal and authorized benchmark/doc paths confirmed; baseline unchanged. Small smoke and Medium first open verified; full baseline remains outstanding, including instrumentation. Pending Worker 2 resolved.

Pending Worker 3: baseline measurement and profiling task in plan.md; no production optimization before baseline; retain pre-existing exploratory artifacts and original fixtures. Diagnostic instrumentation isolated from unchanged timing build. Await trusted terminal before checkpoint.

Recovery: prior Worker 3 terminated abnormally with usage limit; host confirms no active prior Writer. Task completion remains unconfirmed. Existing baseline artifacts and report are partial and preserved; production tracked files remain unchanged, original HEAD unchanged. Continue the same pending Task by reconciling actual evidence, never assuming prior terminal success.

Pending recovery Worker: baseline measurement and profiling Task in plan.md; before state includes partial docs/performance/screen-navigation/baseline outputs, baseline.md and baseline-profile.patch plus benchmark harness changes. Scope remains test infrastructure and performance documentation only; no production optimization before baseline. Await trusted terminal before checkpoint.

Recovery Worker checkpoint closed: trusted normal terminal. Scope verified: measurement harness, tests and docs/performance only; no tracked src changes; original HEAD unchanged. Small has 600 samples. Medium/Large matrices remain incomplete with concrete evidence, preserved for replanning; Medium run stopped by Root after one sample and recorded honestly. Prior interrupted Worker 3 and recovery pending entries are resolved by this checkpoint.

Pending Worker 4: fresh Planner task Medium 02 baseline and Large extended opening; authorized scope measurement infrastructure and documentation only, no production changes; baseline unchanged. Await trusted terminal before checkpoint.

Worker 4 returned trusted normal terminal after explicit user steering; Medium 02 stopped during first measured iteration, 0 samples, partial JSON and Large 900-second timeout preserved; temporary sleep prevention removed. The prior Task is superseded, not completed; no Worker completion count. The exact user steering is in answers.md and authorizes moving to optimization using existing baseline. Original request and baseline unchanged.

Pending Worker 5: fresh Planner document-state cache task, user steering in answers.md authorizes production work and accepts current baseline; original HEAD unchanged. Authorized implementation, tests and performance report; preserve prior artifacts. Await trusted terminal before checkpoint.

Worker 5 checkpoint closed: trusted normal terminal. Scoped src/FigVam.Infrastructure/Documents changes, tests/FigVam.Server.Tests/DocumentStateCacheTests.cs and performance evidence. Original HEAD unchanged; existing user artifacts preserved. Release build and 39 targeted tests passed; cache limited by entry count and serialized-weight estimate, SQLite revisions and authorization remain checked. Small comparison n=8: 3125 to 804 ms median; Medium n=1: 194.1 to 24.6 s. No 100x claim. Pending Worker 5 resolved.

Pending Worker 6: Planner task shared source nodes and eliminate recursive Layers HTTP; authorized src, tests and measurement docs; preserve previous work and original HEAD. Await trusted terminal before checkpoint.

Recovery: Worker 6 ended with usage-limit error; Supervisor reports no prior Writer running. Completion is unconfirmed; its partial changes are preserved. Current tracked frontend diff hash: 5b10f53d6398353f79408113bafd586683cdefbc; original HEAD unchanged. Reconcile and finish the same pending Task without treating interrupted work as completed.

Pending recovery Worker 6: same saved Task in plan.md; scope source nodes, Layers, related tests and bounded comparison. Existing partial implementation and all other artifacts must be preserved. Await trusted terminal before checkpoint.

Recovery Worker 6 checkpoint closed: trusted normal terminal, authorized frontend, UI tests and performance report verified; original HEAD unchanged. Prior interrupted Worker 6 and recovery pending entries resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 7: Planner task isolate local navigation from Workspace synchronization; authorized frontend, related tests and bounded comparison documentation. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Worker 7 checkpoint closed: trusted normal terminal, authorized frontend, UI tests and performance report verified; original HEAD unchanged. Pending Worker 7 resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 8: Planner task bounded Layout reuse across pagination; authorized relevant implementation, tests and bounded comparison documentation. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Worker 8 checkpoint closed: trusted normal terminal, authorized Layout implementation, tests and measurement report verified; original HEAD unchanged. Pending Worker 8 resolved. Existing historical revision test regression explicitly remains for follow-up. No unapproved managed Intent/Engineering edits reported.

Pending Worker 9: investigate and resolve historical revision cache test regression; authorized relevant implementation and tests. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Worker 9 checkpoint closed: trusted normal terminal, authorized journal and historical regression tests verified; original HEAD unchanged. Pending Worker 9 resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 10: bounded frontend screen model cache; authorized relevant implementation, tests and bounded comparison. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Worker 10 checkpoint closed: trusted normal terminal, authorized frontend, tests and measurement report verified; original HEAD unchanged. Pending Worker 10 resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 11: indexed bounded revision Read Model for structural navigation queries; authorized relevant implementation, tests and bounded comparison. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Worker 11 checkpoint closed: trusted normal terminal, authorized server implementation, tests and measurement report verified; original HEAD unchanged. Pending Worker 11 resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 12: bounded Large diagnostic and targeted confirmed bottleneck fix; authorized relevant implementation, tests and bounded comparison. Existing changes and original baseline retained. Await trusted terminal before checkpoint.

Recovery: Worker 12 ended with usage-limit error; Supervisor reports no previous Writer running. Completion is unconfirmed. Preserve existing Large diagnostic before.json and all prior changes; original HEAD remains 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898. Pending recovery Worker: same saved Task in plan.md, authorized relevant implementation, tests and bounded comparison. Await trusted terminal before checkpoint.

Recovery Worker 12 checkpoint closed: trusted normal terminal, authorized domain implementation, tests and measurement report verified; original HEAD unchanged. Prior interrupted Worker 12 and recovery pending entries resolved. No unapproved managed Intent/Engineering edits reported.

Pending Worker 13: reuse immutable-revision diagnostics and bounded Large comparison; authorized relevant implementation, tests and performance report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Worker 13 checkpoint closed: trusted normal terminal, authorized diagnostics implementation, tests and measurement report verified; original HEAD unchanged. Pending Worker 13 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 14: bounded Large warm navigation profiling and targeted frontend correction if supported; authorized relevant implementation, tests and measurement report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Worker 14 checkpoint closed: trusted normal terminal, authorized frontend implementation, tests and measurement report verified; original HEAD unchanged. Pending Worker 14 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 15: bounded Canvas DOM rendering optimization and Large comparison; authorized relevant implementation, tests and measurement report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Worker 15 checkpoint closed: trusted normal terminal, authorized frontend implementation, tests and measurement report verified; original HEAD unchanged. Pending Worker 15 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 16: final bounded benchmark comparison, memory examination and report; authorized relevant implementation if needed, tests and measurement report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Worker 16 checkpoint closed: trusted normal terminal, authorized benchmark harness and measurement report verified; original HEAD unchanged. Pending Worker 16 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 17: optimize Large initial Layout paging and compare; authorized relevant implementation, tests and measurement report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Recovery: Worker 17 terminated with usage limit; native host confirms previous Root and Worker are not running. Completion is unconfirmed. Preserve partial screen-layout.ts, screen-layout.test.ts and layout-concurrency benchmark artifacts, all earlier changes and original HEAD 90fc72ddfbb0a95e4c63272089d46dc6f3ab8898. Pending recovery Worker: same saved Task in plan.md; authorized relevant implementation, tests and performance report. Await trusted terminal before checkpoint.

Recovery Worker 17 checkpoint closed: trusted normal terminal, authorized Layout implementation, tests and measurement report verified; original HEAD unchanged. Prior interrupted Worker 17 and recovery pending entries resolved. No unapproved managed Intent/Engineering edits reported. git diff --check reports pre-existing CRLF whitespace in Factory state and earlier test changes; preserve for final verification.

Pending Worker 18: bounded Large first Layout response profiling and targeted correction if supported; authorized relevant implementation, tests and report. Original baseline unchanged; preserve all previous work. Await trusted terminal before checkpoint.

Worker 18 checkpoint closed: trusted normal terminal, authorized domain projection, tests and measurement report verified; original HEAD unchanged. Pending Worker 18 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 19: final 30-sample Large comparison, saved JSON and report; no production or managed IDD changes. Preserve existing baseline and all artifacts. Await trusted terminal before checkpoint.

Worker 19 checkpoint closed: trusted normal terminal, authorized benchmark artifacts and report verified; original HEAD unchanged. Pending Worker 19 resolved; no production or managed Intent/Engineering edits reported.

Pending Worker 20: bounded investigation and possible targeted improvement of cross-page Large first transition, relevant implementation, tests and report. Original baseline unchanged; preserve all artifacts. Await trusted terminal before checkpoint.

Worker 20 checkpoint closed: trusted normal terminal, authorized frontend, tests and report verified; original HEAD unchanged. Pending Worker 20 resolved; no unapproved managed Intent/Engineering edits reported.

Pending Worker 21: make performance summary reproducible from saved JSON and update report; measurement scripts and report only. Preserve existing results. Await trusted terminal before checkpoint.

Worker 21 returned BLOCKED without edits: Root checkpoint accidentally retained prior TaskRelated headers before the remaining Task, creating a packet mismatch. Removed only those stray headers; the remaining task and Planner-selected IDD-0013 are unchanged. No Worker completion attributed; pending task remains for explicit continuation.

Recovery: previous Worker 21 returned BLOCKED without edits and terminated; native host confirms no active prior Writer. The task remains uncompleted. Reconciled remaining plan, completed checkpoints, saved baseline and Git changes; preserve all measurement artifacts. Pending recovery Worker 21: same task, measurement summary script and report only; await trusted terminal before checkpoint.

Recovery Worker 21 checkpoint closed: trusted normal terminal, authorized summary script, generated summary/charts and report verified; original HEAD unchanged, previous measurements preserved. Prior blocked Worker 21 and pending recovery resolved; no managed Intent or Engineering edits attributed.

Pending Worker 22: bounded trace and evidence-based optimization of first Large screen transition; authorized relevant frontend implementation, tests and report. Preserve all earlier artifacts, original HEAD unchanged. Await trusted terminal before checkpoint.

Worker 22 checkpoint closed: trusted normal terminal, authorized frontend, tests and report verified; original HEAD unchanged. Pending Worker 22 resolved; no managed Intent or Engineering edits attributed.

Pending Worker 23: diagnose final UI test timeout and fix confirmed regression; authorized relevant application, test infrastructure and focused tests. Preserve prior evidence and original baseline. Await trusted terminal before checkpoint.

Worker 23 checkpoint closed: trusted normal terminal, authorized fixture diagnostic and focused checks verified; original HEAD unchanged. Pending Worker 23 resolved; no managed Intent or Engineering edits attributed.

Pending Worker 24: investigate and fix confirmed collaboration UI timeout; authorized relevant implementation, fixture and focused checks. Preserve all prior evidence and original baseline. Await trusted terminal before checkpoint.

Worker 24 checkpoint closed: trusted normal terminal, authorized collaboration test correction and focused checks verified; original HEAD unchanged. Pending Worker 24 resolved; no managed Intent or Engineering edits attributed.

Pending Worker 25: investigate and fix confirmed paginated Layers test failure; authorized relevant implementation, fixture and focused checks. Preserve prior evidence and original baseline. Await trusted terminal before checkpoint.

Worker 25 checkpoint closed: trusted normal terminal, authorized editor test correction and focused checks verified; original HEAD unchanged. Pending Worker 25 resolved; no managed Intent or Engineering edits attributed.

Pending Worker 26: investigate superseded source-node browser regression; authorized relevant frontend or fixture and focused checks. Preserve baseline and prior evidence. Await trusted terminal before checkpoint.

Worker 26 checkpoint closed: trusted normal terminal, authorized layer-move test change and focused checks verified; original baseline unchanged; no managed Intent/Engineering edits attributed.

Pending Worker 27: investigate node-delete browser failures; authorized relevant frontend or fixtures and focused checks. Preserve baseline and prior evidence. Await trusted terminal before checkpoint.

Worker 27 checkpoint closed: trusted normal terminal, authorized node-delete fixture and focused checks verified; original baseline unchanged; no managed Intent/Engineering edits attributed.

Pending Worker 28: investigate node-metadata browser timeout; authorized relevant application or test fixture and focused checks. Preserve baseline and prior evidence. Await trusted terminal before checkpoint.

Worker 28 checkpoint closed: trusted normal terminal, authorized node-metadata fixture and focused checks verified; original baseline unchanged; no managed Intent/Engineering edits attributed.

Pending Worker 29: investigate node-reorder and related test fixtures, no production changes; preserve baseline and prior evidence. Await trusted terminal before checkpoint.

Worker 29 checkpoint closed: trusted normal terminal, authorized reorder/reparent fixtures and focused checks verified; original baseline unchanged; no production or managed Intent/Engineering edits attributed.
