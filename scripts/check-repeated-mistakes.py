#!/usr/bin/env python3
"""Guard rails for mistakes this repo has already made twice.

Checks (each error names the fix to use):
  1. FFmpeg/FFprobe process plumbing lives only in Media/MediaProcess.cs. The only other
     allowed Process.Start is the shell association in Library/SystemPlayer.cs.
  2. Playback UI state has one owner: MainViewModel.ApplyPlaybackState. PlayPauseLabel is
     computed, and no other file writes PlayPauseLabel / IsPaused / IsEnded directly.
  3. No hardcoded target-framework literal (net<NN>.<M>, e.g. the TFM spelled out) outside
     the csproj in live surfaces (README/AGENTS/GLOSSARY, scripts/, .agents/). A TFM bump
     breaks every such path; derive from src/ClipVault/ClipVault.csproj instead.
     Historical reports in docs/ are exempt.
  4. No hardcoded Microsoft.Data.Sqlite / SQLitePCLRaw.bundle_e_sqlite3 version strings in
     scripts/. pack.sh derives them from the csproj and obj/project.assets.json.
  5. Commit subjects on the current branch are Chinese; Conventional Commits prefixes stay
     untranslated. Scans the last 20 subjects of HEAD.
  6. Hex color literals live only in Theme/Tokens.axaml. Views reference alias tokens
     ({StaticResource}/{DynamicResource}); C# custom-drawn controls resolve via
     Application.Current.TryGetResource — no second palette in code.
  7. No StaticResource in App.axaml: Application.Styles is parsed before
     Application.Resources, so StaticResource there throws KeyNotFoundException at startup
     while the build still passes. Use DynamicResource.
  8. FFmpeg shared runtime in runtime/ffmpeg/ is replaced as a set. If any avcodec-*.dll
     is present, ffmpeg.exe/ffprobe.exe must import exactly the av*/sw*/postproc DLL set
     that exists in the directory — no missing DLL, no stray DLL from another library
     series. A partially replaced directory (e.g. 6.x DLLs next to an 8.x exe) breaks the
     dev build and pack.sh while git stays green, because these binaries are not tracked.
  9. No #pragma warning disable in src/: TreatWarningsAsErrors is on in ClipVault.csproj,
     so a suppressed warning is a missed migration. Migrate the obsolete API instead.

Usage:
  python scripts/check-repeated-mistakes.py                 # working tree
  python scripts/check-repeated-mistakes.py --ref <git-ref>  # historical tree (proof of regression)
"""

from __future__ import annotations

import argparse
import re
import struct
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = "src/ClipVault"
CSPROJ = f"{SRC}/ClipVault.csproj"
STATE_OWNER = f"{SRC}/ViewModels/MainViewModel.cs"
PROCESS_ALLOWED = {
    f"{SRC}/Media/MediaProcess.cs",
    f"{SRC}/Library/SystemPlayer.cs",
}
PROCESS_RE = re.compile(r"\bnew\s+ProcessStartInfo\b|\bProcess\.Start\s*\(")

STATE_WRITE_RE = re.compile(r"\.(PlayPauseLabel|IsPaused|IsEnded)\s*=(?!=)")
STRING_RE = re.compile(r'\$?"(?:[^"\\]|\\.)*"')

# rule 6: single color source — hex literals only in Theme/Tokens.axaml
TOKENS_FILE = f"{SRC}/Theme/Tokens.axaml"
HEX_RE = re.compile(r"#[0-9A-Fa-f]{6}\b")
# rule 7: Application.Styles loads before Application.Resources; StaticResource there crashes at startup
APP_AXAML = f"{SRC}/App.axaml"
APP_STATIC_RES_RE = re.compile(r"\{StaticResource\s")

# rule 3/4: live surfaces scanned for version hardcoding
TFM_SURFACE_DIRS = ["scripts", ".agents"]
TFM_SURFACE_FILES = ["README.md", "AGENTS.md", "GLOSSARY.md"]
TFM_SUFFIXES = {".py", ".sh", ".md"}
TFM_RE = re.compile(r"\bnet\d+\.\d+\b")
PKG_VER_RE = re.compile(
    r"\b(Microsoft\.Data\.Sqlite|SQLitePCLRaw\.bundle_e_sqlite3)\s+\d+\.\d+\.\d+"
)

# rule 5: commit subjects must be Chinese (prefixes exempt)
COMMIT_COUNT = 20
CONVENTIONAL_PREFIX_RE = re.compile(r"^(?:merge: )?[a-z]+(?:\([a-z0-9._-]+\))?: ")
CJK_RE = re.compile(r"[\u4e00-\u9fff]")

# rule 8: FFmpeg shared runtime in runtime/ffmpeg/ must be replaced as a set
FFMPEG_RUNTIME_DIR = "runtime/ffmpeg"
FFMPEG_RUNTIME_EXES = ("ffmpeg.exe", "ffprobe.exe")
FFMPEG_DLL_RE = re.compile(r"^(avcodec|avdevice|avfilter|avformat|avutil|postproc|swresample|swscale)-\d+\.dll$")

# rule 9: TreatWarningsAsErrors is the policy — a suppressed warning is a missed migration
PRAGMA_RE = re.compile(r"#pragma\s+warning\s+(?:disable|restore)\b")


def code_only(line: str) -> str:
    """Drop string literals so interpolated status text cannot look like an assignment."""
    return STRING_RE.sub('""', line)


def csproj_tfm(ref: str | None) -> str:
    text = csproj_text(ref)
    match = re.search(r"<TargetFramework>([^<]+)</TargetFramework>", text)
    if not match:
        return ""
    return match.group(1).strip()


def csproj_text(ref: str | None) -> str:
    if ref:
        return subprocess.run(
            ["git", "-C", str(ROOT), "show", f"{ref}:{CSPROJ}"],
            capture_output=True, text=True, check=True,
        ).stdout
    return (ROOT / CSPROJ).read_text(encoding="utf-8")


def live_surface_files(ref: str | None):
    """Yield (relpath, text) for every live-surface file at the given ref (or working tree)."""
    if ref:
        names = subprocess.run(
            ["git", "-C", str(ROOT), "ls-tree", "-r", "--name-only", ref],
            capture_output=True, text=True, check=True,
        ).stdout.splitlines()
        for rel in names:
            path = Path(rel)
            if path.suffix not in TFM_SUFFIXES:
                continue
            if path.parts and path.parts[0] == "docs":
                continue  # historical reports keep the versions they shipped with
            if not (rel in TFM_SURFACE_FILES or (path.parts and path.parts[0] in TFM_SURFACE_DIRS)):
                continue
            text = subprocess.run(
                ["git", "-C", str(ROOT), "show", f"{ref}:{rel}"],
                capture_output=True, text=True, check=True,
            ).stdout
            yield rel, text
    else:
        candidates = [(ROOT / f) for f in TFM_SURFACE_FILES if (ROOT / f).exists()]
        for d in TFM_SURFACE_DIRS:
            base = ROOT / d
            if base.exists():
                candidates.extend(p for p in base.rglob("*") if p.is_file())
        for path in sorted(candidates):
            if path.suffix not in TFM_SUFFIXES:
                continue
            if "obj" in path.parts or "bin" in path.parts:
                continue
            yield path.relative_to(ROOT).as_posix(), path.read_text(encoding="utf-8")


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


def check_versions(ref: str | None) -> list[str]:
    """Rules 3+4: hardcoded TFM / package versions in live surfaces."""
    errors: list[str] = []
    for rel, text in live_surface_files(ref):
        if rel == CSPROJ:
            continue
        for lineno, line in enumerate(text.splitlines(), 1):
            m = TFM_RE.search(line)
            if m:
                errors.append(
                    f"{rel}:{lineno}: hardcoded target-framework literal '{m.group(0)}'; "
                    f"derive from {CSPROJ} (single source of truth) or write "
                    f"bin/Debug/<TargetFramework> -- it breaks on every TFM bump"
                )
            m = PKG_VER_RE.search(line)
            if m:
                errors.append(
                    f"{rel}:{lineno}: hardcoded package version '{m.group(0)}'; "
                    f"derive from {CSPROJ} / obj/project.assets.json like pack.sh does"
                )
    return errors


def check_commits() -> list[str]:
    """Rule 5: recent commit subjects on HEAD must be Chinese (prefix exempt)."""
    subjects = subprocess.run(
        ["git", "-C", str(ROOT), "log", f"-{COMMIT_COUNT}", "--format=%s"],
        capture_output=True, text=True, check=True,
    ).stdout.splitlines()
    errors: list[str] = []
    for subject in subjects:
        core = CONVENTIONAL_PREFIX_RE.sub("", subject)
        if CJK_RE.search(core):
            continue
        errors.append(
            f"commit subject is not Chinese: '{subject}'; rewrite with "
            f"git commit --amend / rebase keeping the Conventional Commits prefix, and "
            f"export a bundle backup before rewriting history"
        )
    return errors


def check_colors(ref: str | None) -> list[str]:
    """Rule 6: hex color literals live only in Theme/Tokens.axaml (single source of truth)."""
    errors: list[str] = []

    def scan(rel: str, text: str, path: Path) -> None:
        if rel == TOKENS_FILE:
            return
        for lineno, line in enumerate(text.splitlines(), 1):
            m = HEX_RE.search(line)
            if m:
                errors.append(
                    f"{rel}:{lineno}: hardcoded color literal '{m.group(0)}'; "
                    f"add an alias token in Theme/Tokens.axaml and reference it with "
                    f"{{DynamicResource Key}} (styles) / {{StaticResource Key}} (views) / "
                    f"Application.Current.TryGetResource (C#)"
                )

    if ref:
        names = subprocess.run(
            ["git", "-C", str(ROOT), "ls-tree", "-r", "--name-only", ref, "--", SRC],
            capture_output=True, text=True, check=True,
        ).stdout.splitlines()
        for rel in names:
            if not (rel.endswith(".axaml") or rel.endswith(".cs")) or "/obj/" in rel or "/bin/" in rel:
                continue
            text = subprocess.run(
                ["git", "-C", str(ROOT), "show", f"{ref}:{rel}"],
                capture_output=True, text=True, check=True,
            ).stdout
            scan(rel, text, Path(rel))
    else:
        base = ROOT / SRC
        for path in sorted(list(base.rglob("*.axaml")) + list(base.rglob("*.cs"))):
            if "obj" in path.parts or "bin" in path.parts:
                continue
            rel = path.relative_to(ROOT).as_posix()
            scan(rel, path.read_text(encoding="utf-8"), path)
    return errors


def check_app_resources(ref: str | None) -> list[str]:
    """Rule 7: no StaticResource in App.axaml — Application.Styles is parsed before
    Application.Resources, so StaticResource there throws KeyNotFoundException at startup
    while the build still passes. DynamicResource resolves lazily and is safe."""
    errors: list[str] = []
    if ref:
        text = subprocess.run(
            ["git", "-C", str(ROOT), "show", f"{ref}:{APP_AXAML}"],
            capture_output=True, text=True, check=False,
        ).stdout
    else:
        path = ROOT / APP_AXAML
        if not path.exists():
            return errors
        text = path.read_text(encoding="utf-8")
    for lineno, line in enumerate(text.splitlines(), 1):
        m = APP_STATIC_RES_RE.search(line)
        if m:
            errors.append(
                f"{APP_AXAML}:{lineno}: StaticResource in App.axaml; "
                f"Application.Styles loads before Application.Resources, use {{DynamicResource}} "
                f"(views may keep StaticResource — only App.axaml crashes at startup)"
            )
    return errors


def _pe_dll_imports(path: Path) -> list[str]:
    """Return the DLL names a PE imports (import directory, name table only)."""
    data = path.read_bytes()
    e_lfanew = struct.unpack_from("<I", data, 0x3C)[0]
    if data[e_lfanew:e_lfanew + 4] != b"PE\x00\x00":
        return []
    coff = struct.unpack_from("<HHIIIHH", data, e_lfanew + 4)
    n_sections, opt_size = coff[1], coff[5]
    opt = e_lfanew + 24
    magic = struct.unpack_from("<H", data, opt)[0]
    dd_off = opt + (112 if magic == 0x20B else 96)
    import_rva, _ = struct.unpack_from("<II", data, dd_off + 8)
    sec_off = opt + opt_size
    sections = []
    for i in range(n_sections):
        vsize, vaddr, raw_size, raw_ptr = struct.unpack_from("<IIII", data, sec_off + i * 40 + 8)
        sections.append((vsize, vaddr, raw_size, raw_ptr))

    def rva_to_off(rva: int) -> int | None:
        for vsize, vaddr, raw_size, raw_ptr in sections:
            if vaddr <= rva < vaddr + max(vsize, raw_size):
                return raw_ptr + (rva - vaddr)
        return None

    off = rva_to_off(import_rva)
    if off is None:
        return []
    names: list[str] = []
    while True:
        _, _, _, name_rva, _ = struct.unpack_from("<IIIII", data, off)
        if name_rva == 0:
            break
        name_off = rva_to_off(name_rva)
        if name_off is None:
            break
        names.append(data[name_off:data.index(b"\x00", name_off)].decode("ascii", "replace").lower())
        off += 20
    return names


def check_ffmpeg_runtime() -> list[str]:
    """Rule 8: runtime/ffmpeg/ shared runtime is replaced as a set (working tree only —
    these binaries are git-ignored, so a ref scan has nothing to compare against)."""
    errors: list[str] = []
    runtime = ROOT / FFMPEG_RUNTIME_DIR
    if not runtime.is_dir():
        return errors
    dlls = {p.name.lower() for p in runtime.iterdir() if p.is_file() and FFMPEG_DLL_RE.match(p.name)}
    if not dlls and not any((runtime / exe).exists() for exe in FFMPEG_RUNTIME_EXES):
        return errors  # static-build layout or empty dir: nothing to cross-check
    for exe_name in FFMPEG_RUNTIME_EXES:
        exe = runtime / exe_name
        if not exe.exists():
            errors.append(
                f"{FFMPEG_RUNTIME_DIR}/{exe_name}: missing while shared runtime DLLs are present; "
                f"replace the FFmpeg shared runtime as a whole set (exe + all av*/sw*/postproc DLLs), "
                f"not file by file"
            )
            continue
        needed = {n for n in _pe_dll_imports(exe) if FFMPEG_DLL_RE.match(n)}
        missing = sorted(needed - dlls)
        extra = sorted(dlls - needed)
        if missing:
            errors.append(
                f"{FFMPEG_RUNTIME_DIR}/{exe_name}: imports {', '.join(missing)} which are absent from "
                f"{FFMPEG_RUNTIME_DIR}/; the shared runtime was partially replaced — copy the whole "
                f"set (exe + all av*/sw*/postproc DLLs) from one build, then run doctor"
            )
        if extra:
            errors.append(
                f"{FFMPEG_RUNTIME_DIR}: stray DLL(s) {', '.join(extra)} not imported by {exe_name}; "
                f"delete the leftovers from the previous build so the runtime stays one consistent set"
            )
    return errors


def check_warning_pragmas(ref: str | None) -> list[str]:
    """Rule 9: no #pragma warning disable/restore in src/ — TreatWarningsAsErrors is the
    migration policy, so a suppressed warning means an obsolete API was hidden, not fixed."""
    errors: list[str] = []
    for rel, text in sources(ref):
        for lineno, line in enumerate(text.splitlines(), 1):
            m = PRAGMA_RE.search(line)
            if m:
                errors.append(
                    f"{rel}:{lineno}: '{m.group(0)}' suppresses a warning; "
                    f"TreatWarningsAsErrors is on in {CSPROJ} — migrate the obsolete API instead "
                    f"(e.g. e.Data->e.DataTransfer, Watermark->PlaceholderText), "
                    f"never #pragma warning disable"
                )
    return errors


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
    errors.extend(check_versions(ref))
    errors.extend(check_commits())
    errors.extend(check_colors(ref))
    errors.extend(check_app_resources(ref))
    errors.extend(check_warning_pragmas(ref))
    if ref is None:
        errors.extend(check_ffmpeg_runtime())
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
    print(f"PASS [{where}] playback state owner, media process boundary, version-source, color-token, app-resource, warning-suppression, and ffmpeg-runtime rules intact")
    return 0


if __name__ == "__main__":
    sys.exit(main())
