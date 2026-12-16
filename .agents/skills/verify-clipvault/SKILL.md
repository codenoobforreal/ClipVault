---
name: verify-clipvault
description: Drive and prove ClipVault, a Windows desktop GUI app (Avalonia 12 + libmpv + FFmpeg CLI) that opens videos, plays 4K originals in-app with hardware decoding, seeks by clicking or dragging a timeline, handles playback shortcuts, and generates 1080p, 720p, or 480p proxies on demand with failure fallback. Use when asked to verify playback, controls, timeline seek, proxy or quality switching, or the green packaged build. Launch the real app, run the built-in --selftest entry, capture window evidence, and inspect reports.
---

# Verify ClipVault (M0)

ClipVault has no HTTP or CLI interface; its media library lives in `data/library.db` (SQLite) and is driven through the same window: the `打开视频` button, a startup argument, drag-drop, the `画质档位` ComboBox, the timeline bar, the play/pause button, Space, and ←/→. Scripted driving uses the app's own end-to-end selftest:

```
ClipVault.exe --selftest <video> --selftest-report <report.json>
    [--selftest-proxy-height 480|720|1080] [--selftest-proxy-failure]
```

It runs the real UI code paths (`OpenFileAsync`, ComboBox `SelectionChanged` -> `OnQualitySelectionChanged`, routed window key events through the tunnel shortcut handler, the timeline handlers, proxy failure fallback) on a real Avalonia window with a real libmpv child HWND, real FFmpeg/FFprobe, real hardware decode, and writes a JSON report plus a process exit code. Default playback scenario = 20 checks; `--selftest-proxy-failure` = 6 checks; `--selftest-library <video>` = 23 checks; `--selftest-m2 <video>` = 22 checks; `--selftest-m3 <video>` = 11 checks; `--selftest-m4 <video>` = 18 checks; `--selftest-m5 <video>` = 11 checks; `--selftest-media <video>` = 15 checks; `--selftest-eof <video>` = 6 checks (all use isolated temporary databases/directories/caches, never the real library). GUI-only states (startup, media-library view, layout) are proven with window screenshots. Do not inject synthetic OS keyboard/mouse input into the shared desktop and do not move the cursor; the helper never does.

## Launch

Run everything from the repository root.

- **Dev target** (`--target dev`, default): build once, then run the Debug exe.
  ```
  dotnet build src/ClipVault/ClipVault.csproj -c Debug
  ```
  Exe: `src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe`. Bundle root resolves upward to the repo root because `runtime/libmpv/` lives there; by default its writable root is also the repo root (`data/`, `proxies/`, `config.json`).
- **Packaged target** (`--target dist`): `dist/ClipVault/ClipVault.exe` (self-contained green directory). Bundle root is `dist/ClipVault/`; tools come from `dist/ClipVault/runtime/`. Rebuild with `bash scripts/pack.sh` or the helper's `pack` command.
- **Ad-hoc bundle** (packaging/runtime experiments; the helper's `--target` only knows dev|dist): stage the candidate bundle under `.artifacts/verify-clipvault/<label>/ClipVault/` (copy the current package, then swap binaries inside the copy), set `CLIPVAULT_ROOT` to a fresh isolated dir, and drive `<bundle>/ClipVault.exe --selftest* --selftest-report <artifact>/report.json` directly — same ready/pass rules as above, evidence under `.artifacts/verify-clipvault/`. Validate candidates here first; only swap the canonical `runtime/ffmpeg/` or `runtime/libmpv/` binaries after the candidate is green **and** the user approves (overwriting them breaks dev + pack, they are git-ignored, and the sandbox may reject it).
- **Isolated writable root** (`--root <dir>` on doctor/selftest/capture/launch): the helper sets `CLIPVAULT_ROOT=<dir>` for the app and uses that dir for `config.json`, `data/clipvault.log`, and `proxies/`. Tools still resolve from the target's bundle root (`AppPaths.BundleRoot`). Use `--root .artifacts/verify-clipvault/roots/<label>` for fresh-profile runs, parallel-safe data, and proof that launch works from an empty data dir. Without `--root`, dev and dist share nothing with each other but concurrent runs of the same target would collide, so the helper still refuses to double-drive.
- **Ready means usable:**
  - selftest: the run itself is the lifecycle; it is usable only when the process exits 0 **and** `<artifact>/report.json` exists with `Passed: true` and every `Checks[].Passed` true.
  - GUI (`launch`): the helper waits for a visible top-level window titled `ClipVault · 媒体库与播放` **and** a fresh `mpv initialized:` or `library ready:` line in the target root's `data/clipvault.log`, then settles (2.5 s with a startup video so probe + first frame arrive, 0.5 s without). Starting without a video argument opens the media library view; `library ready: entries=N` reports its count. `launch` prints `launch: READY pid=... hwnd=...`.
- **Empty data dir is fine:** the app creates the root dir (if missing), `data/`, `proxies/`, `thumbs/`, `backups/` and a default `config.json` on startup (`AppPaths` / `AppConfig`). Do not pre-create them.
- **Teardown:** `capture` and `selftest` tear down themselves. `launch` keeps one recorded PID; stop it with `stop` or `cleanup`. Never kill by process name.

## Doctor

```
python .agents/skills/verify-clipvault/scripts/control_clipvault.py doctor [--target dev|dist] [--root <dir>]
```

Read-only; exit 0 only if every check passes. Run it first whenever anything looks off. It checks: Python >= 3.9 on Windows; no foreign `ClipVault.exe` running (refuses double-drive); exe exists, and for dev that it is not stale versus `.cs/.axaml/.csproj/.manifest` sources; libmpv resolves from the root/bundle root; ffmpeg/ffprobe resolve (config override -> bundle `runtime/ffmpeg` -> `PATH`) and execute; `config.json` has `defaultQuality=source` (or is missing, since the app will create defaults); the app root is writable or creatable on launch; both test clips exist and probe as 4K H.264 12.00 s and 4K HEVC 8.00 s; the evidence dir is writable. With `--root`, a passing `root override` line shows the isolated root. `WARN` lines do not fail the check but should be read (for example custom tool paths in `config.json` or a stale helper state file).

Troubleshooting: a dev selftest that fails across every scenario with a bare exit code like `2147516566`, empty stdout, and "You must install or update .NET to run this application" on stderr means the machine-global runtime (`C:\Program Files\dotnet` on Windows) does not cover the TFM in `ClipVault.csproj`. Windows apphosts never fall back to a per-user SDK dir such as `~/.dotnet`; the self-contained dist target is unaffected. Fix: install the matching runtime/SDK machine-wide (merge alongside existing versions; xcopy of the user dir works), or set `DOTNET_ROOT` per process as a stopgap. Do not set `DOTNET_ROOT` persistently — it shadows the machine install for other apps.

## Drive

Helper (Python 3 stdlib, Win32 via ctypes; never sends synthetic input):

```
python .agents/skills/verify-clipvault/scripts/control_clipvault.py <command> ...
```

| Command | What it does |
|---|---|
| `doctor [--target dev\|dist] [--root <dir>]` | read-only health check |
| `selftest --video <clip> --name <label> [--target dev\|dist] [--root <dir>] [--proxy-height 480\|720\|1080] [--scenario default\|proxy-failure\|library\|m2\|m3\|m4\|m5\|media\|eof] [--benchmark-count N]` | runs the exe `--selftest` / `--selftest-library` / `--selftest-m2` / `--selftest-m3` / `--selftest-m4` / `--selftest-m5` / `--selftest-media` with `--selftest-report <artifact>/report.json`; archives stdout, stderr, exit code, report, and the log lines appended during the run; exits 0 only if exit code is 0 and the report passed. Default proxy tier 720; `--scenario proxy-failure` runs the fallback scenario; `--scenario library` runs the 23-check SQLite media library scenario; `--scenario m2` runs the 22-check search/filter/relocation scenario; `--scenario m3` runs the 11-check backup export/import scenario; `--scenario m4` runs the 18-check edit-desk scenario; `--scenario m5` runs the 11-check import benchmark (synthetic count default 1000; `--benchmark-count N` changes it but the pagination check hardcodes offsets 800/1000, so only 1000 passes, plus 20 real small clips); `--scenario media` runs the 15-check media process module scenario; `--scenario eof` runs the 6-check end-of-playback replay scenario |
| `launch [--video <clip>] [--target dev\|dist] [--root <dir>]` | starts the GUI detached with an optional startup video; waits ready; records pid/hwnd/root in `.artifacts/verify-clipvault/state.json` |
| `screenshot --out <png>` | PrintWindow (`PW_RENDERFULLCONTENT`, flag 2) capture of the recorded window; writes `<png>.log.txt` from the recorded root |
| `status` | shows recorded PID, liveness, window title |
| `stop` | terminates only the recorded PID (verifies its image name is `ClipVault.exe`), clears state |
| `capture [--video <clip>] --out <png> [--settle <s>] [--target dev\|dist] [--root <dir>]` | one-shot: launch + ready + settle (default 2.5 s) + screenshot + stop; robust across tool calls |
| `pack` | runs `bash scripts/pack.sh` (rebuilds `dist/ClipVault/`), archives output to `.artifacts/verify-clipvault/pack/pack.log`; refuses while a launched instance is running. Resolves bash via `_resolve_bash`: if `PATH` gives only the `C:\Windows\System32\bash.exe` WSL stub it falls back to Git Bash (from `git` on PATH or `Program Files\Git\bin`) and fails with a clear message when neither works |
| `bench [--target dev\|dist] [--runs N] [--video <clip>] [--out <json>]` | cold-start + working-set benchmark: N runs per mode (library; plus video mode when `--video` is given), each run on a fresh isolated root under `.artifacts/verify-clipvault/roots/bench-*`, timing to the `library ready:` / `mpv initialized:` log marker then sampling working set/private bytes via `GetProcessMemoryInfo`; prints per-run rows and medians, writes JSON evidence to `.artifacts/verify-clipvault/bench/` |
| `cleanup` | stops the recorded instance and removes scratch state; keeps all evidence |

Stable handles for the user paths:

- **Startup video (the same `OpenFileAsync` path used by the picker and drag-drop):** `capture --video testdata/clip_4k_h264.mp4 --out ...png` for a screenshot; `selftest --video testdata/clip_4k_h264.mp4 --name ...` for end-to-end assertions.
- **Playback shortcuts (Space / ←/→ / button label sync):** selftest checks `空格暂停与按钮文案同步（焦点在画质下拉时仍生效）`, `←/→ 快捷键相对 seek ±5s`, `空格恢复播放与按钮文案同步`. It focuses the real `QualityBox` ComboBox and raises in-window routed `KeyDown` events so the window's tunnel handler and label sync are exercised; it does not inject OS-level keys.
- **Timeline click/drag:** selftest checks `暂停态精确 seek`, `单击时间轴：精确 seek 并开始播放`, `拖拽 scrub：关键帧预览 seek 生效`, `拖拽 scrub：松手精确 seek`.
- **Quality tiers:** selftest sets `QualityBox.SelectedItem` (the real ComboBox `SelectionChanged` path into `OnQualitySelectionChanged`) for 720p by default, or 1080p/480p with `--proxy-height`; checks on-demand generation, state-preserving switch, proxy file shape, playback, and switch-back.
- **Proxy failure fallback:** `--scenario proxy-failure` points the proxy service at a non-existent ffmpeg path (failure injected only at the external process boundary); the real `EnsureProxyAsync` fails and `OnProxyJobCompleted` must fall back to the original.
- **H.264 and HEVC Main10 clips:** test with both `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4`.
- **Packaged build:** append `--target dist` to any command; doctor/selftest log lines confirm bundled `dist/ClipVault/runtime/...` tools are used. Add `--root <dir>` to prove bundled tools still work while data/proxies/log go to an isolated root.
- **Media library (M1):** `selftest --scenario library --video <clip> --name <label>` drives schema creation, ingest with FFprobe backfill, dedupe, metadata CRUD, FTS sync, UI binding, picker-handler paths, drag-drop routed events, confirm dialog cancel/confirm, view switching into the player, file status, cascade delete, system player Shell boundary, and a real external player process launch (auto-closed by the test). `capture --root <dir> --out <png>` without a video captures the library view; with an existing `data/library.db` it lists and selects entries. Add `--video <clip> --edit` to capture the M4 edit desk after thumbnails are ready (`edit thumbnails ready:` log line).
- **Edit desk (M4):** `selftest --scenario m4 --video <clip> --name <label>` enters the edit desk on the real libmpv player, validates keyframe snapping (start/end/EOF) and rejection of non-keyframe cuts, waits for the cached thumbnail strip, adds/removes segments, generates and switches 720p proxy preview while editing, exports a single lossless cut and a 2-segment lossless concat, refuses a parameter-mismatched merge with user-visible feedback and no output file, cancels an export via a blocking fake `IMediaProcess` and checks temp cleanup, launches a real external player process (killed afterwards), exits the edit desk, and exercises the automatic system-player fallback via `SystemOpenLauncherOverride` plus the missing-original branch.
- **Import benchmark (M5):** `selftest --scenario m5 --video <clip> --name <label>` generates N synthetic files (1000 by default) and 20 distinct real small H.264 clips, times a single-transaction batch ingest and repeat dedupe, metadata + FTS writes, keyword/CJK/8-condition combined searches, pagination, status refresh, `.mblib` export and rebuild import, then times the real UI batch-ingest path (`IngestFilesAsync`: 4-way parallel FFprobe/fingerprint + single-transaction write) twice. Report `Metrics` includes ms/throughput/archive bytes/ffmpeg paths; thresholds are regression guards, not micro-benchmarks.
- **Media process module:** `selftest --scenario media --video <clip> --name <label>` checks the real `SystemMediaProcess` adapter (ffmpeg `-progress` parsing, non-zero exit error with truncated stderr tail, cancellation killing the process tree with temp cleanup) and drives `MediaProbe`, `ClipProbe`, `KeyframeService`, `ProxyService`, `ThumbnailService`, and `EditService` through a fake `IMediaProcess` adapter (argument shape, progress mapping, atomic temp commit/cache hit, non-zero exit/cancel cleanup). 15 checks; 3 need real ffmpeg, 9 are offline via the fake adapter (including one unified ffprobe-parse check), and 3 drive the playback source state machine.
- **Rebuild package:** `pack`.

Feature recipes live in `features/` (start at `features/README.md`). The selftest and helper do not script: the `打开视频` file picker, drag-drop, real pointer events (clicking the play/pause button, opening or selecting in the ComboBox popup, mouse press, move, and release on the timeline), `config.json` `defaultQuality` values other than `source`, custom tool-path overrides, and copying the package to another machine. Never report those entry points as verified through a different path. Report them as unverified with the attempted path and reason.

## Evidence

Everything goes under `.artifacts/verify-clipvault/` (git-ignored). Evidence survives every cleanup.

- **selftest** (`<name>/`): `command.txt`, `report.json` (`Passed`, `Checks[]` name/passed/detail, `Metrics`, `RelevantMpvLogs`), `stdout.txt` (the `[SELFTEST] PASS|FAIL | name | detail` lines), `stderr.txt`, `exitcode.txt`, `clipvault-log.txt` (only log lines appended during this run).
- **GUI**: `<out>.png` (whole window including title bar and video area) plus `<out>.log.txt` (log lines appended since this launch).
- **pack**: `.artifacts/verify-clipvault/pack/pack.log` and `pack.exit.txt`.
- **bench**: `.artifacts/verify-clipvault/bench/bench-<target>-<timestamp>.json` (`summary` medians + per-run `rows`).

Proof standards:

- Drive the real path: the selftest report must come from the exe under test, and its `VideoPath`, `LibmpvPath`, and metrics must point at the target/root being verified (`startup: root=...` for isolated runs; bundled `runtime/...` paths for dist).
- Require both the process exit code and `report.json` `Passed: true` with `Checks` all passing; the helper only exits 0 when both hold. A `RESULT PASS` stdout line without the JSON report is not proof.
- Before verifying a code change, run `python scripts/check-repeated-mistakes.py`; it fails when playback UI state is written outside `MainViewModel.ApplyPlaybackState` or FFmpeg/FFprobe process plumbing appears outside `Media/MediaProcess.cs`. Use `--ref <commit>` to prove a new rule rejects a real past mistake.
- Verify side effects alongside what is visible: proxy generation must be proven by the `<tier> 代理文件（H.264 High <height>）` and `代理与原片时长对齐` checks (ffprobe reads the file on disk at `metrics.proxy_path`, which must exist under the target root's `proxies/`); decode must be proven by `hwdec-current` being non-empty, not `no`, and not `sw*`; mpv errors by `mpv 运行日志无 error/fatal`.
- Fallback proof: `代理生成失败自动回退原片` must show `档位=原始`, `下拉选中=source`, `代理状态="代理生成失败，已回退原片"`, `状态栏="代理生成失败：..."`, `播放源=原片`, `播放源文件未变=True`, `代理文件=未生成`; `回退后原片继续播放且保持硬解` must show advancing position, 3840×2160 render, hardware decode.
- GUI proof: the PNG must show the ClipVault title bar, the loaded video frame, the time text, and the playback badge (`原片 · 3840×2160 · H.264 · D3D11VA 硬解`); state the check IDs/feature IDs with the artifact path.
- Known gaps to state honestly: selftest delivers keyboard shortcuts as in-process routed `KeyDown` events on the window (no OS input injection); timeline checks still invoke the handlers `TimelineControl` raises directly (pointer press/move/release and capture are not synthesized); proxy selection sets `QualityBox.SelectedItem` rather than pointer-clicking the popup; the fallback scenario swaps the proxy service to a missing ffmpeg path at the process boundary. It replaces the requested tier's cached `<height>p.mp4` proxy before running so every run exercises a real FFmpeg encode. An empty-window PNG shows a light-gray host panel in the video area (the native host child window paints above the black border); that is real M0 behavior, not a capture failure.
- A screenshot alone never proves playback progress; pair it with a selftest run or note that it is a single-frame snapshot.

## Cleanup

- `selftest` and `capture` always stop the instance they started (on failure too).
- `launch` -> `stop`/`cleanup` stops only `state.json`'s PID after checking it is `ClipVault.exe`; if the file is missing, re-running `cleanup` prints `no recorded instance`.
- Cleanup removes only scratch state (`state.json`). It never deletes `.artifacts/verify-clipvault/**` evidence. After cleanup, confirm the artifacts still exist, for example:
  ```
  ls .artifacts/verify-clipvault/<name>/report.json .artifacts/verify-clipvault/<name>/*.png
  ```
- Verification leaves cache/log side effects in the target app root: the clip's `proxies/<fingerprint>_<height>p.mp4` and lines in `data/clipvault.log`. With `--root`, those land in the isolated root dir instead (also under `.artifacts/verify-clipvault/roots/<label>/` when you follow the recipe). These roots are scratch cache/log, not evidence; leaving them is fine, deleting them forces a real re-encode next run, and `cleanup` does not remove them.
- Isolation: without `--root`, dev uses the repo's `data/` and `proxies/`, dist uses `dist/ClipVault/data` and `dist/ClipVault/proxies/`. With `--root`, the app writes only to that root while still loading bundled tools. The helper refuses to launch or selftest while any `ClipVault.exe` is already running. Do not drive an instance you did not start.

## Helpers

- `scripts/control_clipvault.py` — the only helper. Invocation is shown above; requires only `python` (>= 3.9) on `PATH`. Key behaviors: resolves the bundle root by walking up to `runtime/libmpv` (mirrors `AppPaths.BundleRoot`), applies `--root` as `CLIPVAULT_ROOT` and reads config/log/proxies from it (mirrors `AppPaths.Root`), resolves tools in the same order as `MediaTools` (config override, bundle `runtime/ffmpeg`, `PATH`), detects staleness of the dev build, reads the log from an offset per run, captures windows with `PrintWindow` from `user32`/`gdi32` and writes PNG with `zlib` (no Pillow), refuses double-driving or killing a non-ClipVault PID, and runs `pack` via `bash scripts/pack.sh`.

## Feature map

- `features/README.md` — baseline preconditions, driving conventions, proof/skip reporting, entry contract, index.
- `features/open-play-video.md` — open by startup argument (scripted) plus picker/drag-drop (unscripted), in-app 4K playback, hardware decode, badge/metadata, playback controls (Space / ←/→ / label sync scripted; mouse click on the button unscripted).
- `features/timeline-seek.md` — click-anywhere seek + play, drag keyframe preview, release exact seek, keyframe ticks.
- `features/proxy-quality.md` — default original with no auto proxy, on-demand 720p/1080p/480p proxy generation via ComboBox path, state preservation, proxy file and duration checks, failure fallback.
- `features/portable-package.md` — green `dist/ClipVault` layout, bundled tools, packaged selftest and GUI capture, `pack` rebuild, `runtime/VERSIONS.txt` + required-file validation, isolated root and copied-package runs with bundled tools.
- `features/library.md` — M1 media library: create/open SQLite library, ingest with FFprobe backfill, edit metadata, dedupe by path/fingerprint, delete cascade, open in player or system player.
- `features/search-relocation.md` — M2 multi-condition search/filter, pagination, UI filter bar, missing-file tracking, historical-directory and selected-directory relocation by size + content fingerprint.
- `features/backup-restore.md` — M3 `.mblib` export (manifest + library), replace rebuild, merge import with code/fingerprint dedupe and metadata union, archive validation, missing-file marking, auto relocation on import, and UI export/import/confirm flows.
- `features/editing.md` — M4 edit desk: keyframe snapping/validation, thumbnail strip cache, segment list, proxy preview while editing, lossless cut, lossless concat, parameter-mismatch rejection with feedback, cancel/temp cleanup, external player launch, system player fallback.
- `features/import-benchmark.md` — M5 large-batch import benchmark: single-transaction `IngestBatch`, parallel probe/fingerprint UI ingest, synthetic 1000-entry timings, real 20-clip timing, backup round-trip at 1000 entries, and copied green-package verification.
- `features/eof-playback.md` — end-of-playback state and replay:「重播」label and「已播放完毕」badge at EOF, progress snapped to duration, Space and button replay paths, and event-order hardening.
- `features/media-process.md` — media process module: `IMediaProcess` seam, real/fake adapters, progress parsing, cancellation, `MediaTempFile` atomic commit/cleanup, and caller injection checks.
