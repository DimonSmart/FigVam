# Follow-up against a real FigVam MCP server

This follow-up used a local development FigVam Server built from the in-progress Path implementation, isolated temporary storage, a local development identity and a legitimate per-document MCP token. Real Streamable HTTP MCP calls initialized a session, listed the 144 tools then exposed the relevant tool only to Qwen3 1.7B Q8. The model was given the discovered Path schema/hint and exact live screen/node IDs. No manual argument repair or retries were performed. Every accepted geometry was read back from MCP get_node and canonically compared to expected commands.

Six matched English tasks (the six explicit-coordinate tasks from baseline eval.py). Three passes:

| Variant | Server accepted | Structurally correct stored path | Mean output tokens | Mean seconds |
|---|---:|---:|---:|---:|
| Real generic create_node/set_node_properties, initial prompt | 2/6 | 1/6 | 135.2 | 14.32 |
| Real generic commands, clarified prompt/top-level args and normalized vs screen position | 5/6 | 2/6 | 120.0 | 12.57 |
| Prototype typed create_path/set_path with required top-level pathData, model output dispatched to real generic commands | 6/6 | 4/6 | 125.8 | 11.08 |

The last variant is a prototype **model-facing façade**, not a claim that the two tools were already published in the server during the test. It sends exactly model-supplied arguments, using deterministic field mapping into the existing commands. Its six placements were correct. One additional arch had a redundant zero-length L after the cubic: visually equal but structurally not exact. The endpoint edit was accepted but unchanged. No hidden geometry repairs or retries. The first run exposed the generic properties ambiguity: name or expectedRevision appeared inside properties and was correctly rejected. In the clarified run the model omitted optional pathData once, creating the default shape; the typed façade makes it required. The initial result records' placement flag was computed against canonical number objects rather than their value fields; do not use that flag for initial-run scoring. Geometry scores were unaffected. The refined and typed runs use the corrected placement check.

Each trial uses a freshly bootstrapped temporary document and unique UUIDs. The server changed development builds between some runs (mostly hint and discovery refinement). This is an exploratory comparison, not a fully controlled statistical benchmark.

Real convert_shape_to_path succeeded independently in all three trials (ellipse became four cubic segments, node ID preserved). Server PNG render was unavailable in this specific instance because the matching Playwright Chromium was not installed. The separate browser/renderer testing in the implementation task is the place to verify visual rendering; no visual capture is claimed here.

Recommendation: on top of existing generic commands provide small typed convenience tools create_path and set_path that route to exactly the same implementation with required pathData. No per-point mouse operations, separate storage or duplicate command logic. Keep generic commands available. Use the same access, validation, transaction, revision and receipt behavior. For larger tasks, a stronger model is still recommended.

The raw JSONL files contain model messages, exact tool arguments, receipts, readback and usage, not credentials. The model runner and server bootstrap are in the scripts. The harness requires an existing compiled development server and llama.cpp + model files as documented in ../README.md. Run from the workspace parent containing figvam-path-editor, figvam-sdk and path-ab (scripts in path-ab; eval.py from parent report). start_live.sh takes live_eval_baseline.py, live_eval_refined.py or live_eval_typed.py. Its token is an isolated dummy development-only token.

## Published dedicated tools verification

After actual create_path/set_path were implemented, repeat the six tasks using their real tools/list definitions. No façade/mapping: model-generated arguments are executed directly by the final local MCP server. The server exposes the usual optional document targeting and receipt arguments.

- **4/6 accepted, 3/6 structurally correct**; all 4 accepted placements correct.
- Triangle, mixed straight/cubic, and adjusting both handles succeeded exactly.
- The model appended Z to an open cubic, correctly rejected by the parser (closed contour needs more anchors in V1). One endpoint edit was accepted unchanged. In the last task pathData itself was right but the model erroneously set targetDocumentId to its nodeId; the server correctly rejected DOCUMENT_SCOPE_MISMATCH. Do not weaken document authorization to accommodate this. The additional optional fields are a likely source of model-side complexity.
- The result is lower than the minimal prototype, but still more correct geometry than either observed generic variant. Do not promise perfect 1.7B performance. These six small trials are sensitive to exact prompt and UUIDs. No argument repair or retry.
- Real ellipse conversion again accepted. Separately the implementation's browser/renderer test verified real PNG and marker-free Preview; the root harness did not have the renderer installed and explicitly records its unavailability.

The actual model output/receipt/readback is in live-results-published.jsonl, reproduction script live_eval_published.py. Local server's pathData discovery now reports a compact default string too.
