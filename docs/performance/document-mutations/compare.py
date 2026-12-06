import json
import sys

def load(path):
    with open(path, encoding="utf-8") as file:
        data = json.load(file)
    return {(r["size"], r["name"]): r for r in data["results"]}

before, after = map(load, sys.argv[1:3])
if before.keys() != after.keys():
    raise SystemExit("Scenario sets differ")

print("| Nodes | Scenario | Before ms | After ms | Speedup | P95 before/after ms | Alloc MiB before/after | Recoveries | Validations | Patches |")
print("|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|")
for key, b in before.items():
    a = after[key]
    print(f"| {key[0]} | {key[1]} | {b['meanMs']:.2f} | {a['meanMs']:.2f} | {b['meanMs']/a['meanMs']:.2f} | "
          f"{b['p95Ms']:.2f}/{a['p95Ms']:.2f} | {b['allocatedBytes']/1048576:.1f}/{a['allocatedBytes']/1048576:.1f} | "
          f"{b['recoveries']}/{a['recoveries']} | {b['fullValidations']}/{a['fullValidations']} | "
          f"{b['patchCalculations']}/{a['patchCalculations']} |")
