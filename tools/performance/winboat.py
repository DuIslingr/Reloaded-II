#!/usr/bin/env python3
"""Launch one local test script through WinBoat's authenticated RDP RemoteApp support."""
import argparse
import base64
import fcntl
import json
import os
import pathlib
import subprocess
import tempfile
import time
import yaml

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--share", type=pathlib.Path, required=True)
parser.add_argument("--script", required=True, help="PowerShell filename inside the shared test folder")
parser.add_argument("--completion", default="completed.json")
parser.add_argument("--timeout", type=int, default=300)
parser.add_argument("--desktop-scale", type=int, help="Negotiate RDP desktop scale (100–500 percent); verify actual DPI in the guest")
args = parser.parse_args()
if args.desktop_scale is not None and not 100 <= args.desktop_scale <= 500:
    parser.error("Desktop scale must be between 100 and 500")
share = args.share.resolve()
if pathlib.Path(args.script).name != args.script or not (share / args.script).is_file():
    parser.error("Script must be a filename in the test share")
if pathlib.Path(args.completion).name != args.completion or (share / args.completion).exists():
    parser.error("Completion must be a new filename in the test share")
# WinBoat reuses one Windows session; a second RDP connection can remap the first
# runner's redirected drive. Hold the VM lease until this client disconnects.
vm_lease = (pathlib.Path(tempfile.gettempdir()) / f"reloaded-winboat-{os.getuid()}.lock").open("a")
fcntl.flock(vm_lease, fcntl.LOCK_EX)
# A queued run may have waited behind another invocation using the same name; check again now that it holds the lease.
if (share / args.completion).exists():
    parser.error("Completion must be a new filename in the test share")
settings = yaml.safe_load((pathlib.Path.home() / ".winboat/docker-compose.yml").read_text())
service = next(v for v in settings["services"].values() if v.get("container_name") == "WinBoat")
env = service["environment"]
bindings = json.loads(subprocess.check_output(
    ["docker", "inspect", "--format", "{{json .NetworkSettings.Ports}}", "WinBoat"], text=True))
rdp = bindings.get("3389/tcp") or []
loopback = next((item for item in rdp if item["HostIp"] in ["127.0.0.1", "0.0.0.0"]), None)
if loopback is None:
    raise RuntimeError("WinBoat has no published IPv4 RDP endpoint")
rdp_endpoint = "127.0.0.1:" + str(int(loopback["HostPort"]))
script = "& '\\\\tsclient\\reloaded-perf\\" + args.script.replace("'", "''") + "'"
encoded = base64.b64encode(script.encode("utf-16-le")).decode()
rdp_args = [
    "/v:" + rdp_endpoint, "/u:" + str(env["USERNAME"]), "/p:" + str(env["PASSWORD"]),
    "/cert:ignore", "/auth-pkg-list:ntlm", "/drive:reloaded-perf," + str(share), "/log-level:FATAL", "-clipboard",
    "/app:program:C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe,cmd:"
    + "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
]
if args.desktop_scale is not None:
    rdp_args.append("/scale-desktop:" + str(args.desktop_scale))
# Credentials go through stdin, not the process command line or a stored argument file.
with (share / (args.script + ".rdp.log")).open("w") as log:
    process = subprocess.Popen(["xvfb-run", "-a", "xfreerdp3", "/args-from:stdin"],
                               stdin=subprocess.PIPE, stdout=log, stderr=log, text=True,
                               start_new_session=True)
    process.stdin.write("\n".join(rdp_args) + "\n")
    process.stdin.close()
    deadline = time.monotonic() + args.timeout
    try:
        completed = None
        while completed is None:
            try:
                completed = json.loads((share / args.completion).read_text(encoding="utf-8-sig"))
                break
            except (OSError, ValueError):
                pass  # RDP drive writes may create the file before all its content arrives.
            if process.poll() is not None:
                raise RuntimeError(f"RDP exited before completion (code {process.returncode}); see local RDP log")
            if time.monotonic() > deadline:
                raise TimeoutError("Windows script did not write its completion file")
            time.sleep(1)
        summary = {k: v for k, v in completed.items() if k != "rows"}
        if "rows" in completed:
            summary["caseCount"] = len(completed["rows"])
        print(json.dumps(summary, indent=2), flush=True)
    finally:
        # Disconnect only this client's process group. Never log off a Windows user/session.
        if process.poll() is None:
            import signal
            os.killpg(process.pid, signal.SIGTERM)
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            os.killpg(process.pid, signal.SIGKILL)
            process.wait()
