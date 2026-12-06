# Incremental synchronization implementation checkpoint

Baseline revision: `1da0fd65be9b67a7215a0901a7c6a969b326f43e`.

## Verification status

This is an implementation checkpoint, not a completed performance report. The execution environment could not resolve github.com for git checkout and did not provide the .NET SDK. The GitHub connector can write branches and inspect runs but does not expose workflow dispatch. The existing CI workflow is manual/tag-triggered; no release tag or CI trigger policy was changed.

The exact Git blob of `change-impact.ts` (e232175c0a9379d967caf7c36d9340a15336740c) was compiled using standalone TypeScript in strict mode and passed eight isolated assertions under Node 22. These are not the repository Vitest, .NET or Playwright suites.

## Static comparison (not timing measurements)

| Path | Baseline | Candidate |
|---|---|---|
| External property change on an independent inactive screen | Full workspace read, global screen-cache reset | Proven screen-local invalidation, active layer snapshot reused |
| External property change on independent active screen | Full workspace read | Pinned layer and token-usage reads, unrelated caches rebased |
| Ordinary local property ACK and matching SSE | Subscription paused during command; reconnect | Shared serialized confirmation lane; already applied revision skipped |
| Unknown impact, shared definition edit, structural change | Full read | Conservative full read |
| Screen navigation | Existing bounded caches | Existing bounded caches plus revision rebasing for proven independence |

## Unmeasured acceptance items

| Metric | Before | After |
|---|---|---|
| HTTP requests and bytes by scenario | Not measured | Not measured |
| Synchronization latency p50/p95 | Not measured | Not measured |
| Render/layout and model rebuild counts | Not measured | Not measured |
| Cache hit rate, memory and subscription leak checks | Not measured | Not measured |

The original specification requires the same small, medium and large fixtures and the ten synchronization scenarios on both revisions. The existing navigation/mutation benchmark reports are historical evidence, not measurements of this branch. Remaining implementation work includes precise dependencies for shared resources and structural changes, the remaining feature command ACK paths and subscription ownership, and browser/integration coverage. Do not treat the structural comparison as benchmark results or merge on this evidence alone.
