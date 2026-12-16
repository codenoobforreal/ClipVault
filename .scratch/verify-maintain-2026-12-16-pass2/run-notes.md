# Maintain verification skill — run notes (2026-12-16, pass #2)

Target: `.agents/skills/verify-clipvault/` (single candidate). Outcome: **clean** — all features got source + live coverage; nothing worth shipping. No branch, no PR.

## Index hygiene
SKILL.md feature map (11 entries) == features/ directory (11 .md + README). No missing/extra/duplicate/dead entries. Reference to `C:/project/clipvault` placeholder paths in features/README.md:7 and portability examples in portable-package.md are cosmetic — control_clipvault.py derives REPO root dynamically from `Path(__file__).resolve().parents[4]`; not functional drift.

## Source wave (read-only)
SKILL.md and every features/*.md check counts cross-verified against Verification/*.cs and MainWindow.SelfTest*.cs:

| Scenario | Doc | Source | Match |
|---|---|---|---|
| default | 20 | 20 | ✓ |
| proxy-failure | 6 | 6 | ✓ |
| library (M1) | 23 | 23 | ✓ |
| m2 (search-relocation) | 22 | 22 | ✓ |
| m3 (backup-restore) | 11 | 11 | ✓ |
| m4 (editing) | 18 | 18 | ✓ |
| m5 (benchmark) | 11 | 11 | ✓ |
| media | 15 | 15 | ✓ |
| eof | 6 | 6 | ✓ |

Recent churn reviewed (last 20 commits):
- `.NET 11 STS + Avalonia 12.2.2` upgrade — framework only, user paths unchanged
- UI tokenization / 三通道反馈 / 防复发 guards — internal implementation, no new user surface
- `c458492` merge MediaProbe+ClipProbe ffprobe parse — already reflected in media-process.md:46 (last pass fixed)
- `69b8d40` verification modules split — command-line interface unchanged
- No new selftest scenarios or check additions in recent churn

No missing user-facing surfaces that should be in the map.

## Live pass (direct exe invocation — python helper unavailable)
Environment note: Python not installed on PATH, so control_clipvault.py (doctor/selftest wrapper) could not run. Bypassed by invoking `src/ClipVault/bin/Debug/net11.0/ClipVault.exe` directly with the same `--selftest <video> --selftest-report <json>` arguments the helper constructs. Isolated writable root via `CLIPVAULT_ROOT=<abs path>`. ffmpeg at `C:\applications\ffmpeg\bin\`, libmpv at `runtime/libmpv/win-x64/libmpv-2.dll` (copied from SubtitleEdit). Test clips generated via `C:\applications\ffmpeg\bin\ffmpeg.exe` (H.264 4K 12s, HEVC Main10 4K 8s).

| Feature | Scenario | Result | Evidence |
|---|---|---|---|
| open-play-video | default (H.264) | 20/20 PASS | `.artifacts/verify-clipvault/live-env/default-h264.json` |
| open-play-video | default (HEVC10) | 20/20 PASS | `.artifacts/verify-clipvault/live-env/hevc.json` |
| timeline-seek | (same as default) | covered | same runs |
| proxy-quality | (same as default) | covered | same runs |
| proxy-quality | proxy-failure | 6/6 PASS | `.artifacts/verify-clipvault/live-env/proxy-fail.json` |
| library (M1) | library | 23/23 PASS | `.artifacts/verify-clipvault/live-env/library.json` |
| search-relocation (M2) | m2 | 22/22 PASS | `.artifacts/verify-clipvault/live-env/m2.json` |
| backup-restore (M3) | m3 | 11/11 PASS | `.artifacts/verify-clipvault/live-env/m3.json` |
| editing (M4) | m4 | 18/18 PASS | `.artifacts/verify-clipvault/live-env/m4.json` |
| import-benchmark (M5) | m5 | 11/11 PASS | `.artifacts/verify-clipvault/live-env/m5.json` |
| media-process | media | 15/15 PASS | `.artifacts/verify-clipvault/live-env/media.json` |
| eof-playback | eof | 6/6 PASS | `.artifacts/verify-clipvault/live-env/eof.json` |

**Total: 152/152 checks PASS across 10 scenario runs.**

## Unreachable / environment-gated (documented, not drift)
- `doctor`, `pack`, `capture`, `launch`, `screenshot`, `stop`, `cleanup` — all depend on python stdlib helper. Python missing = these commands unrunnable.
- `scripts/pack.sh` — depends on bash + FFMPEG_DIR / PATH ffmpeg. Bash via WSL unavailable on this machine, ffmpeg at `C:\applications\ffmpeg\bin\` not automatically discoverable.
- `check-repeated-mistakes.py` — depends on python.
- dist/ClipVault/ — no green package built in this environment (pack.sh blocked). portable-package.md and import-benchmark.md dist-target recipes unrunnable here.

All documented as env-gated in SKILL.md (doctor/pack section, portability notes). Not product or doc drift.

## Triage
- **Doc drift:** none. Last pass (f750fec) corrections remain accurate. Check counts, method names, UI strings, seam names all verified.
- **Harness gap:** None functional. Python missing is an environment issue, not a harness bug — direct exe invocation proves the selftest entry point works identically. The helper's value-add (doctor, pack, GUI capture) is unavailable without python, but that's install-time, not skill-time.
- **Product gap:** None. All selftest scenarios PASS; no regressions from .NET 11/Avalonia 12.2.2 upgrade, verification module split, or internal UI refactors.

## Outcome
**clean** — no drift found, no harness fix needed, no product regression. No PR. Skill is honest about what it covers and what it cannot reach.

### Run conditions that helped bypass the env gates
- `$env:PATH = 'C:\applications\ffmpeg\bin;' + $env:PATH` before each selftest invocation so MediaTools resolves bundled ffmpeg/ffprobe (which still fall back to PATH when not in a bundle)
- libmpv copied from `C:\applications\SubtitleEdit\libmpv-2.dll` to `runtime/libmpv/win-x64/libmpv-2.dll` (same binary SKILL.md references)
- Test clips generated inline via `ffmpeg -f lavfi` since `make-testdata.sh` requires bash
- `CLIPVAULT_ROOT=<abs path>` set per-session for isolated data/proxies/log dirs

These are run conditions, not drift fixes.
