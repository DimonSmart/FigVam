# Path tool interface evaluation

Date: 2026-12-28. This is a **real local model's tool-choice/argument test against prototype schemas**, not a mock inference, not an actual FigVam server integration and not a general model benchmark. The server/UI integration is tested separately.

## Setup

- Official Qwen3-1.7B Q8_0 GGUF (Qwen/Qwen3-1.7B-GGUF, SHA256 061b54daade076b5d3362dac252678d17da8c68f07560be70818cace6590cb1a).
- llama.cpp b13753 CPU binary, AMD EPYC 9V74, 4 inference threads, no GPU offload, context 4096, tool calling with Jinja, thinking disabled, temperature 0 / seed 123, max output 500.
- Eight matched English tasks, fresh chat per request, three candidate schemas: compact M/L/C/Z string (example included), flat segment objects, nested native anchors. Each edits or creates geometry atomically via set_path. The original geometry for edits is included as the same-format data; no coordinate-by-coordinate tool calls.
- First six tasks require exact command types, coordinates, closure and unchanged coordinates. Last two ask for a natural-language arch/arrow with no given coordinates, judged by explicit shape predicates. A syntactically valid but wrong path is not a pass. A degenerate cubic instead of a straight segment is not structurally correct (even if it visually looks straight). Valid means one tool call, matching name, and geometry parseable/canonicalizable. JSON Schema compliance was also checked separately using jsonschema: all baseline arguments pass schema, including the three flat-segment responses missing command-specific x/y required by geometry grammar.
- Scripts and raw messages/usage included; no retries within baseline. This is a small illustrative sample and not statistically conclusive.

## Results

| Format | Parseable | Correct | Mean output tokens | Mean seconds |
|---|---:|---:|---:|---:|
| Compact path string (M/L/C/Z) | 8/8 | 5/8 | 53.4 | 4.63 |
| Flat segment JSON | 5/8 | 2/8 | 125.5 | 9.18 |
| Nested point/handle JSON | 8/8 | 1/8 | 146.6 | 10.85 |

All formats failed both unconstrained natural-language shapes. One baseline string editing task wrongly modified the start anchor while moving handles; flat JSON confused endpoint/command fields; anchor JSON sometimes emitted handles for all anchors including straight lines or swapped incoming/outgoing.

A second pass refined the string description: explicit command argument positions, open path not Z, copy unchanged coordinates verbatim, separate mixed and closed examples. Same 8 English tasks: **8/8 parseable, 6/8 correct**, all six explicit create/edit tasks passed. Four Russian prompts, same coordinates/tasks: **4/4 parseable, 2/4 correct**; creates passed, both edits failed exact geometry. The refined tool description is in eval_refined.py. These are separate runs, not replacements of baseline data. Mean English output tokens 53.1 and 4.27 s; RU 51.5 and 3.94 s.

## Recommendation

Keep the native anchor model for interactive editor operations, typed REST, validation, undo and persistence. Let MCP read and replace the entire geometry as one compact restricted absolute string, e.g.:

    M 0 0 L 0.3 0 C 0.5 0 0.7 0.8 1 0.8

No per-anchor dragging tools; no arbitrary SVG XML; single contour, M/L/C/Z, normalized coordinates, helpful parser errors. Provide canonical string on read for next edit, and keep shape conversion server-side. Do not claim this makes a 1.7B model good at geometric design: explicit coordinates and simple shape/curve descriptions improved reliability; unconstrained drawing and RU editing remain weak. Prefer higher-capability model for more complex drawings, verify rendered geometry after each call.

## Reproduce

Start llama-server with the official GGUF (see exact model/runner above):

    llama-server -m Qwen3-1.7B-Q8_0.gguf -ngl 0 -t 4 -c 4096 --parallel 1 --jinja --host 127.0.0.1 --port 18088

Run in same network namespace:

    python eval.py
    python eval_refined.py

The baseline script resumes from existing results.jsonl; move/delete it to rerun. Refined script appends to results-refined.jsonl; move/delete first to rerun without duplicates. Both require Python stdlib only. The timing includes request latency and local CPU inference, not real MCP write/render overhead.
