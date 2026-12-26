"""Smoke-test the real MCP image pipeline in a disposable deployment container."""
import base64
import datetime
import json
import os
import secrets
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid

image, seccomp = sys.argv[1:]
origin = seccomp if image == "--running" else "http://127.0.0.1:18084"
token = os.environ["FIGVAM_SMOKE_TOKEN"] if image == "--running" else secrets.token_hex(32)
container = None if image == "--running" else subprocess.check_output([
    "docker", "run", "-d", "--rm", "--init", "--network", "host",
    "--shm-size", "512m", "--security-opt", "seccomp=" + seccomp,
    "-e", "ASPNETCORE_URLS=" + origin,
    "-e", "ASPNETCORE_ENVIRONMENT=Development",
    "-e", "Authentication__Mode=Local",
    "-e", "Authentication__LocalDevelopment__Enabled=true",
    "-e", "Authentication__LocalDevelopment__Token=" + token,
    "-e", "Storage__Directory=/app/data", image
], text=True).strip()


def request(path, method="GET", body=None, headers=None):
    req = urllib.request.Request(origin + path,
                                 data=json.dumps(body).encode() if body is not None else None,
                                 method=method, headers={"Content-Type": "application/json", **(headers or {})})
    with urllib.request.urlopen(req, timeout=60) as response:
        return response.read(), response.headers


def api(path, method, data):
    raw, _ = request("/api/v1/account/mcp-access" + path, method, data,
                     {"Authorization": "Bearer " + token})
    return json.loads(raw)


def png(result, dimensions):
    blocks = [block for block in result["content"] if block["type"] == "image"]
    assert len(blocks) == 1 and blocks[0]["mimeType"] == "image/png", "Expected one PNG"
    data = base64.b64decode(blocks[0]["data"], validate=True)
    assert data.startswith(b"\x89PNG\r\n\x1a\n") and data[12:16] == b"IHDR", "Invalid PNG"
    assert struct.unpack(">II", data[16:24]) == dimensions, "Incorrect PNG dimensions"
    metadata = result["structuredContent"]
    assert (metadata["width"], metadata["height"]) == dimensions, "Incorrect render metadata"


try:
    for _ in range(60):
        try:
            request("/health")
            break
        except (OSError, urllib.error.HTTPError):
            time.sleep(1)
    else:
        raise RuntimeError("FigVam did not become healthy")
    api("", "PUT", {"enabled": True})
    access = api("/tokens", "POST", {"name": "Disposable deployment render smoke"})
    assert access["endpoint"] == origin + "/mcp"
    headers = {"Authorization": "Bearer " + access["token"], "Accept": "application/json, text/event-stream"}
    sequence = 0

    def rpc(method, params, notification=False):
        global sequence
        sequence += 1
        message = {"jsonrpc": "2.0", "method": method, "params": params}
        if not notification:
            message["id"] = sequence
        raw, response_headers = request("/mcp", "POST", message, headers)
        if response_headers.get("Mcp-Session-Id"):
            headers["Mcp-Session-Id"] = response_headers["Mcp-Session-Id"]
        if notification:
            return None
        if response_headers.get_content_type() == "text/event-stream":
            raw = next(line[5:].strip() for line in raw.splitlines() if line.startswith(b"data:"))
        response = json.loads(raw)
        assert response.get("id") == sequence, "Incorrect MCP response ID"
        result = response.get("result")
        if not result or result.get("isError"):
            code = (result or {}).get("structuredContent", {}).get("code") or (response.get("error") or {}).get("code")
            raise RuntimeError(f"MCP {params.get('name', method)} failed: {code or 'unclassified error'}")
        return result

    initialized = rpc("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                    "clientInfo": {"name": "FigVam deployment smoke", "version": "1"}})
    headers["MCP-Protocol-Version"] = initialized["protocolVersion"]
    rpc("notifications/initialized", {}, notification=True)

    def call(tool, **args):
        return rpc("tools/call", {"name": tool, "arguments": args})

    if expected_commit := os.environ.get("FIGVAM_EXPECTED_COMMIT"):
        identity = call("get_server_info")["structuredContent"]
        assert identity["gitCommit"] == expected_commit, "Container assembly must identify the exact source commit"
        if expected_timestamp := os.environ.get("FIGVAM_EXPECTED_BUILD_TIMESTAMP"):
            assert identity["buildTimestamp"], "Missing embedded build timestamp"
            assert datetime.datetime.fromisoformat(identity["buildTimestamp"]) == datetime.datetime.fromisoformat(expected_timestamp), "Incorrect assembly build timestamp"
        print("MCP get_server_info identifies the exact built source and timestamp.")

    document = str(uuid.uuid4())
    call("create_document", newDocumentId=document, name="Render smoke")
    page = call("create_page", targetDocumentId=document, name="Page")["structuredContent"]["pageId"]
    screen = call("create_screen", targetDocumentId=document, pageId=page, name="Screen",
                  width=320, height=180)["structuredContent"]["screenId"]
    call("create_node", targetDocumentId=document, parentId=screen, kind="Text",
         properties={"text": "Render smoke"})
    asset = str(uuid.uuid4())
    call("upload_asset", targetDocumentId=document, assetId=asset,
         svg='<svg xmlns="http://www.w3.org/2000/svg" width="64" height="32"><rect width="64" height="32" fill="red"/></svg>')
    failures = []
    for tool, args, dimensions in [
        ("render_screen", {"targetDocumentId": document, "screenId": screen}, (320, 180)),
        ("get_asset_preview", {"targetDocumentId": document, "assetId": asset, "maxSize": 32}, (32, 16)),
    ]:
        try:
            png(call(tool, **args), dimensions)
        except (RuntimeError, AssertionError) as error:
            failures.append(f"{tool}: {error}")
    if failures:
        raise RuntimeError("; ".join(failures))
    print("MCP render_screen and get_asset_preview both returned valid PNGs.")
except Exception:
    # Only emit fixed render diagnostics, not access tokens or HTTP payloads.
    if container:
        logs = subprocess.run(["docker", "logs", container], capture_output=True, text=True)
        for line in (logs.stdout + logs.stderr).splitlines():
            if "Server Chromium launch failed" in line or "Render page failed in phase" in line or "Render capture failed" in line:
                print(line, file=sys.stderr)
    raise
finally:
    if container:
        subprocess.run(["docker", "stop", "-t", "5", container], stdout=subprocess.DEVNULL, check=False)
