# Document mutation performance

## Environment and reproducibility

- Original main: `e30789bc8f46be24dd5cca7eeb076512d781a6dc`.
- Instrumented baseline: `39c6bde791f3bea9a7018f6ab189a2a6bdca37cb`; production behavior unchanged except metric instrumentation.
- Measured candidate: `79eb590d2a962b7feccdbf95cd3a948430415cf3`.
- [Matched comparison run](https://github.com/DimonSmart/FigVam/actions/runs/47643565822): one GitHub-hosted Ubuntu 26.04 runner, Release .NET 10, SQLite on the runner's local disk. Baseline followed by candidate in separate processes on the same runner. The precise runner CPU model was not collected.
- Reused navigation fixture builder: 100, 1,000, 5,000 and 10,000 nodes, 100 nodes per screen, one screen per page; same fixture shape and a fixed edited screen across sizes. Fixtures include containers, controls, components, tokens, styles, data bindings and assets. Structural scenarios temporarily add nodes then delete them.
- One warm-up and five measured samples per scenario. Mean/median/P95, aggregate throughput, process-wide allocated bytes per sample, metric counts and total transaction hold time are in the raw JSON. With five samples the nearest-rank P95 is the maximum sample, not a robust tail estimate. Parallel throughput is calculated by total commands divided by elapsed sample time; SQLite transaction time sums concurrent transactions.
- Timing includes the command pipeline rather than the UI/HTTP transport. It exercises the shared journal/handler/batch executor used by HTTP and MCP; it does not measure network overhead.
- Comparison uses `FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH=1` for batch operations only on both versions to isolate a baseline SQLite lock issue; all single commands use the actual authorization service. Default benchmark mode uses actual authorization for every scenario.

From the candidate checkout, with .NET 10 SDK and Python 3:

```bash
git worktree add --detach ../figvam-before 39c6bde791f3bea9a7018f6ab189a2a6bdca37cb
cp tests/FigVam.Navigation.Fixtures/DocumentMutationBenchmark.cs ../figvam-before/tests/FigVam.Navigation.Fixtures/
(cd ../figvam-before && FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH=1 dotnet run --project tests/FigVam.Navigation.Fixtures -c Release -- mutations "$PWD/baseline.json" 5)
FIGVAM_BENCHMARK_ISOLATE_BATCH_AUTH=1 dotnet run --project tests/FigVam.Navigation.Fixtures -c Release -- mutations candidate.json 5
python3 docs/performance/document-mutations/compare.py ../figvam-before/baseline.json candidate.json
# Real authorization (default):
dotnet run --project tests/FigVam.Navigation.Fixtures -c Release -- mutations real-auth.json 5
```

The same harness can use more samples for robust tail measurements. The original, unisolated [baseline run](https://github.com/DimonSmart/FigVam/actions/runs/47642317464) terminated at the 5,000-node batch because the second SQLite connection used for final authorization could not acquire its read lock after the writer spilled pages. Its 31 completed rows are retained separately in `initial-baseline-partial.json`; they are not substituted for the matched comparison.

## Matched results

Mean latency in milliseconds; allocation in MiB per sample; counts aggregated over five samples. Batch latency is the entire batch, sequential and parallel scenarios include all commands in the sample. Higher speedup is better.

| Nodes | Scenario | Before ms | After ms | Speedup | Alloc MiB | Recoveries | Full validations | Patches |
|---:|---|---:|---:|---:|---:|---:|---:|---:|
| 100 | SetProperty | 18.92 | 6.19 | 3.06× | 4.2 → 1.1 | 5 → 0 | 15 → 5 | 5 → 5 |
| 100 | SetProperties | 26.37 | 5.26 | 5.01× | 7.6 → 1.1 | 5 → 0 | 30 → 5 | 5 → 5 |
| 100 | Add | 36.46 | 8.95 | 4.07× | 11.1 → 2.1 | 5 → 0 | 45 → 10 | 5 → 5 |
| 100 | Move | 40.29 | 8.45 | 4.77× | 11.3 → 2.3 | 5 → 0 | 45 → 10 | 5 → 5 |
| 100 | Delete | 39.60 | 9.93 | 3.99× | 11.8 → 2.2 | 5 → 0 | 45 → 10 | 10 → 5 |
| 100 | Batch10 | 54.17 | 5.43 | 9.98× | 16.3 → 1.2 | 5 → 0 | 66 → 5 | 10 → 5 |
| 100 | Batch50 | 208.62 | 5.06 | 41.26× | 60.0 → 1.2 | 5 → 0 | 260 → 5 | 10 → 5 |
| 100 | Batch100 | 171.51 | 5.41 | 31.68× | 113.1 → 1.4 | 5 → 0 | 510 → 5 | 10 → 5 |
| 100 | Sequential10 | 94.18 | 57.33 | 1.64× | 41.2 → 11.1 | 50 → 0 | 150 → 50 | 50 → 50 |
| 100 | UndoRedo | 23.02 | 41.06 | 0.56× | 13.6 → 8.3 | 10 → 0 | 35 → 25 | 0 → 0 |
| 100 | ForeignRedo | 14.71 | 11.48 | 1.28× | 6.5 → 3.1 | 5 → 0 | 25 → 15 | 5 → 5 |
| 100 | ParallelSame | 161.21 | 161.92 | 1.00× | 8.2 → 3.1 | 10 → 0 | 30 → 15 | 10 → 10 |
| 100 | ParallelDifferent | 14.45 | 17.55 | 0.82× | 8.2 → 2.2 | 10 → 0 | 30 → 10 | 10 → 10 |
| 1000 | SetProperty | 38.79 | 42.70 | 0.91× | 38.8 → 10.1 | 5 → 0 | 15 → 5 | 5 → 5 |
| 1000 | SetProperties | 58.49 | 56.95 | 1.03× | 69.7 → 10.1 | 5 → 0 | 30 → 5 | 5 → 5 |
| 1000 | Add | 77.49 | 68.36 | 1.13× | 100.6 → 19.6 | 5 → 0 | 45 → 10 | 5 → 5 |
| 1000 | Move | 88.42 | 38.92 | 2.27× | 102.6 → 21.2 | 5 → 0 | 45 → 10 | 5 → 5 |
| 1000 | Delete | 88.10 | 28.67 | 3.07× | 107.2 → 20.3 | 5 → 0 | 45 → 10 | 10 → 5 |
| 1000 | Batch10 | 111.74 | 22.58 | 4.95× | 149.4 → 10.6 | 5 → 0 | 66 → 5 | 10 → 5 |
| 1000 | Batch50 | 347.83 | 15.32 | 22.70× | 548.1 → 10.2 | 5 → 0 | 260 → 5 | 10 → 5 |
| 1000 | Batch100 | 647.80 | 15.61 | 41.50× | 1063.1 → 10.3 | 5 → 0 | 510 → 5 | 10 → 5 |
| 1000 | Sequential10 | 383.95 | 134.65 | 2.85× | 385.6 → 97.0 | 50 → 0 | 150 → 50 | 50 → 50 |
| 1000 | UndoRedo | 75.69 | 52.45 | 1.44× | 86.3 → 48.7 | 10 → 0 | 35 → 25 | 0 → 0 |
| 1000 | ForeignRedo | 55.02 | 26.64 | 2.07× | 59.8 → 27.2 | 5 → 0 | 25 → 15 | 5 → 5 |
| 1000 | ParallelSame | 196.16 | 169.98 | 1.15× | 76.9 → 27.8 | 10 → 0 | 30 → 15 | 10 → 10 |
| 1000 | ParallelDifferent | 55.39 | 16.04 | 3.45× | 77.0 → 19.3 | 10 → 0 | 30 → 10 | 10 → 10 |
| 5000 | SetProperty | 282.09 | 60.41 | 4.67× | 187.5 → 46.2 | 5 → 0 | 15 → 5 | 5 → 5 |
| 5000 | SetProperties | 406.10 | 57.16 | 7.10× | 339.8 → 46.2 | 5 → 0 | 30 → 5 | 5 → 5 |
| 5000 | Add | 534.95 | 102.52 | 5.22× | 492.3 → 90.3 | 5 → 0 | 45 → 10 | 5 → 5 |
| 5000 | Move | 554.31 | 104.31 | 5.31× | 498.8 → 98.8 | 5 → 0 | 45 → 10 | 5 → 5 |
| 5000 | Delete | 657.53 | 109.32 | 6.01× | 524.9 → 95.1 | 5 → 0 | 45 → 10 | 10 → 5 |
| 5000 | Batch10 | 814.21 | 66.62 | 12.22× | 730.3 → 50.8 | 5 → 0 | 66 → 5 | 10 → 5 |
| 5000 | Batch50 | 2377.82 | 62.87 | 37.82× | 2669.5 → 48.4 | 5 → 0 | 260 → 5 | 10 → 5 |
| 5000 | Batch100 | 4334.05 | 64.76 | 66.93× | 5177.8 → 48.5 | 5 → 0 | 510 → 5 | 10 → 5 |
| 5000 | Sequential10 | 2781.23 | 630.03 | 4.41× | 1888.3 → 464.2 | 50 → 0 | 150 → 50 | 50 → 50 |
| 5000 | UndoRedo | 396.03 | 253.48 | 1.56× | 401.9 → 223.7 | 10 → 0 | 35 → 25 | 0 → 0 |
| 5000 | ForeignRedo | 368.31 | 140.04 | 2.63× | 291.9 → 133.3 | 5 → 0 | 25 → 15 | 5 → 5 |
| 5000 | ParallelSame | 579.72 | 235.99 | 2.46× | 375.6 → 133.7 | 10 → 0 | 30 → 15 | 10 → 10 |
| 5000 | ParallelDifferent | 339.38 | 75.19 | 4.51× | 376.0 → 92.3 | 10 → 0 | 30 → 10 | 10 → 10 |
| 10000 | SetProperty | 812.50 | 161.59 | 5.03× | 380.3 → 92.8 | 5 → 0 | 15 → 5 | 5 → 5 |
| 10000 | SetProperties | 1128.24 | 152.50 | 7.40× | 680.8 → 92.8 | 5 → 0 | 30 → 5 | 5 → 5 |
| 10000 | Add | 1434.77 | 228.97 | 6.27× | 990.9 → 181.4 | 5 → 0 | 45 → 10 | 5 → 5 |
| 10000 | Move | 1480.41 | 253.45 | 5.84× | 1003.5 → 198.9 | 5 → 0 | 45 → 10 | 5 → 5 |
| 10000 | Delete | 1902.48 | 242.61 | 7.84× | 1052.0 → 191.1 | 5 → 0 | 45 → 10 | 10 → 5 |
| 10000 | Batch10 | 2349.27 | 161.45 | 14.55× | 1470.0 → 99.9 | 5 → 0 | 66 → 5 | 10 → 5 |
| 10000 | Batch50 | 6395.22 | 157.03 | 40.73× | 5381.1 → 97.3 | 5 → 0 | 260 → 5 | 10 → 5 |
| 10000 | Batch100 | 11658.64 | 149.70 | 77.88× | 10438.4 → 97.4 | 5 → 0 | 510 → 5 | 10 → 5 |
| 10000 | Sequential10 | 7968.57 | 1515.65 | 5.26× | 3790.3 → 934.4 | 50 → 0 | 150 → 50 | 50 → 50 |
| 10000 | UndoRedo | 961.11 | 550.84 | 1.74× | 803.7 → 446.8 | 10 → 0 | 35 → 25 | 0 → 0 |
| 10000 | ForeignRedo | 1024.33 | 357.85 | 2.86× | 584.0 → 265.3 | 5 → 0 | 25 → 15 | 5 → 5 |
| 10000 | ParallelSame | 1705.52 | 431.86 | 3.95× | 755.3 → 268.8 | 10 → 0 | 30 → 15 | 10 → 10 |
| 10000 | ParallelDifferent | 990.10 | 173.96 | 5.69× | 755.7 → 185.5 | 10 → 0 | 30 → 10 | 10 → 10 |

Raw results: [before.json](before.json), [after.json](after.json). Every row also includes median, P95, throughput, summed SQLite transaction time and individual sample timings.

### Scaling

For a fixed 100-node screen, increasing the total document from 100 to 10,000 nodes increased mean SetProperty latency from 18.92 to 812.50 ms before (42.94×) and from 6.19 to 161.59 ms after (26.12×). At 10,000 nodes the absolute saving is 650.91 ms, 80.11% lower latency. Remaining scaling is not constant-time: final document validation, asset checks, cache size estimation and snapshot writing still traverse document data.

### Interpretation

- No journal recoveries during the measured candidate scenarios. Cache cold misses, cross-instance stale revisions, eviction and restart still perform normal recovery.
- Indexed diff reduces collection work from quadratic to expected linear; patch application uses one index and ordered merge (sorting changed insertions is O(k log k)); reverse remains linear in changed entities. Structural comparison handles ordered sequences, keyed maps and nested values. Map enumeration order is not a semantic edit.
- The journal's immediate transaction establishes the current SQLite revision. Publication occurs only after commit; the cache is bounded by entry count and estimated bytes.
- Immutable node positions are reused across scalar edits. Other mutations may rebuild indexes and copy affected collections.
- Duplicate structural validation inside component validation removed. Safe literal Text/text and Text/fontSize edits on a trusted immutable revision use an addressed check; other edits retain full validation. Final journal validation remains independent. Batch history reuses the event patch; distinct grouped undo patches remain separate.
- Foreign Redo reads only UNDONE rows but retains application and complete validation of potentially dependent chains.
- No schema, transport, or history-format changes intended. The large batch authorization re-entry issue is addressed by checking access inside the current write transaction.
- Small scenarios are not uniformly faster: at 100 nodes UndoRedo and ParallelDifferent regressed in this run; at 1,000 nodes SetProperty was slightly slower. These timings require repeated measurements to distinguish fixed costs/runner variance from code regressions. Large UndoRedo improved less than 2×. Do not treat the largest batch speedup as a guarantee for arbitrary edits.
- No CPU sampling profile was captured; the benchmark counters and direct code inspection identify the repeated recoveries, full validations and patches. Asset-byte verification, full final validation, structural edits and redo compatibility checks remain further optimization opportunities.
- The matched comparison predates the final test and cache-index-accounting commit. The separate production-authorization run below measures the final code including cache-index accounting. Full regression status is tracked in the same workflow.

## Real authorization verification

[Run 47644162464](https://github.com/DimonSmart/FigVam/actions/runs/47644162464), candidate `ad90023d72fe8b08f04597c0677d8e449862f076`, completed all 52 benchmark scenarios without error. Environment: .NET 10.0.15, Ubuntu 26.04.1 LTS, 4 logical CPUs. Real authorization was enabled for every command and batch. This is a separate runner, so its numbers are not used in the matched speedup ratios.

| Nodes | SetProperty mean ms | Batch100 mean ms | Recoveries (all measured scenarios) |
|---:|---:|---:|---:|
| 100 | 6.97 | 73.74 | 0 |
| 1000 | 14.51 | 78.76 | 0 |
| 5000 | 80.63 | 115.68 | 0 |
| 10000 | 167.12 | 292.92 | 0 |

Full raw results: [after-real-auth.json](after-real-auth.json).

## Regression verification

- [Focused regression gate](https://github.com/DimonSmart/FigVam/actions/runs/47644702044): 38/38 tests passed, including patch round trips, committed-cache behavior, large-batch authorization, history and node property tests.
- Earlier full server run: 768/769 passed; the sole failure was a test that attempted to mutate the journal callback's previously private state. The callback now receives an immutable shared revision. The test was strengthened to assert that the mutation is rejected, and passes in the focused gate.
- Latest complete server-suite rerun is tracked in [47644162464](https://github.com/DimonSmart/FigVam/actions/runs/47644162464). Both benchmark and full server-suite jobs passed: 773 tests passed, zero failed, zero skipped. Subsequent commits change only the report, benchmark data, comparison script and verification workflow; the focused gate on the updated workflow passed 38/38.
