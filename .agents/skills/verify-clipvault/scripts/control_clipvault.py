#!/usr/bin/env python3
"""control-clipvault: launch, drive, inspect and clean up ClipVault for verification.

Run from the repository root. Uses only the Python standard library and Win32 APIs
through ctypes. It never sends synthetic keyboard/mouse input: scripted behavior is
driven through ClipVault's own `--selftest` harness, and GUI evidence is captured with
PrintWindow (which does not steal focus or move the cursor).

Commands:
  doctor        Read-only health check of the selected target (dev or dist) and root.
  selftest      Run `ClipVault.exe --selftest <video>` (+ optional proxy tier / failure scenario) and archive the report.
  launch        Start the GUI (optionally with a startup video) and wait until ready.
  screenshot    Capture the window of the launched instance to a PNG.
  status        Show the launched instance state.
  stop          Stop only the PID recorded by `launch`.
  capture       One-shot: launch + settle + screenshot + stop.
  pack          Rebuild dist/ClipVault via scripts/pack.sh and archive the log.
  bench         Measure cold start (library ready / mpv initialized) and working set over N runs per mode; writes JSON evidence.
  cleanup       Stop the launched instance and remove scratch state (keeps evidence).

All app-launching commands accept `--root <dir>`: passed to the app as CLIPVAULT_ROOT so
config/log/proxies go to that isolated root while runtime tools still resolve from the bundle.
"""

from __future__ import annotations

import argparse
import ctypes
import ctypes.wintypes as wt
import json
import os
import re
import shutil
import statistics
import struct
import subprocess
import sys
import time
import zlib
from datetime import datetime
from pathlib import Path

REPO = Path(__file__).resolve().parents[4]
ARTIFACTS = REPO / ".artifacts" / "verify-clipvault"
STATE_FILE = ARTIFACTS / "state.json"
LOG_NAME = "clipvault.log"
TEST_CLIPS = {
    "testdata/clip_4k_h264.mp4": {"width": 3840, "height": 2160, "codec": "h264", "duration": 12.0},
    "testdata/clip_4k_hevc10.mp4": {"width": 3840, "height": 2160, "codec": "hevc", "duration": 8.0},
}

# Expected check count per --scenario (measured 2026-12-16, all scenarios PASS).
# The helper fails a run whose report count differs, so docs never have to restate
# these numbers — a truncated or silently-extended scenario cannot pass unnoticed.
EXPECTED_CHECKS = {
    "default": 20,
    "proxy-failure": 6,
    "library": 23,
    "m2": 22,
    "m3": 11,
    "m4": 18,
    "m5": 11,
    "media": 15,
    "eof": 6,
}

if os.name != "nt":
    print("FAIL: control-clipvault only supports Windows (ClipVault M0 is a Windows desktop app)", file=sys.stderr)
    raise SystemExit(2)

user32 = ctypes.WinDLL("user32", use_last_error=True)
gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
psapi = ctypes.WinDLL("psapi", use_last_error=True)
k32 = ctypes.WinDLL("kernel32", use_last_error=True)


class _PMC(ctypes.Structure):
    _fields_ = [
        ("cb", wt.DWORD), ("PageFaultCount", wt.DWORD),
        ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
        ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
        ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t),
    ]


psapi.GetProcessMemoryInfo.argtypes = [wt.HANDLE, ctypes.POINTER(_PMC), wt.DWORD]
psapi.GetProcessMemoryInfo.restype = wt.BOOL
k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
k32.OpenProcess.restype = wt.HANDLE
k32.CloseHandle.argtypes = [wt.HANDLE]

results: list[tuple[str, str, str]] = []  # (level, name, detail)


def check(level: str, name: str, detail: str) -> None:
    results.append((level, name, detail))
    print(f"[{level}] {name}: {detail}")


def ok(name: str, detail: str) -> None:
    check("OK", name, detail)


def warn(name: str, detail: str) -> None:
    check("WARN", name, detail)


def fail(name: str, detail: str) -> None:
    check("FAIL", name, detail)


def rel(path: Path | str) -> str:
    try:
        return str(Path(path).resolve().relative_to(REPO)).replace("\\", "/")
    except Exception:
        return str(path)


# --------------------------------------------------------------------------- targets

def csproj_tfm() -> str:
    """Derive TargetFramework from the csproj so a TFM bump never breaks this path."""
    csproj = REPO / "src" / "ClipVault" / "ClipVault.csproj"
    match = re.search(r"<TargetFramework>([^<]+)</TargetFramework>", csproj.read_text(encoding="utf-8"))
    if not match:
        raise SystemExit(f"cannot read <TargetFramework> from {csproj}")
    return match.group(1).strip()


class Target:
    def __init__(self, name: str, root_override: str | None = None):
        self.name = name
        if name == "dev":
            self.exe = REPO / "src" / "ClipVault" / "bin" / "Debug" / csproj_tfm() / "ClipVault.exe"
        elif name == "dist":
            self.exe = REPO / "dist" / "ClipVault" / "ClipVault.exe"
        else:
            raise SystemExit(f"unknown target: {name}")
        # Mirrors AppPaths: BundleRoot ships runtime/ tools; Root is the writable data root,
        # overridable with --root (passed to the app as CLIPVAULT_ROOT).
        self.bundle_root = self._resolve_bundle_root()
        self.root = Path(root_override).resolve() if root_override else self.bundle_root
        self.config_path = self.root / "config.json"
        self.config = self._load_config()
        self.log_path = self.root / "data" / LOG_NAME
        self.proxies_dir = self.root / "proxies"

    @property
    def isolated_root(self) -> bool:
        return self.root != self.bundle_root

    def _resolve_bundle_root(self) -> Path:
        # Mirrors AppPaths.ResolveBundleRoot: first ancestor of the exe directory that has runtime/libmpv.
        d = self.exe.parent
        for candidate in [d, *d.parents]:
            if (candidate / "runtime" / "libmpv").is_dir():
                return candidate
        return d

    def _load_config(self) -> dict:
        if not self.config_path.exists():
            return {}
        try:
            return json.loads(self.config_path.read_text(encoding="utf-8"))
        except Exception:
            return {}

    def _locate_exe_tool(self, override_key: str, exe_name: str) -> str | None:
        override = self.config.get(override_key)
        if override and Path(override).is_file():
            return str(Path(override))
        bundled = self.bundle_root / "runtime" / "ffmpeg" / exe_name
        if bundled.is_file():
            return str(bundled)
        for raw in os.environ.get("PATH", "").split(os.pathsep):
            d = raw.strip().strip('"')
            if not d:
                continue
            cand = Path(d) / exe_name
            if cand.is_file():
                return str(cand)
        return None

    def locate_libmpv(self) -> str | None:
        override = self.config.get("libmpvPath")
        if override and Path(override).is_file():
            return str(Path(override))
        for cand in (
            self.root / "runtime" / "libmpv" / "win-x64" / "libmpv-2.dll",
            self.root / "runtime" / "libmpv" / "libmpv-2.dll",
            self.bundle_root / "runtime" / "libmpv" / "win-x64" / "libmpv-2.dll",
            self.bundle_root / "runtime" / "libmpv" / "libmpv-2.dll",
            self.exe.parent / "libmpv-2.dll",
        ):
            if cand.is_file():
                return str(cand)
        return None

    @property
    def ffmpeg(self) -> str | None:
        return self._locate_exe_tool("ffmpegPath", "ffmpeg.exe")

    @property
    def ffprobe(self) -> str | None:
        return self._locate_exe_tool("ffprobePath", "ffprobe.exe")


# --------------------------------------------------------------------------- win32 helpers

def _clipvault_pids() -> list[int]:
    try:
        out = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, timeout=20).stdout
    except Exception:
        return []
    text = out.decode("gbk", errors="replace")
    pids = []
    for line in text.splitlines():
        m = re.match(r'^"ClipVault\.exe","(\d+)"', line.strip(), re.IGNORECASE)
        if m:
            pids.append(int(m.group(1)))
    return pids


def _pid_alive(pid: int) -> bool:
    return pid in _clipvault_pids()


def _pid_image(pid: int) -> str:
    try:
        out = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/FO", "CSV", "/NH"], capture_output=True, timeout=20).stdout
    except Exception:
        return ""
    text = out.decode("gbk", errors="replace")
    m = re.match(r'^"([^"]+)","(\d+)"', text.strip())
    if m and int(m.group(2)) == pid:
        return m.group(1)
    return ""


def _find_window(pid: int) -> tuple[int, str] | None:
    found: list[tuple[int, str]] = []

    @ctypes.WINFUNCTYPE(ctypes.c_bool, wt.HWND, wt.LPARAM)
    def cb(hwnd: int, _lparam: int) -> bool:
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(hwnd):
            buf = ctypes.create_unicode_buffer(512)
            user32.GetWindowTextW(hwnd, buf, 512)
            if buf.value:
                found.append((int(hwnd), buf.value))
        return True

    user32.EnumWindows(cb, 0)
    return found[0] if found else None


class _BIH(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG), ("biPlanes", wt.WORD),
        ("biBitCount", wt.WORD), ("biCompression", wt.DWORD), ("biSizeImage", wt.DWORD),
        ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG), ("biClrUsed", wt.DWORD),
        ("biClrImportant", wt.DWORD),
    ]


def _capture_window_png(hwnd: int, out_path: Path) -> tuple[int, int]:
    """PrintWindow(PW_RENDERFULLCONTENT) capture. Does not move the cursor or steal focus."""
    rect = wt.RECT()
    if not user32.GetWindowRect(hwnd, ctypes.byref(rect)):
        raise RuntimeError("GetWindowRect failed")
    w, h = rect.right - rect.left, rect.bottom - rect.top
    if w <= 0 or h <= 0:
        raise RuntimeError("window has empty rect")
    hdc_win = user32.GetWindowDC(hwnd)
    hdc_mem = gdi32.CreateCompatibleDC(hdc_win)
    bmp = gdi32.CreateCompatibleBitmap(hdc_win, w, h)
    old = gdi32.SelectObject(hdc_mem, bmp)
    try:
        if not user32.PrintWindow(hwnd, hdc_mem, 2):
            raise RuntimeError("PrintWindow failed")
        bi = _BIH()
        bi.biSize = ctypes.sizeof(_BIH)
        bi.biWidth = w
        bi.biHeight = -h  # top-down
        bi.biPlanes = 1
        bi.biBitCount = 32
        buf = ctypes.create_string_buffer(w * h * 4)
        gdi32.GetDIBits(hdc_mem, bmp, 0, h, buf, ctypes.byref(bi), 0)
    finally:
        gdi32.SelectObject(hdc_mem, old)
        gdi32.DeleteObject(bmp)
        gdi32.DeleteDC(hdc_mem)
        user32.ReleaseDC(hwnd, hdc_win)

    raw = bytes(buf)
    stride = w * 4
    rows = bytearray()
    for y in range(h):
        rows.append(0)  # filter type 0
        row = raw[y * stride:(y + 1) * stride]
        rgb = bytearray(w * 3)
        rgb[0::3] = row[2::4]  # B -> R
        rgb[1::3] = row[1::4]  # G
        rgb[2::3] = row[0::4]  # R -> B
        rows.extend(rgb)

    def chunk(tag: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    png = (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
        + chunk(b"IDAT", zlib.compress(bytes(rows), 6))
        + chunk(b"IEND", b"")
    )
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(png)
    return w, h


# --------------------------------------------------------------------------- state / lifecycle

def _process_memory(pid: int) -> dict | None:
    """Working set + private bytes (MiB) of a live process, via psapi."""
    h = k32.OpenProcess(0x0410, False, pid)  # PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
    if not h:
        return None
    try:
        p = _PMC()
        p.cb = ctypes.sizeof(p)
        if not psapi.GetProcessMemoryInfo(h, ctypes.byref(p), p.cb):
            return None
        return {"ws_mib": round(p.WorkingSetSize / 1048576, 1),
                "priv_mib": round(p.PagefileUsage / 1048576, 1)}
    finally:
        k32.CloseHandle(h)


def _read_state() -> dict | None:
    if not STATE_FILE.exists():
        return None
    try:
        return json.loads(STATE_FILE.read_text(encoding="utf-8"))
    except Exception:
        return None


def _write_state(state: dict) -> None:
    ARTIFACTS.mkdir(parents=True, exist_ok=True)
    STATE_FILE.write_text(json.dumps(state, ensure_ascii=False, indent=2), encoding="utf-8")


def _clear_state() -> None:
    try:
        STATE_FILE.unlink()
    except FileNotFoundError:
        pass


def _live_state() -> dict | None:
    st = _read_state()
    if st and isinstance(st.get("pid"), int) and _pid_alive(st["pid"]):
        return st
    return None


def _require_exclusive(allow_state_pid: int | None = None) -> None:
    """Refuse to double-drive: no foreign ClipVault.exe may be running."""
    pids = _clipvault_pids()
    foreign = [p for p in pids if p != allow_state_pid]
    if foreign:
        raise SystemExit(
            "REFUSED: another ClipVault.exe instance is already running "
            f"(pid={foreign}). Close it or stop the harness instance with "
            "`python .agents/skills/verify-clipvault/scripts/control_clipvault.py stop` before launching."
        )


def _root_from_arg(root: str | None) -> str | None:
    if not root:
        return None
    p = Path(root)
    if not p.is_absolute():
        p = REPO / p
    return str(p.resolve())


def _child_env(target: Target) -> dict:
    env = os.environ.copy()
    env["CLIPVAULT_ROOT"] = str(target.root)  # isolate writable data; tools still come from BundleRoot
    return env


def _can_create_dir(path: Path) -> bool:
    p = path
    while not p.exists():
        parent = p.parent
        if parent == p:
            return False
        p = parent
    return p.is_dir() and os.access(p, os.W_OK)


def _log_size(target: Target) -> int:
    try:
        return target.log_path.stat().st_size
    except OSError:
        return 0


def _read_log_delta(target: Target, offset: int) -> str:
    try:
        with open(target.log_path, "rb") as f:
            f.seek(offset)
            return f.read().decode("utf-8", errors="replace").replace("\r\n", "\n")
    except OSError:
        return ""


def _launch_process(target: Target, video: Path | None, log_offset: int, start_edit: bool = False) -> dict:
    if not target.exe.is_file():
        raise SystemExit(f"target exe missing: {rel(target.exe)} (build first, see SKILL.md Launch)")
    if not target.locate_libmpv():
        raise SystemExit("libmpv-2.dll not found for target root " + str(target.root))
    args = [str(target.exe)]
    if video is not None:
        args.append(str(video))
    if start_edit:
        args.append("--start-edit")
    proc = subprocess.Popen(
        args,
        cwd=str(REPO),
        env=_child_env(target),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        close_fds=True,
        creationflags=subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP,
    )
    state = {
        "pid": int(proc.pid),
        "target": target.name,
        "exe": str(target.exe),
        "bundle_root": str(target.bundle_root),
        "root": str(target.root),
        "video": str(video) if video is not None else None,
        "start_edit": bool(start_edit),
        "started_at": datetime.now().isoformat(timespec="seconds"),
        "log_offset": log_offset,
        "hwnd": None,
        "title": None,
    }
    _write_state(state)
    return state


def _kill_pid(pid: int) -> None:
    image = _pid_image(pid)
    if image and image.lower() != "clipvault.exe":
        raise SystemExit(f"REFUSED: pid {pid} is {image}, not ClipVault.exe")
    subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True, timeout=20)
    for _ in range(30):
        if not _pid_alive(pid):
            break
        time.sleep(0.1)


def _wait_ready(target: Target, state: dict, timeout: float = 20.0) -> tuple[bool, str]:
    pid = state["pid"]
    offset = state["log_offset"]
    deadline = time.monotonic() + timeout
    reason = "timeout"
    while time.monotonic() < deadline:
        if not _pid_alive(pid):
            reason = "process exited before becoming ready"
            break
        win = _find_window(pid)
        delta = _read_log_delta(target, offset)
        if "mpv init failed" in delta:
            reason = "log reports 'mpv init failed'"
            break
        if state.get("start_edit"):
            if win and "edit thumbnails ready:" in delta:
                state["hwnd"] = win[0]
                state["title"] = win[1]
                _write_state(state)
                ready_line = next(l for l in delta.splitlines() if "edit thumbnails ready:" in l)
                time.sleep(0.6)
                if not _pid_alive(pid):
                    reason = "process exited shortly after entering edit mode"
                    break
                return True, ready_line
        elif win and ("mpv initialized:" in delta or "library ready:" in delta):
            state["hwnd"] = win[0]
            state["title"] = win[1]
            _write_state(state)
            ready_line = next(l for l in delta.splitlines() if "mpv initialized:" in l or "library ready:" in l)
            # mpv initialized / library ready fires before the startup video finishes probing/loading.
            settle = 2.5 if state.get("video") else 0.5
            time.sleep(settle)
            if not _pid_alive(pid):
                reason = "process exited shortly after mpv initialized"
                break
            return True, ready_line
        time.sleep(0.15)
    return False, reason


def _stop_state(state: dict | None) -> None:
    if not state:
        _clear_state()
        return
    pid = state.get("pid")
    if isinstance(pid, int) and _pid_alive(pid):
        _kill_pid(pid)
        print(f"stopped pid={pid}")
    _clear_state()


# --------------------------------------------------------------------------- doctor

def _probe_json(ffprobe: str, path: Path) -> dict | None:
    try:
        out = subprocess.run(
            [ffprobe, "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", str(path)],
            capture_output=True, timeout=30,
        )
        if out.returncode != 0:
            return None
        return json.loads(out.stdout.decode("utf-8", errors="replace"))
    except Exception:
        return None


def cmd_doctor(args: argparse.Namespace) -> int:
    target = Target(args.target, _root_from_arg(args.root))
    results.clear()

    if sys.version_info >= (3, 9):
        ok("python", f"{sys.version.split()[0]} on {sys.platform}")
    else:
        fail("python", f"{sys.version.split()[0]} is too old (need >= 3.9)")

    # process state
    state = _read_state()
    live = _live_state()
    pids = _clipvault_pids()
    if live:
        win = _find_window(live["pid"])
        ok("instance", f"harness-owned instance pid={live['pid']} target={live['target']} window={win[1] if win else '(none)'}")
        if win is None:
            fail("window", f"pid {live['pid']} has no visible top-level window")
    elif pids:
        fail("instance", f"foreign ClipVault.exe running pid={pids}; close it before driving (refuse double-drive)")
    else:
        ok("instance", "no ClipVault.exe running")
        if state:
            warn("state", "stale state.json from a dead instance; run cleanup")

    # build / exe
    if not target.exe.is_file():
        fail("exe", f"missing {rel(target.exe)}" + ("; run: dotnet build src/ClipVault/ClipVault.csproj -c Debug" if target.name == "dev" else "; run: bash scripts/pack.sh"))
    else:
        exe_mtime = target.exe.stat().st_mtime
        info = f"{rel(target.exe)} ({target.exe.stat().st_size // 1024} KB, built {datetime.fromtimestamp(exe_mtime):%Y-%m-%d %H:%M:%S})"
        if target.name == "dev":
            src_files = [p for p in (REPO / "src" / "ClipVault").rglob("*") if p.suffix in (".cs", ".axaml", ".csproj", ".manifest") and "obj" not in p.parts and "bin" not in p.parts]
            newest = max(src_files, key=lambda p: p.stat().st_mtime)
            if newest.stat().st_mtime > exe_mtime + 1:
                fail("exe", info + f"; STALE: {rel(newest)} is newer — rebuild before verifying")
            else:
                ok("exe", info + "; up to date with sources")
        else:
            ok("exe", info + f"; bundle root={rel(target.bundle_root)}")
            try:
                head = subprocess.run(["git", "-C", str(REPO), "rev-parse", "--short", "HEAD"], capture_output=True, timeout=10).stdout.decode().strip()
                dirty = subprocess.run(["git", "-C", str(REPO), "status", "--porcelain"], capture_output=True, timeout=10).stdout.decode().strip()
                ok("git", f"HEAD {head}" + (" (dirty tree; dist may not match sources)" if dirty else " (clean)"))
            except Exception:
                pass
        if target.isolated_root:
            ok("root override", f"CLIPVAULT_ROOT -> {rel(target.root)} (isolated from bundle root {rel(target.bundle_root)})")

    # runtime deps
    libmpv = target.locate_libmpv()
    if libmpv:
        ok("libmpv", f"{libmpv} ({Path(libmpv).stat().st_size // (1024 * 1024)} MB)")
    else:
        fail("libmpv", f"not found for app root {rel(target.root)} (runtime/libmpv/win-x64/libmpv-2.dll or config.json)")

    ffmpeg, ffprobe = target.ffmpeg, target.ffprobe
    for label, path, exe_name in (("ffmpeg", ffmpeg, "ffmpeg.exe"), ("ffprobe", ffprobe, "ffprobe.exe")):
        if not path:
            fail(label, f"{exe_name} not found (runtime/ffmpeg, config.json or PATH)")
        else:
            try:
                r = subprocess.run([path, "-version"], capture_output=True, timeout=15)
                first = r.stdout.decode("utf-8", errors="replace").splitlines()[0] if r.stdout else "(no output)"
                first = first.split(" Copyright")[0].strip()
                ok(label, f"{path} · {first[:70]}" + ("" if r.returncode == 0 else f" · exit {r.returncode}"))
            except Exception as exc:
                fail(label, f"{path} failed to run: {exc}")

    # config
    if target.config_path.exists():
        dq = target.config.get("defaultQuality", "source")
        if dq == "source":
            ok("config", f"{rel(target.config_path)} defaultQuality=source")
        else:
            fail("config", f"{rel(target.config_path)} defaultQuality={dq!r}; selftest requires 'source' (original-first default)")
        if target.config.get("libmpvPath") or target.config.get("ffmpegPath") or target.config.get("ffprobePath"):
            warn("config", "custom tool paths are set in config.json; tool resolution may not reflect the bundled runtime")
    else:
        ok("config", f"{rel(target.config_path)} missing; app will create defaults (defaultQuality=source) on launch")

    # app root writable dirs (app creates them on first launch)
    if target.root.is_dir():
        if os.access(target.root, os.W_OK):
            ok("app root", f"{rel(target.root)} writable (log: {rel(target.log_path)}; proxies: {rel(target.proxies_dir)})")
        else:
            fail("app root", f"{rel(target.root)} is not writable")
    elif _can_create_dir(target.root):
        ok("app root", f"{rel(target.root)} will be created on launch (log: {rel(target.log_path)}; proxies: {rel(target.proxies_dir)})")
    else:
        fail("app root", f"{rel(target.root)} does not exist and cannot be created")

    # test clips
    if ffprobe:
        for rel_path, expect in TEST_CLIPS.items():
            path = REPO / rel_path
            if not path.is_file():
                fail("test clip", f"missing {rel_path}; regenerate with: bash scripts/make-testdata.sh")
                continue
            data = _probe_json(ffprobe, path)
            if not data:
                fail("test clip", f"{rel_path} exists but ffprobe cannot read it")
                continue
            v = next((s for s in data.get("streams", []) if s.get("codec_type") == "video"), None)
            if not v:
                fail("test clip", f"{rel_path} has no video stream")
                continue
            w, h, codec = int(v.get("width", 0)), int(v.get("height", 0)), v.get("codec_name", "")
            try:
                dur = float(data.get("format", {}).get("duration", 0))
            except Exception:
                dur = 0.0
            good = (w == expect["width"] and h == expect["height"] and codec == expect["codec"] and abs(dur - expect["duration"]) <= 0.3)
            (ok if good else fail)("test clip", f"{rel_path}: {codec} {w}x{h} {dur:.2f}s" + ("" if good else " — unexpected shape; regenerate testdata"))
    else:
        warn("test clip", "skipped validation because ffprobe is unavailable")

    # evidence dir
    try:
        ARTIFACTS.mkdir(parents=True, exist_ok=True)
        probe = ARTIFACTS / ".write-test"
        probe.write_text("ok", encoding="utf-8")
        probe.unlink()
        ok("evidence", f"{rel(ARTIFACTS)} writable")
    except Exception as exc:
        fail("evidence", f"cannot write {ARTIFACTS}: {exc}")

    failed = [r for r in results if r[0] == "FAIL"]
    print(f"doctor: {'PASS' if not failed else 'FAIL'} ({len(results) - len(failed)}/{len(results)} checks ok)")
    return 0 if not failed else 1


# --------------------------------------------------------------------------- selftest

def _safe_name(name: str) -> str:
    return re.sub(r"[^A-Za-z0-9._-]+", "_", name).strip("._") or "run"


def cmd_selftest(args: argparse.Namespace) -> int:
    target = Target(args.target, _root_from_arg(args.root))
    _require_exclusive()
    video = Path(args.video)
    if not video.is_absolute():
        video = REPO / video
    if not video.is_file():
        print(f"FAIL: video not found: {video}", file=sys.stderr)
        return 2

    outdir = ARTIFACTS / _safe_name(args.name)
    outdir.mkdir(parents=True, exist_ok=True)
    report = outdir / "report.json"
    if report.exists():
        report.unlink()

    log_offset = _log_size(target)
    if args.scenario == "library":
        argv = [str(target.exe), "--selftest-library", str(video), "--selftest-report", str(report)]
    elif args.scenario == "m2":
        argv = [str(target.exe), "--selftest-m2", str(video), "--selftest-report", str(report)]
    elif args.scenario == "m3":
        argv = [str(target.exe), "--selftest-m3", str(video), "--selftest-report", str(report)]
    elif args.scenario == "m4":
        argv = [str(target.exe), "--selftest-m4", str(video), "--selftest-report", str(report)]
    elif args.scenario == "m5":
        argv = [str(target.exe), "--selftest-m5", str(video), "--selftest-report", str(report)]
        if getattr(args, "benchmark_count", None):
            argv += ["--selftest-m5-count", str(args.benchmark_count)]
    elif args.scenario == "media":
        argv = [str(target.exe), "--selftest-media", str(video), "--selftest-report", str(report)]
    elif args.scenario == "eof":
        argv = [str(target.exe), "--selftest-eof", str(video), "--selftest-report", str(report)]
    else:
        argv = [str(target.exe), "--selftest", str(video), "--selftest-report", str(report)]
        if args.scenario == "proxy-failure":
            argv.append("--selftest-proxy-failure")
        if args.proxy_height != 720:
            argv += ["--selftest-proxy-height", str(args.proxy_height)]
    (outdir / "command.txt").write_text(" ".join(argv) + "\n", encoding="utf-8")

    print(f"running selftest: {rel(video)} -> {rel(outdir)}"
          + (f" [scenario={args.scenario}, proxy={args.proxy_height}p]" if args.scenario != "default" or args.proxy_height != 720 else "")
          + (f" [root={rel(target.root)}]" if target.isolated_root else ""))
    t0 = time.monotonic()
    try:
        proc = subprocess.run(argv, cwd=str(REPO), env=_child_env(target), capture_output=True, timeout=300)
        rc = proc.returncode
        stdout = proc.stdout.decode("utf-8", errors="replace")
        stderr = proc.stderr.decode("utf-8", errors="replace")
    except subprocess.TimeoutExpired as exc:
        rc = 124
        stdout = (exc.stdout or b"").decode("utf-8", errors="replace")
        stderr = (exc.stderr or b"").decode("utf-8", errors="replace") + "\nTIMEOUT after 300s"
    elapsed = time.monotonic() - t0

    (outdir / "stdout.txt").write_text(stdout, encoding="utf-8")
    (outdir / "stderr.txt").write_text(stderr, encoding="utf-8")
    (outdir / "exitcode.txt").write_text(f"{rc}\n", encoding="utf-8")
    log_delta = _read_log_delta(target, log_offset)
    (outdir / "clipvault-log.txt").write_text(log_delta, encoding="utf-8")

    passed = False
    checks: list[dict] = []
    if report.is_file():
        try:
            data = json.loads(report.read_text(encoding="utf-8"))
            passed = bool(data.get("Passed")) and rc == 0
            checks = data.get("Checks", [])
        except Exception as exc:
            (outdir / "parse-error.txt").write_text(str(exc), encoding="utf-8")
    else:
        print("FAIL: selftest did not write a report (see stdout.txt / stderr.txt)")

    expected = EXPECTED_CHECKS.get(args.scenario)
    if report.is_file() and expected is not None and len(checks) != expected:
        print(f"selftest: FAIL expected {expected} checks for scenario '{args.scenario}', report has {len(checks)}; "
              f"update EXPECTED_CHECKS in control_clipvault.py if the scenario legitimately changed")
        print(f"selftest: FAIL evidence={rel(outdir)}/")
        return 1

    for c in checks:
        print(f"  [{'PASS' if c.get('Passed') else 'FAIL'}] {c.get('Name')} | {c.get('Detail')}")
    bad = [c for c in checks if not c.get("Passed")]
    if not report.is_file():
        tail = (stdout + stderr).strip().splitlines()[-8:]
        for line in tail:
            print("  | " + line)
    print(
        f"selftest: {'PASS' if passed else 'FAIL'} checks={len(checks) - len(bad)}/{len(checks)} "
        f"exit={rc} wall={elapsed:.1f}s evidence={rel(outdir)}/ (report.json, stdout.txt, stderr.txt, clipvault-log.txt, exitcode.txt)"
    )
    return 0 if passed else 1


# --------------------------------------------------------------------------- gui lifecycle

def _resolve_video_arg(video: str | None) -> Path | None:
    if not video:
        return None
    p = Path(video)
    if not p.is_absolute():
        p = REPO / p
    if not p.is_file():
        raise SystemExit(f"video not found: {video}")
    return p


def cmd_launch(args: argparse.Namespace) -> int:
    target = Target(args.target, _root_from_arg(args.root))
    live = _live_state()
    if live:
        print(f"REFUSED: harness instance already running pid={live['pid']} (run stop or cleanup first)", file=sys.stderr)
        return 2
    if _read_state():
        _clear_state()
    _require_exclusive()
    video = _resolve_video_arg(args.video)
    state = _launch_process(target, video, _log_size(target))
    ready, info = _wait_ready(target, state)
    if not ready:
        _stop_state(state)
        print(f"launch: FAIL pid={state['pid']} did not become ready: {info}")
        print("next: inspect data/clipvault.log, or run doctor")
        return 1
    print(f"launch: READY pid={state['pid']} hwnd={hex(state['hwnd'])} title={state['title']!r}")
    print(f"  ready line: {info}")
    if video:
        print(f"  startup video: {rel(video)}")
    print(f"  app root: {rel(target.root)}" + (" (CLIPVAULT_ROOT override)" if target.isolated_root else ""))
    return 0


def cmd_status(args: argparse.Namespace) -> int:
    state = _read_state()
    if not state:
        print("status: no instance recorded by control-clipvault")
        return 1
    alive = _pid_alive(state.get("pid", -1))
    win = _find_window(state["pid"]) if alive else None
    print(f"status: pid={state.get('pid')} alive={alive} target={state.get('target')} started={state.get('started_at')}")
    if win:
        print(f"  window: hwnd={hex(win[0])} title={win[1]!r}")
    else:
        print("  window: (none)")
    print(f"  video: {state.get('video') or '(none)'}")
    return 0 if alive and win else 1


def cmd_screenshot(args: argparse.Namespace) -> int:
    state = _live_state()
    if not state:
        print("FAIL: no live instance; run launch first", file=sys.stderr)
        return 2
    win = _find_window(state["pid"])
    if not win:
        print(f"FAIL: pid {state['pid']} has no visible window; run doctor", file=sys.stderr)
        return 1
    out = Path(args.out)
    if not out.is_absolute():
        out = REPO / out
    w, h = _capture_window_png(win[0], out)
    log_side = out.with_suffix(".log.txt")
    log_side.write_text(_read_log_delta(Target(state["target"], state.get("root")), state["log_offset"]), encoding="utf-8")
    print(f"screenshot: {rel(out)} ({w}x{h}) title={win[1]!r}")
    print(f"  log excerpt: {rel(log_side)}")
    return 0


def cmd_stop(args: argparse.Namespace) -> int:
    state = _read_state()
    if not state:
        print("stop: nothing to stop")
        return 0
    _stop_state(state)
    return 0


def cmd_cleanup(args: argparse.Namespace) -> int:
    state = _read_state()
    if state:
        _stop_state(state)
    else:
        print("cleanup: no recorded instance")
    # Scratch only: keep all evidence under .artifacts/verify-clipvault/.
    for name in ("state.json",):
        try:
            (ARTIFACTS / name).unlink()
        except FileNotFoundError:
            pass
    print("cleanup: state removed; evidence kept in " + rel(ARTIFACTS))
    return 0


def cmd_capture(args: argparse.Namespace) -> int:
    target = Target(args.target, _root_from_arg(args.root))
    if _live_state():
        print("REFUSED: a launched instance is already running; stop it first", file=sys.stderr)
        return 2
    _require_exclusive()
    video = _resolve_video_arg(args.video)
    out = Path(args.out)
    if not out.is_absolute():
        out = REPO / out
    if args.edit and video is None:
        print("capture: --edit requires --video", file=sys.stderr)
        return 2
    state = _launch_process(target, video, _log_size(target), start_edit=args.edit)
    try:
        ready, info = _wait_ready(target, state)
        if not ready:
            print(f"capture: FAIL pid={state['pid']} did not become ready: {info}")
            return 1
        if args.settle > 0:
            time.sleep(args.settle)
        win = _find_window(state["pid"])
        if not win:
            print("capture: FAIL window not found after settling")
            return 1
        w, h = _capture_window_png(win[0], out)
        log_delta = _read_log_delta(target, state["log_offset"])
        out.with_suffix(".log.txt").write_text(log_delta, encoding="utf-8")
        print(f"capture: {rel(out)} ({w}x{h}) title={win[1]!r}")
        print(f"  ready: {info}")
        print(f"  log excerpt: {rel(out.with_suffix('.log.txt'))}")
        if "probe failed:" in log_delta:
            print("  WARN: log contains 'probe failed' — startup video metadata probe did not succeed")
        return 0
    finally:
        _stop_state(state)


def _resolve_bash() -> str | None:
    """Real bash for pack.sh: never the WSL stub at %SystemRoot%\\System32\\bash.exe.

    The stub launches WSL distros (mojibake, wrong paths) instead of running the
    script. Prefer a Git Bash discovered via `git` on PATH or common install dirs.
    """
    bash = shutil.which("bash")
    stub = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "bash.exe"
    if bash and Path(bash).resolve() != stub.resolve():
        return bash
    candidates: list[Path] = []
    git = shutil.which("git")
    if git:
        git_dir = Path(git).resolve().parent  # <Git>/cmd/git.exe or <Git>/bin/git.exe
        candidates += [git_dir.parent / "bin" / "bash.exe", git_dir / "bash.exe"]
    pf = os.environ.get("ProgramFiles", r"C:\Program Files")
    pf86 = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
    candidates += [Path(pf) / "Git" / "bin" / "bash.exe", Path(pf86) / "Git" / "bin" / "bash.exe"]
    for c in candidates:
        if c.is_file():
            return str(c)
    return None


def cmd_pack(args: argparse.Namespace) -> int:
    if _live_state():
        print("REFUSED: a launched instance is running; stop it before rebuilding dist/", file=sys.stderr)
        return 2
    bash = _resolve_bash()
    if not bash:
        stub = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "bash.exe"
        found = shutil.which("bash")
        if found and Path(found).resolve() == stub.resolve():
            print("FAIL: `bash` on PATH is the WSL stub (System32\\bash.exe), and no Git Bash was found. "
                  "Install Git or prepend its bin dir (e.g. C:\\Program Files\\Git\\bin) to PATH, "
                  "then rerun `pack`.", file=sys.stderr)
        else:
            print("FAIL: bash not found on PATH; run `bash scripts/pack.sh` from Git Bash instead", file=sys.stderr)
        return 2
    outdir = ARTIFACTS / "pack"
    outdir.mkdir(parents=True, exist_ok=True)
    log_path = outdir / "pack.log"
    t0 = time.monotonic()
    print("pack: running bash scripts/pack.sh (rebuilds dist/ClipVault, may take a while)...")
    try:
        proc = subprocess.run([bash, str(REPO / "scripts" / "pack.sh")], cwd=str(REPO), capture_output=True, timeout=900)
        rc = proc.returncode
        text = proc.stdout.decode("utf-8", errors="replace") + proc.stderr.decode("utf-8", errors="replace")
    except subprocess.TimeoutExpired as exc:
        rc = 124
        text = (exc.stdout or b"").decode("utf-8", errors="replace") + "\nTIMEOUT after 900s\n"
    elapsed = time.monotonic() - t0
    log_path.write_text(text, encoding="utf-8")
    (outdir / "pack.exit.txt").write_text(f"{rc}\n", encoding="utf-8")
    for line in text.strip().splitlines()[-6:]:
        print("  | " + line)
    exe = REPO / "dist" / "ClipVault" / "ClipVault.exe"
    dist_ok = rc == 0 and exe.is_file()
    print(f"pack: {'PASS' if dist_ok else 'FAIL'} exit={rc} wall={elapsed:.1f}s exe={'present' if exe.is_file() else 'missing'} log={rel(log_path)}")
    return 0 if dist_ok else 1


# --------------------------------------------------------------------------- bench

def cmd_bench(args: argparse.Namespace) -> int:
    """Cold start (library ready / mpv initialized) + working set, N runs per mode."""
    exe = Target(args.target, None).exe
    if not exe.is_file():
        print(f"FAIL: target exe missing: {rel(exe)}", file=sys.stderr)
        return 2
    _require_exclusive()
    video = _resolve_video_arg(args.video)
    modes = [("library", None)]
    if video is not None:
        modes.append(("video", video))

    rows: list[dict] = []
    for mode, clip in modes:
        for i in range(1, max(1, args.runs) + 1):
            # Fresh isolated root per run so each sample is a true cold start.
            root = ARTIFACTS / "roots" / f"bench-{args.target}-{mode}-{i}"
            shutil.rmtree(root, ignore_errors=True)
            root.mkdir(parents=True, exist_ok=True)
            target = Target(args.target, str(root))
            if not target.locate_libmpv():
                print(f"FAIL: libmpv-2.dll not found for {args.target}", file=sys.stderr)
                return 2
            marker = "mpv initialized:" if clip is not None else "library ready:"
            argv = [str(target.exe)] + ([str(clip)] if clip is not None else [])
            t0 = time.perf_counter()
            proc = subprocess.Popen(
                argv, cwd=str(REPO), env=_child_env(target),
                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                close_fds=True,
                creationflags=subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP,
            )
            ready_ms: float | None = None
            deadline = time.perf_counter() + 30.0
            while time.perf_counter() < deadline:
                if proc.poll() is not None:
                    break
                try:
                    txt = target.log_path.read_text(encoding="utf-8", errors="replace")
                except OSError:
                    txt = ""
                if marker in txt:
                    ready_ms = (time.perf_counter() - t0) * 1000
                    break
                time.sleep(0.01)
            row: dict = {"mode": mode, "run": i, "ok": ready_ms is not None}
            if ready_ms is None:
                row["error"] = "timeout waiting for marker" if proc.poll() is None else "process exited early"
                if proc.poll() is None:
                    _kill_pid(proc.pid)
            else:
                # Settle so startup video probe / first frame arrive before sampling (matches baseline).
                time.sleep(2.5 if clip is not None else 1.5)
                mem = _process_memory(proc.pid)
                alive = proc.poll() is None
                _kill_pid(proc.pid)
                row.update({"ready_ms": round(ready_ms), "alive_after_settle": alive, **(mem or {})})
                if not alive or not mem:
                    row["ok"] = False
                    row["error"] = "process exited during settle" if not alive else "memory sample failed"
            rows.append(row)
            detail = (f"ready_ms={row.get('ready_ms')} ws_mib={row.get('ws_mib')} priv_mib={row.get('priv_mib')}"
                      if row["ok"] else f"FAILED: {row.get('error')}")
            print(f"  bench {mode} run {i}: {detail}")

    out = Path(args.out) if args.out else ARTIFACTS / "bench" / f"bench-{args.target}-{datetime.now():%Y%m%d-%H%M%S}.json"
    if not out.is_absolute():
        out = REPO / out
    out.parent.mkdir(parents=True, exist_ok=True)
    summary: dict = {}
    for mode, _ in modes:
        ok = [r for r in rows if r["mode"] == mode and r["ok"] and "ready_ms" in r]
        if ok:
            summary[mode] = {
                "runs": len(ok),
                "median_ready_ms": round(statistics.median(r["ready_ms"] for r in ok)),
                "median_ws_mib": statistics.median(r["ws_mib"] for r in ok if "ws_mib" in r),
                "median_priv_mib": statistics.median(r["priv_mib"] for r in ok if "priv_mib" in r),
            }
            print(f"bench {mode}: median_ready_ms={summary[mode]['median_ready_ms']} "
                  f"median_ws_mib={summary[mode]['median_ws_mib']} median_priv_mib={summary[mode]['median_priv_mib']} "
                  f"(n={summary[mode]['runs']})")
        else:
            print(f"bench {mode}: no successful runs")
    out.write_text(json.dumps({"target": args.target, "runs": args.runs, "video": str(video) if video else None,
                               "summary": summary, "rows": rows}, ensure_ascii=False, indent=2), encoding="utf-8")
    passed = all(r["ok"] for r in rows) and len(rows) == len(modes) * max(1, args.runs)
    print(f"bench: {'PASS' if passed else 'FAIL'} evidence={rel(out)}")
    return 0 if passed else 1


# --------------------------------------------------------------------------- main

def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog="control-clipvault", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)

    def add_target(sp: argparse.ArgumentParser, with_root: bool = True) -> None:
        sp.add_argument("--target", choices=["dev", "dist"], default="dev", help="which build to drive (default: dev)")
        if with_root:
            sp.add_argument("--root", default=None, help="isolated writable app root dir (passed as CLIPVAULT_ROOT; tools still come from the bundle)")

    sp = sub.add_parser("doctor", help="read-only health check")
    add_target(sp)
    sp.set_defaults(func=cmd_doctor)

    sp = sub.add_parser("selftest", help="run the built-in --selftest harness and archive evidence")
    sp.add_argument("--video", required=True, help="video clip, e.g. testdata/clip_4k_h264.mp4")
    sp.add_argument("--name", required=True, help="evidence folder name under .artifacts/verify-clipvault/")
    sp.add_argument("--proxy-height", type=int, choices=[480, 720, 1080], default=720, help="proxy tier exercised by the selftest (default 720)")
    sp.add_argument("--benchmark-count", type=int, default=None, help="synthetic entry count for --scenario m5 (default 1000)")
    sp.add_argument("--scenario", choices=["default", "proxy-failure", "library", "m2", "m3", "m4", "m5", "media", "eof"], default="default", help="selftest scenario (default, proxy-failure fallback check, library CRUD check, m2 search/relocation check, m3 backup/restore check, m4 editing check, m5 import benchmark, media process module check, or eof replay check)")
    add_target(sp)
    sp.set_defaults(func=cmd_selftest)

    sp = sub.add_parser("launch", help="start the GUI and wait until ready")
    sp.add_argument("--video", default=None, help="optional startup video")
    add_target(sp)
    sp.set_defaults(func=cmd_launch)

    sp = sub.add_parser("screenshot", help="capture the launched window to PNG")
    sp.add_argument("--out", required=True, help="output PNG path (relative to repo root)")
    sp.set_defaults(func=cmd_screenshot)

    sp = sub.add_parser("status", help="show launched instance state")
    sp.set_defaults(func=cmd_status)

    sp = sub.add_parser("stop", help="stop the recorded instance")
    sp.set_defaults(func=cmd_stop)

    sp = sub.add_parser("cleanup", help="stop recorded instance and clear scratch state")
    sp.set_defaults(func=cmd_cleanup)

    sp = sub.add_parser("pack", help="rebuild dist/ClipVault via scripts/pack.sh and archive the log")
    sp.set_defaults(func=cmd_pack)

    sp = sub.add_parser("bench", help="cold start + working set benchmark (N runs per mode, fresh isolated root each run)")
    sp.add_argument("--target", choices=["dev", "dist"], default="dev", help="which build to measure (default: dev)")
    sp.add_argument("--runs", type=int, default=3, help="runs per mode (default 3)")
    sp.add_argument("--video", default=None, help="optional startup clip; adds a video cold-start mode")
    sp.add_argument("--out", default=None, help="JSON evidence path (default .artifacts/verify-clipvault/bench/bench-<target>-<ts>.json)")
    sp.set_defaults(func=cmd_bench)

    sp = sub.add_parser("capture", help="one-shot launch + settle + screenshot + stop")
    sp.add_argument("--video", default=None, help="optional startup video")
    sp.add_argument("--out", required=True, help="output PNG path (relative to repo root)")
    sp.add_argument("--settle", type=float, default=2.5, help="seconds to wait after ready before capturing (default 2.5)")
    sp.add_argument("--edit", action="store_true", help="open the startup video and enter the M4 edit desk before capturing")
    add_target(sp)
    sp.set_defaults(func=cmd_capture)
    return p


def main() -> int:
    args = build_parser().parse_args()
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
