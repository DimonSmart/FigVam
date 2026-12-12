import json
import math
import statistics
import sys
from pathlib import Path
import tiktoken

root = Path(sys.argv[1])
before = json.loads((root / "baseline.json").read_text(encoding="utf-8"))
after = json.loads((root / "candidate.json").read_text(encoding="utf-8"))
enc = tiktoken.get_encoding("o200k_base")
def metrics(report):
    result = {}
    for case in report["reports"]:
        samples = case["samples"]
        sums = lambda f: [sum(f(call) for call in sample) for sample in samples]
        lat = sorted(sums(lambda c: c["elapsedMs"]))
        result[case["name"]] = {
            "bytes": statistics.median(sums(lambda c: len(c["json"].encode("utf-8")))),
            "tokens": statistics.median(sums(lambda c: len(enc.encode(c["json"], disallowed_special=())))),
            "calls": statistics.median(map(len, samples)),
            "median": statistics.median(lat),
            "p95": lat[math.ceil(0.95 * len(lat)) - 1],
            "pngBytes": statistics.median(sums(lambda c: c["pngBytes"])),
        }
    return result
old, new = metrics(before), metrics(after)
lines = [
    "# MCP discovery benchmark",
    "",
    "Identical editable gallery; 2 warm-ups, 20 measured repetitions per task. Setup and verification reads are excluded equally. JSON covers MCP result including structured/text content, excluding image blocks. Tokens: o200k_base. Timing: summed MCP round trips. Server allocation measurement unavailable in this transport benchmark.",
    "",
    "| Task | JSON bytes before → after | Reduction | Tokens before → after | Calls before → after | Median ms before → after | P95 ms before → after |",
    "|---|---:|---:|---:|---:|---:|---:|",
]
for task, a in new.items():
    b = old[task]
    reduction = 100 * (1 - a["bytes"] / b["bytes"])
    lines.append(f"| {task} | {b['bytes']:.0f} → {a['bytes']:.0f} | {reduction:.1f}% | {b['tokens']:.0f} → {a['tokens']:.0f} | {b['calls']:.0f} → {a['calls']:.0f} | {b['median']:.1f} → {a['median']:.1f} | {b['p95']:.1f} → {a['p95']:.1f} |")
lines.append("")
lines.append(f"PNG bytes (separate): {old['PNG separately']['pngBytes']:.0f} → {new['PNG separately']['pngBytes']:.0f}.")
(root / "comparison.md").write_text("\n".join(lines)+"\n", encoding="utf-8")
(root / "metrics.json").write_text(json.dumps({"baseline": old, "candidate": new}, indent=2), encoding="utf-8")
sys.stdout.reconfigure(encoding="utf-8")
print("\n".join(lines))
