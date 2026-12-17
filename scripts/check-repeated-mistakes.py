#!/usr/bin/env python3
"""Guard rails for mistakes this repo has already made twice.

Checks (each error names the fix to use):
  1. FFmpeg/FFprobe process plumbing lives only in Media/MediaProcess.cs. The only other
     allowed Process.Start is the shell association in Library/SystemPlayer.cs.
  2. Playback UI state has one owner: MainViewModel.ApplyPlaybackState. PlayPauseLabel is
    computed, and no other file writes PlayPauseLabel / IsPaused / IsEnded directly.

Usage:
  python scripts/check-repeated-mistakes.py                 # working tree
  python scripts/check-repeated-mistakes.py --ref <git-ref>  # historical tree (proof of regression)
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = "src/ClipVault"
STATE_OWNER = f"{SRC}/ViewModels/MainViewModel.cs"
PROCESS_ALLOWED = {
    f"{SRC}/Media/MediaProcess.cs",
    f"{SRC}/Library/SystemPlayer.cs",
}
PROCESS_RE = re.compile(r"\bnew\s+ProcessStartInfo\b|\bProcess\.Start\s*\(")

STATE_WRITE_RE = re.compile(r"\.(PlayPauseLabel|IsPaused|IsEnded)\s*=(?!=)")
STRING_RE = re.compile(r'\$?"(?:[^"\\]|\\.)*"')


def code_only(line: str) -> str:
    """Drop string literals so interpolated status text cannot look like an assignment."""
    return STRING_RE.sub('""', line)


def sources(ref: str | None):
    if ref:
        names = subprocess.run(
            ["git", "-C", str(ROOT), "ls-tree", "-r", "--name-only", ref, "--", SRC],
            capture_output=True, text=True, check=True,
        ).stdout.splitlines()
        for rel in names:
            if not rel.endswith(".cs") or "/obj/" in rel or "/bin/" in rel:
                continue
            text = subprocess.run(
                ["git", "-C", str(ROOT), "show", f"{ref}:{rel}"],
                capture_output=True, text=True, check=True,
            ).stdout
            yield rel, text
    else:
        base = ROOT / SRC
        for path in sorted(base.rglob("*.cs")):
            if "obj" in path.parts or "bin" in path.parts:
                continue
            yield path.relative_to(ROOT).as_posix(), path.read_text(encoding="utf-8")


def check(ref: str | None) -> list[str]:
    errors: list[str] = []
    owner_seen = False
    for rel, text in sources(ref):
        for lineno, line in enumerate(text.splitlines(), 1):
            code = code_only(line)
            if PROCESS_RE.search(code) and rel not in PROCESS_ALLOWED:
                errors.append(
                    f"{rel}:{lineno}: FFmpeg/FFprobe process plumbing here; "
                    f"use Media/MediaProcess.cs (shell association belongs in Library/SystemPlayer.cs)"
                )
            if "SyncPausedUi(" in code:
                errors.append(
                    f"{rel}:{lineno}: SyncPausedUi is gone; call ApplyPlaybackUi(paused, ended) "
                    f"so MainViewModel.ApplyPlaybackState owns the transition"
                )
            state_match = STATE_WRITE_RE.search(code)
            if rel != STATE_OWNER and state_match:
                prop = state_match.group(1)
                errors.append(
                    f"{rel}:{lineno}: direct write to {prop}; "
                    f"call MainViewModel.ApplyPlaybackState via MainWindow.ApplyPlaybackUi"
                )
        if rel == STATE_OWNER:
            owner_seen = True
            if "_playPauseLabel" in text:
                errors.append(
                    f"{rel}: PlayPauseLabel is still a stored field; make it computed from "
                    f"IsPaused/IsEnded so it cannot drift"
                )
            if "ApplyPlaybackState" not in text:
                errors.append(
                    f"{rel}: missing ApplyPlaybackState; playback state needs a single owner"
                )
    if not owner_seen:
        errors.append(f"missing {STATE_OWNER}")
    return errors


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ref", help="scan files from a git ref instead of the working tree")
    args = ap.parse_args()
    errors = check(args.ref)
    where = f"ref {args.ref}" if args.ref else "working tree"
    if errors:
        print(f"FAIL [{where}] {len(errors)} repeated-mistake violation(s):")
        for err in errors[:60]:
            print("  " + err)
        if len(errors) > 60:
            print(f"  ... and {len(errors) - 60} more")
        return 1
    print(f"PASS [{where}] playback state owner and media process boundary intact")
    return 0


if __name__ == "__main__":
    sys.exit(main())
