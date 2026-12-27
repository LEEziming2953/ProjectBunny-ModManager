#!/usr/bin/env python3
r"""
Project Bunny DX12 live named-pipe diagnostic CLI.
Connects to \\.\pipe\ProjectBunny-DX12-<PID> using message-mode CallNamedPipeW
(no trailing newline, single read, never hangs).

Examples:
  python pb_pipe_diag.py status
  python pb_pipe_diag.py gates
  python pb_pipe_diag.py diag --sample 2.0
  python pb_pipe_diag.py active-resources
  python pb_pipe_diag.py reload
  python pb_pipe_diag.py raw "STAGE_GATES"
"""
import argparse
import ctypes
import json
import subprocess
import sys
import time
from ctypes import wintypes

k32 = ctypes.windll.kernel32
CallNamedPipeW = k32.CallNamedPipeW
CallNamedPipeW.argtypes = [
    wintypes.LPCWSTR,
    wintypes.LPVOID,
    wintypes.DWORD,
    wintypes.LPVOID,
    wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
    wintypes.DWORD,
]
CallNamedPipeW.restype = wintypes.BOOL


def find_game_pid(exe_name: str = "ZenlessZoneZero.exe") -> int:
    out = subprocess.check_output(
        ["powershell", "-NoProfile", "-Command",
         f"(Get-Process -Name '{exe_name.removesuffix('.exe')}' -ErrorAction SilentlyContinue | Select-Object -First 1).Id"],
        text=True,
    ).strip()
    if not out:
        raise RuntimeError(f"Process {exe_name} is not running.")
    return int(out)


def query_pipe(pid: int, cmd: str, timeout_ms: int = 5000, buf_size: int = 524288) -> str:
    pipe = rf"\\.\pipe\ProjectBunny-DX12-{pid}"
    payload = cmd.encode("utf-8")
    out_buf = ctypes.create_string_buffer(buf_size)
    n_read = wintypes.DWORD(0)
    ok = CallNamedPipeW(
        pipe, payload, len(payload), out_buf, len(out_buf), ctypes.byref(n_read), timeout_ms
    )
    if not ok:
        raise OSError(f"CallNamedPipeW({pipe}, {cmd!r}) failed, WinError={k32.GetLastError()}")
    return out_buf.raw[: n_read.value].decode("utf-8", errors="replace")


def cmd_active_resources(pid: int) -> None:
    offset = 0
    active = []
    total = 0
    while True:
        data = json.loads(query_pipe(pid, f"MOD_RESOURCES\t{offset}"))
        total = data.get("total", total)
        items = data.get("items") or []
        if not items:
            break
        for it in items:
            res = it.get("resource")
            if res and res != "0000000000000000":
                active.append(it)
        offset += len(items)
        if offset >= total or len(items) < 24:
            break
    print(f"Scanned={offset}/{total}, ActiveBuffers={len(active)}")
    for it in active:
        print(f"  bytes={it.get('bytes', 0):>10}  type={it.get('type', ''):<16}  {it.get('name', '')}")


def main() -> int:
    ap = argparse.ArgumentParser(description="Project Bunny DX12 live pipe diagnostic tool")
    ap.add_argument("--pid", type=int, default=0, help="Target PID (auto-detects ZenlessZoneZero.exe if 0)")
    sub = ap.add_subparsers(dest="action", required=True)
    sub.add_parser("status")
    sub.add_parser("gates")
    p_diag = sub.add_parser("diag")
    p_diag.add_argument("--sample", type=float, default=0.0, help="Reset counters, sleep N seconds, then read")
    sub.add_parser("active-resources", help="List currently resident mod GPU buffers (detects off-screen collisions)")
    sub.add_parser("reload", help="Trigger F10 config reload cleanly via pipe")
    p_raw = sub.add_parser("raw")
    p_raw.add_argument("command", help="Raw tab-separated DX12Mcp command")

    args = ap.parse_args()
    pid = args.pid or find_game_pid()

    if args.action == "status":
        print(json.dumps(json.loads(query_pipe(pid, "STATUS")), indent=2, ensure_ascii=False))
    elif args.action == "gates":
        print(json.dumps(json.loads(query_pipe(pid, "STAGE_GATES")), indent=2, ensure_ascii=False))
    elif args.action == "diag":
        if args.sample > 0:
            query_pipe(pid, "DIRECT_DRAW_DIAG\treset")
            time.sleep(args.sample)
        print(json.dumps(json.loads(query_pipe(pid, "DIRECT_DRAW_DIAG")), indent=2, ensure_ascii=False))
    elif args.action == "active-resources":
        cmd_active_resources(pid)
    elif args.action == "reload":
        print(query_pipe(pid, "KEY\treload_config\ttap\t0\t0"))
    elif args.action == "raw":
        print(query_pipe(pid, args.command))
    return 0


if __name__ == "__main__":
    sys.exit(main())
