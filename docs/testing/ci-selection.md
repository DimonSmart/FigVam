# Targeted CI execution

Ready pull requests automatically compile the solution (including frontend and generated API checks); draft PRs skip automatic builds. The ci:core label (or suite=core) runs all isolated Domain/Application unit tests on one Ubuntu runner, with no server, Node.js or Chromium build. Use it for pure core changes; it may coexist with a focused server check when persistence or API behavior is affected. Full suites retain their existing jobs and additionally require the core suite and are run explicitly via workflow dispatch with suite=all, via the ci:all PR label on the next PR update, or automatically on version tags v*. A single ci:server:<VSTest filter> label selects the focused server job on the next update. It can coexist with focused Playwright selection; ci:all supersedes both focused jobs. Remove these labels after verification to avoid repeating costly runs on later commits. Label changes alone do not trigger CI. Existing ci:playwright:<file.spec.js> / ci:grep:<regex> labels keep their previous opt-in semantics. Remove them to return to normal build checks. The three automatically triggered benchmark workflows and two legacy branch verification workflows are now manual only. No tests were removed.

From GitHub Actions, select CI, Run workflow, select the exact branch and suite. Example CLI:

```sh
gh workflow run ci.yml --ref feature/my-change -f suite=core
gh workflow run ci.yml --ref feature/my-change -f suite=server-focused -f 'server_filter=FullyQualifiedName~ComponentPlayground'
gh workflow run ci.yml --ref feature/my-change -f suite=frontend-focused -f frontend_filter=document-workspace
gh workflow run ci.yml --ref feature/my-change -f suite=playwright-focused -f playwright_file=components.spec.js -f 'playwright_grep=Playground'
gh workflow run ci.yml --ref feature/my-change -f suite=all
```

Local core tests: `dotnet test tests/FigVam.Core.Tests -c Release`. Tests that need SQLite, HTTP, MCP, native image codecs or a browser remain in FigVam.Server.Tests or FigVam.Ui.Tests. A core-only result is not sufficient for behavior changes spanning those layers.

Record the exact head SHA and selected scope, not just an overall green status. Focused success is not a full-suite success. The focused server job rejects a selection that executes zero tests. Run affected dependency/contract suites as well as direct tests; use full regression before merging cross-cutting changes (runtime, security, persistence, rendering, command contracts, shared fixtures) or when impact is unknown. A tag build does not replace pre-merge verification. Performance benchmarks remain separately dispatchable; compare before/after for relevant changes.

Before adopting this workflow, verify repository required checks in Settings > Branches / Rulesets: skipped jobs must not be interpreted as executed full-suite passes. Require the build check for ordinary PRs and retain explicit full-run evidence for high-risk merges. Do not remove protection to force a merge.

