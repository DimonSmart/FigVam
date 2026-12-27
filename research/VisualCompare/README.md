# VisualCompare — bounded screenshot motion experiment

An isolated .NET 10 library, not referenced by FigVam.sln or any production
project. No native dependencies. The experiment asks whether screen comparison
can report **where and in which direction to correct an existing element**, not
merely report different pixels. This is a research prototype, not a normative
product specification. The repository's IDD plugin was not installed in the
experiment environment: https://github.com/DimonSmart/Intent-Driven-Development#quick-start

## Reproduce

From this directory, with .NET 10 SDK and Python 3, Pillow, NumPy and DejaVu Sans
fonts installed (the fixture paths use standard Linux font locations):

```sh
dotnet build VisualCompare.Experiment -c Release
dotnet VisualCompare.Experiment/bin/Release/net10.0/VisualCompare.Experiment.dll --self-test
python3 experiment.py results
python3 stress.py results
python3 block_map.py results
```

The runner accepts width, height, two raw row-major RGB8 inputs, and an output
prefix. PNG decoding/encoding is deliberately outside the DLL; the Python
harness renders fixtures and evidence graphics, but all detection takes place
in the real compiled C# library. For a real reference PNG place it at
`results/field-reference.png` (the optional `actual_render.py` assumes the
specific 390 × 844 Field Commander screenshot and two known crop locations).
The actual FigVam document was not edited; the experiment shifted raster
regions of its rendered PNG on a uniform background.

## Contract

```csharp
var result = ScreenComparison.Compare(actual, reference,
    new MotionOptions(Radius: 32, Block: 24, Stride: 12, Tolerance: 8));
```

Coordinate origin: top left. Actual is edited, reference is target. Negative
dx/dy mean left/up. Both dimensions must be identical; no alignment, resizing
or cropping. Inputs are RGB8 composited onto a common background. The library
makes no assumptions about layer names or DOM/scene model. Exact pixel count
and tolerance-based count are distinct. Mask: 0 unchanged within tolerance,
1 unresolved, 2 motion-supported. The compact response is bounded to 12
regions of each kind by default; total counts are retained. With IncludeBlockVectors enabled the separate diagnostic field contains the
accepted individual block vectors. On the mixed screen it compresses 106
block vectors into two grouped corrections. The confidence
field is a block error-improvement heuristic, **not a calibrated probability**.
Bounds are evidence regions, not necessarily full element bounds.

## Algorithm

1. Compute per-pixel difference, and return early for a match within tolerance.
2. Build exact 3 × 3 patch fingerprint indexes, discard flat/repetitive patches;
   each textured patch votes for nearby candidate offsets within the radius.
3. Match overlapping 24 × 24 blocks on a stride of 12. Verify strong full-block
   improvement, unique best score and forward/backward consistency; reject
   weak/ambiguous matches.
4. Cluster neighboring blocks with equal displacement; only sufficiently
   supported clusters become arrows. Orange residual pixels remain separate.
5. Produce bounded compact region records and a separate mask for visualization.
   The images use enlarged arrow glyphs for small displacement; their text
   labels always show true pixel corrections.

For reference, [OpenCvSharp](https://github.com/shimat/opencvsharp) exposes
Farneback dense optical flow, sparse LK and template matching. This experiment
uses simpler deterministic bounded integer block matching, without adding a
native OpenCV runtime to FigVam.

## Measured results

10/10 controlled screen cases (720 × 480), 4/4 API checks, and 10 radius sweep
cases. On CPU the final implementation took 33–362 ms per controlled pair
while a local model was also running. No GPU. See `evidence/summary.json` and
`evidence/radius-sweep.json` for full counts.

| Planted difference | Supported correction |
| --- | --- |
| Identical | no difference |
| Title 1 px down | (0,-1) |
| Title 7 px down | (0,-7) |
| Button 24 px right | (-24,0) |
| Badge 90 px left | no arrow; residual |
| Button 40 px wider | no arrow; residual |
| Font substituted | no arrow; residual |
| Button recolored | no arrow; residual |
| Title 7 down + button 24 right + font | two correct arrows, residual |
| Badge 17 left / 11 down | (+17,-11) |

Radius sweep of horizontal title movement: exact correction for 1, 2, 4, 8,
16, 24 and 32 px; no arrow for 33, 48, 90 px. Real Field Commander renderer PNG
perturbed by 8 px down (title) and 20 px left (button): detected (0,-8) and
(+20,0), 7,011 changed, 4,339 motion-supported and 2,672 residual.

Stress: repeated OK controls (one moved 9 px) recovered -9; tiny 7 × 7 square
moved 4 px was left unresolved; combined button resize and 12 px shift recovered
-12 and retained 2,527 residual pixels. These observations are not a general
accuracy guarantee.

## Limitations and next test

- Pure translation can leave orange at disoccluded edges, especially on
  rectangles; residual is not necessarily a separate style/size defect.
  Apply the confirmed correction to a candidate layer and render again before
  diagnosing remaining differences. Do not equate matching pixels to semantic
  element identity.
- Integer translations only; exact patch anchors are deliberately conservative
  with changed antialiasing/subpixel movement, gradients, repetition, clipping,
  different rasterizers or typography. Small nodes can be missed.
- Radius 32 px is a starting point at 1× screenshot scale, not a universal
  constant. Larger displacement intentionally appears as ordinary pixel diff.
- Untrusted large image memory/runtime, cancellation, color management,
  alpha, screenshot metadata, production PNG decode and node-ID association
  need separate integration tests. No production service or MCP API changed.

The recommended next step is a read-only compare tool that returns image
evidence and compact geometry (including candidate intersecting FigVam node
IDs). Never turn the result into unconditional automatic layout edits.

## Small-model interpretation evaluation

Real CPU llama.cpp b13722. Two public instruction-tuned vision models; no model
was used in the motion-detection implementation, and no oracle values were
included in the visual prompts. Six controlled cases (identical, title -7,
button -24, far move, font, mixed) × three inputs: same pair plus ordinary
pixel difference map, same pair plus grouped arrow map, and text derived
from the actual DLL output with location and correction. Temperature 0,
seed 42, output limit 120 tokens. Visual inputs are the three stacked
panels generated by the harness. The 500M diagnostic used the earlier
coordinate-pair labels rather than the later direction-word labels.

- SmolVLM-500M-Instruct Q8_0 (vision projector Q8_0, revision
  72e986006ef53e37cdd3f6d4241c90b0f01df376): 18 actual calls. Frequently
  repeated prompt or raw JSON; no reliable actionable interpretation of
  any of the three local movement cases. Raw results in
  `evidence/smolvlm-v1.jsonl`.
- Qwen3-VL-2B-Instruct Q4_K_M (vision projector Q8_0, official Qwen GGUF
  revision 52d6c8ffea26cc873ac5ad116f8631268d7eb503): 18 completed calls.
  Initial server used 8192 context; parallel second process exhausted
  memory in the environment. Five incomplete calls were rerun with a
  single server slot and 4096 context; prompts/model unchanged. Both raw
  traces and the combined completed rows are included. Seven CPU threads.
  Ordinary pixel map: **0/3** local movement cases contained the correct
  correction. It even invented color changes from the orange diff overlay.
  Arrow map: **3/3** local movement cases contained their planted direction
  and magnitude, including both 7 and 24 in mixed. But the mixed answer
  invented additional 12 px movements and worded the actual/reference
  relation incorrectly. Single-movement cases likewise had redundant or
  contradictory wording. This is label recognition, not reliable task
  completion. Structured text v2 recovered both single corrections, but
  hallucinated directions on the mixed case.
- A separate six-call compact text control with no image, using the same
  Qwen3-VL weights, 2 CPU threads, no projector, 96 output tokens
  (`compact_eval.py`, `evidence/qwen-compact.jsonl`). It omitted residual
  regions overlapping a supported movement (they may be due to that same
  movement), kept the separate unresolved region, and presented short
  correction lines. All three local movement cases contained the correct
  direction and magnitude. The mixed response was exactly useful:
  `(214,103) 7 px up; (232,407) 24 px left; (207,144,265,15) recheck`.
  But the isolated font case invented "UP 15" from a rectangle dimension,
  and other answers had contradictory text. Even compact data does not
  guarantee a correct free-text response from a 2B model.

Model SHA256 (for reproducibility):
- SmolVLM model 9d4612de6a42214499e301494a3ecc2be0abdd9de44e663bda63f1152fad1bf4,
  projector d1eb8b6b23979205fdf63703ed10f788131a3f812c7b1f72e0119d5d81295150.
- Qwen3-VL model 089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae,
  projector f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82.

### Conclusion

**Proceed with the hybrid comparison concept, not autonomous pixel repair.**
On these controlled images, deterministic bounded motion matching provided
useful actionable directions that a small model could not reliably discover
from the pixel map alone. The read-only MCP tool should return actual
computed corrections, optional candidate node IDs derived from layout
intersection, and residual differences; use the grouped map for human
inspection and optional visual model context. Keep the numeric fields
authoritative, never re-derive them from the picture. Do not equate the
model's ability to read an arrow label with correct editing.

Before connecting to production, test independent actual renderer revisions
at multiple viewport sizes and scale factors, complex repeated content,
subpixel/antialiasing shifts, and closed-loop repair using real editable
nodes. Compare pixel differences again after each proposed change.
