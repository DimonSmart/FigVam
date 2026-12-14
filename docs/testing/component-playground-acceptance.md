# Component Playground — Stage 5 acceptance

#115 is merged as a checkpoint, not final acceptance. #119 tracks remaining work; #121 is a focused candidate. Start from the current PR head or latest main after approved merge. See [current evidence and CP matrix](component-playground-results.md), original specification and #119. Preserve all prior acceptance criteria.

## Required execution

Read AGENTS.md, install the prescribed IDD skills (https://github.com/DimonSmart/Intent-Driven-Development#quick-start), and use a separate test store and actual server/Chromium. Record git rev-parse HEAD, SDK, Node/browser version, selected commands, outcomes and counts. Use targeted suites while developing. Existing successful #118 full CI is baseline evidence; do not rerun it merely to verify CI policy. Before final acceptance use suite=all on the exact final candidate and inspect all job conclusions.

```sh
gh workflow run ci.yml --ref <candidate-branch> -f suite=server-focused -f 'server_filter=FullyQualifiedName~ComponentPlayground'
gh workflow run ci.yml --ref <candidate-branch> -f suite=server-focused -f 'server_filter=FullyQualifiedName~NonexistentPlaygroundSelection'
gh workflow run ci.yml --ref <candidate-branch> -f suite=frontend-focused -f frontend_filter=document-workspace
gh workflow run ci.yml --ref <candidate-branch> -f suite=playwright-focused -f playwright_file=components.spec.js -f 'playwright_grep=Playground'
```

The deliberately nonmatching server filter must fail with zero-test diagnostic; all others must execute nonzero matching tests. Check actual run selections and unrelated skipped jobs. Use the existing manual benchmark workflow appropriate to affected paths. Verify Settings > Branches and Rulesets without weakening checks. See ci-selection.md. Normal Ready PR and suite=all already verified at baseline; label-based focused selection verified on #121.

## Acceptance order

Use CP-01–CP-40 ledger in results file, starting with confirmed gaps CP-22/27 and remaining specialized-control matrix CP-14–21. For each supported control exercise native, full and applicable part templates, actual role assignments, mapped/derived/dynamic states, invalid diagnostics and ordinary Preview equivalence. Use real runtime assertions, not screenshots alone. Complete the other unverified scenarios. Record current SHA and exact case evidence rather than upgrading every CP based on a general green run.

Gallery generator: execute on an isolated actual server, inspect all eight screens and their instructions, edit all seven typed parameters, launch existing template and instance sources. Preserve actual screenshots of empty/populated slot, distinct A/B, specialist control, inspector and Inspect State (playground-*.png; full CI publishes these as artifact, focused CI uploads diagnostics). Review actual image content; never treat intended filenames as proof.

Performance: short targeted scenarios per owner instruction. Start with 10–20 sequential interactions and 3–5 open/close cycles, small burst of text/number/viewport, one A/B and nested collection. Record request counts, latencies, allocations/retained memory where measurable, session count and pending reservations before/after. Verify full quota rejects without factory work and concurrent construction is bounded. Reuse #118 regression and earlier relevant benchmarks; no lengthy stress runs unless a regression or critical change warrants it. Do not invent thresholds. For a comparable R-05 allocation test use same 2500-frame document and conditions only when warranted.

Finish IDD owner updates with installed skills, verify REST/MCP/UI/TS contracts, update actual results, final suite=all, applicable targeted benchmarks. No merge or issue closure until DoD and separate owner approval.

---

## Historical local commands and smoke check (still useful; old checkpoint status superseded)

## Local preparation

Check out the current candidate, record git rev-parse HEAD, read AGENTS.md and install the project-required IDD skills if unavailable (https://github.com/DimonSmart/Intent-Driven-Development#quick-start). Use the repository SDK, npm and PowerShell versions. Do not run mutation tests on a production document.

From the repository root:

```powershell
git rev-parse HEAD
dotnet restore FigVam.sln --locked-mode
dotnet build FigVam.sln --no-restore
npm --prefix src/FigVam.Web ci
npm --prefix src/FigVam.Web run generate:api -- --no-build
npm --prefix src/FigVam.Web run generate:api -- --no-build --check
npm --prefix src/FigVam.Web run build
npm --prefix src/FigVam.Web test
dotnet test FigVam.sln --no-build --no-restore
pwsh -NoProfile -File ./run-ui-tests.ps1 -Setup
pwsh -NoProfile -File ./run-ui-tests.ps1 -Test all
```

Record command exit codes and test totals. For a first targeted verification use dotnet test with filter FullyQualifiedName~ComponentPlayground on the server test project. The targeted tests exercise the shared Preview store and real HTTP/MCP server. Install Chromium as required by the CI workflow.

## Current implementation smoke check

1. Create a test document, page, screen, and ordinary component using a Checkbox root; record revision and serialized document.
2. Start two independent Playground sessions at the same revision using start_component_playground (MCP) or POST /api/v1/documents/{id}/preview/sessions with component instead of selection. Check sessionId, temporary screenId/anchorId, version 0.
3. Interact with the first session using simulate_preview, providing sessionId, sessionVersion, operationId, screenId and Change on anchorId. Inspect demoValues and includeImage; verify the second session has not changed. Retry the identical operationId; verify no duplicate effect.
4. Read the synthetic screen layout through the existing session-scoped layout endpoint. Try an invalid override, a stale version, a foreign session owner and ordinary document mutation using a synthetic ID. Verify rejection and unchanged source.
5. Close both sessions (repeat the close). Verify revision, state and document history are unchanged. Test a new session after restart and TTL expiration.

## Remaining implementation and acceptance

Verify the full user specification, not merely the smoke check: source instance projection, specialized templates and role diagnostics; versioned configuration updates, slots, effective values, local behavior and external navigation diagnostics; UI entry points and dedicated workspace, all typed editors, theme/geometry, A/B, inspector, bounded trace; explicit source refresh, lifecycle and resource limits; REST/MCP parity, backwards compatibility and generated API types; authoritative IDD work using required skills.

Create and actually execute the gallery generator on a separate local test store. Include all eight required demo screens. Use actual server/UI tests and separate actor JWT fixtures. Execute every CP-01–CP-40 scenario from the specification; collect screenshots of the empty slot, A/B comparison and interactive specialized template and the load metrics required by section 18.

Update component-playground-results.md with exact tested SHA, environment, commands, exit codes, test names, expected/observed results, evidence, and PASS/FAIL/BLOCKED per criterion. Do not mark an unexecuted or incomplete scenario PASS. Do not merge without explicit user permission.


## Gallery and updated regression entry points

On a running isolated server:

```powershell
node docs/examples/create-component-playground-gallery.mjs <server-url> <local-test-bearer>
```

The script returns the document ID, revision and example IDs. Open that document in the editor. Do not pass real production credentials or print them in reports. The generator is also called by the real-server Playwright test in components.spec.js; run it and all Playground regression cases:

```powershell
npm --prefix tests/FigVam.Ui.Tests ci
cd tests/FigVam.Ui.Tests
npx playwright test components.spec.js --grep "Playground"
```

Build the solution and install browser prerequisites as described above before running this command. The gallery test must pass against the actual server; inspect its eight screens manually and exercise each documented interaction. Capture A/B, empty-slot and real template interaction screenshots and record final CP matrix evidence. When Chromium capture fails, inspect the fixed launch-failure category in the CI log and the attached server.log; do not disable the sandbox or skip failing tests.
