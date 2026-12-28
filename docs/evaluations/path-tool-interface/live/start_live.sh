#!/bin/bash
set -e
base=$(pwd)
storage=$(mktemp -d /tmp/figvam-path-eval.XXXXXX)
cd "$base/figvam-path-editor/src/FigVam.Server"
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://127.0.0.1:5097 Authentication__Mode=Local Authentication__LocalDevelopment__Enabled=true Authentication__LocalDevelopment__Token=path-eval-local-only-not-production-00001 Storage__Directory="$storage" "$base/figvam-sdk/dotnet" bin/Debug/net10.0/FigVam.Server.dll > "$base/path-ab/live-server.log" 2>&1 &
fpid=$!
trap 'kill "$fpid" ${lpid:-} 2>/dev/null || true' EXIT
cd "$base/path-ab"
for _ in $(seq 1 45); do if curl -fsS http://127.0.0.1:5097/health >/dev/null 2>&1; then break; fi; sleep 1; done
if [[ "$1" == "--inspect" ]]; then python -u live.py --inspect; exit; fi
./llama-b13753/llama-server -m qwen3-1.7b-q8.gguf -ngl 0 -t 4 -c 4096 --parallel 1 --jinja --host 127.0.0.1 --port 18088 >live-llama.log 2>&1 &
lpid=$!
for _ in $(seq 1 45); do if curl -fsS http://127.0.0.1:18088/health >/dev/null 2>&1; then break; fi; sleep 1; done
python -u "${1:-live_eval_baseline.py}"
