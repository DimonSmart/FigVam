# Component Playground — acceptance handoff

The implementation in PR #115 is **partial**. Do not merge until the full specification and CP-01–CP-40 are satisfied.

## Local preparation

Check out feature/component-playground, record git rev-parse HEAD, read AGENTS.md and install the project-required IDD skills if unavailable (https://github.com/DimonSmart/Intent-Driven-Development#quick-start). Use the repository SDK, npm and PowerShell versions. Do not run mutation tests on a production document.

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

Record command exit codes and test totals. For a first targeted verification use dotnet test with filter FullyQualifiedName~ComponentPlayground on the server test project. The two new tests exercise the shared Preview store and real HTTP/MCP server. Install Chromium as required by the CI workflow.

## Current implementation smoke check

1. Create a test document, page, screen, and ordinary component using a Checkbox root; record revision and serialized document.
2. Start two independent Playground sessions at the same revision using start_component_playground (MCP) or POST /api/v1/documents/{id}/preview/sessions with component instead of selection. Check sessionId, temporary screenId/anchorId, version 0.
3. Interact with the first session using simulate_preview, providing sessionId, sessionVersion, operationId, screenId and Change on anchorId. Inspect demoValues and includeImage; verify the second session has not changed. Retry the identical operationId; verify no duplicate effect.
4. Read the synthetic screen layout through the existing session-scoped layout endpoint. Try an invalid override, a stale version, a foreign session owner and ordinary document mutation using a synthetic ID. Verify rejection and unchanged source.
5. Close both sessions (repeat the close). Verify revision, state and document history are unchanged. Test a new session after restart and TTL expiration.

## Remaining implementation and acceptance

Complete the full user specification, not merely the smoke check: source instance projection, specialized templates and role diagnostics; versioned configuration updates, slots, effective values, local behavior and external navigation diagnostics; UI entry points and dedicated workspace, all typed editors, theme/geometry, A/B, inspector, bounded trace; explicit source refresh, lifecycle and resource limits; REST/MCP parity, backwards compatibility and generated API types; authoritative IDD work using required skills.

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
