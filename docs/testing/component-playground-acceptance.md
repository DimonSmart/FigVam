# Component Playground — Stage 5 acceptance runbook

Implementation and evidence are tracked in [component-playground-results.md](component-playground-results.md). The durable product contract is [IDD-0034](../../.idd/intent/IDD-0034.spec-component-playground.md), together with its linked Intent owners. Preserve ENG-0013: Playground uses the shared Preview Engine.

## Current review

PR [#121](https://github.com/DimonSmart/FigVam/pull/121) continues issue [#119](https://github.com/DimonSmart/FigVam/issues/119) on branch fix/119-playground-inspection-acceptance. Keep the PR open and do not merge. The results file records the exact code candidate, test evidence, remaining limits and final SHA.

## CI selection

The CI workflow supports explicit server-focused, frontend-focused, playwright-focused and all-suite dispatches. Positive focused runs must execute at least one selected test; an unmatched server filter must fail with “The filter did not execute any tests.” Check the selected job and skipped jobs in the run details.

Minimal selection examples:

    gh workflow run ci.yml --ref fix/119-playground-inspection-acceptance -f suite=server-focused -f 'server_filter=FullyQualifiedName~ComponentPlayground'
    gh workflow run ci.yml --ref fix/119-playground-inspection-acceptance -f suite=server-focused -f 'server_filter=FullyQualifiedName~NonexistentPlaygroundSelection'
    gh workflow run ci.yml --ref fix/119-playground-inspection-acceptance -f suite=frontend-focused -f frontend_filter=document-workspace
    gh workflow run ci.yml --ref fix/119-playground-inspection-acceptance -f suite=playwright-focused -f playwright_file=components.spec.js -f 'playwright_grep=Playground'
    gh workflow run ci.yml --ref fix/119-playground-inspection-acceptance -f suite=all

Run suite=all once after the final functional changes. Report the exact head SHA and inspect every job conclusion. A documentation-only evidence update after the run must identify the tested code SHA.

## Gallery and short smoke

The UI regression invokes docs/examples/create-component-playground-gallery.mjs against an isolated test server. It opens all eight screens in the real editor, checks their rendered layouts and descriptions, then verifies parameter, variant, theme, control-template, Inspect State and session-close scenarios. The test stores browser screenshots as CI artifacts.

Keep performance checks short: 10–20 runtime interactions and 3–5 open/close cycles, plus a small A/B and nested collection smoke when relevant. Record elapsed time and verify closed sessions are gone. Do not run broad or historical benchmarks for this acceptance; benchmark workflows are manually dispatchable, but this task does not require dispatching them.

## Repository policy observations

On the reviewed branch, the GitHub branch-protection API reported main as not protected and the repository rulesets API returned an empty list. No protection or required-check setting was changed. Verify repository policy in GitHub Settings if it becomes available to the reviewer.

Keep the supported runtime boundary: local component behavior and control-owned popups use the shared Preview Engine; arbitrary document overlays and external navigation remain excluded. Do not create a parallel renderer, state engine or property resolver.
