# ClipVault verification map

This directory is the maintained source for verifying the user-facing behavior of ClipVault (M0). Read this index before driving the app, then use the matching feature file as the recipe. ClipVault is a Windows desktop GUI app (Avalonia 12 + libmpv + FFmpeg CLI) with one window and no HTTP/CLI/service surface.

## Baseline preconditions

- Run every command from the repository root `C:/project/clipvault` (Git Bash on Windows).
- Helper invocation: `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- <command>`.
- Choose one target: dev (`src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe`, bundle root = repo root) or dist (`dist/ClipVault/ClipVault.exe`, bundle root = `dist/ClipVault`). Default is dev; pass `--target dist` for the green package.
- Optional isolated writable root: pass `--root .artifacts/verify-clipvault/roots/<label>` to `doctor`/`selftest`/`capture`/`launch`. The helper sets `CLIPVAULT_ROOT` so the app writes `config.json`, `data/clipvault.log`, and `proxies/` only under that dir, while tools still come from the target's bundle root. This is the recommended baseline for fresh-profile proofs and leaves the repo's `data/`/`proxies/` untouched.
- Build the dev target before verifying code changes: `dotnet build src/ClipVault/ClipVault.csproj -c Debug`. Rebuild the package with `dotnet run scripts/pack.cs` or `... control_clipvault.cs pack` if `dist/` is stale.
- Seed media: `testdata/clip_4k_h264.mp4` (3840×2160, 30 fps, H.264 High, 12.00 s, AAC) and `testdata/clip_4k_hevc10.mp4` (3840×2160, HEVC Main10, 8.00 s). Regenerate with `dotnet run scripts/make-testdata.cs` if missing; doctor validates their shape.
- `config.json` in the app root must have `"defaultQuality": "source"` (if the root is fresh, the app creates the defaults on launch).
- Run `doctor` (with the target and optional root flag) and require exit 0 before driving. Fix every `FAIL` line first.
- No other `ClipVault.exe` may be running. The helper refuses to launch or selftest when a foreign instance exists; never drive an instance started outside this verification run.
- An interactive, unlocked Windows desktop is required: selftest and GUI capture create a real window and libmpv child HWND. A headless/locked session is an environment failure, not a product failure.
- Each run writes evidence to `.artifacts/verify-clipvault/` (git-ignored). Proof artifacts survive cleanup. Isolated root dirs under `.artifacts/verify-clipvault/roots/` are scratch cache/log, not evidence.

## Driving conventions

- Start every recipe from the baseline state above unless its preconditions say otherwise.
- Use the helper for all scripted behavior. `selftest` drives the app's built-in `--selftest` entry (`--proxy-height` 480, 720, or 1080 selects the tier run; scenario check counts are in `../SKILL.md`). `capture` opens the GUI with an optional startup video and captures the whole window with `PrintWindow`. Neither moves the cursor, steals focus, or sends OS-level synthetic keyboard or mouse input.
- Type every command literally, with the exact clip paths, names, and flags shown in the recipe.
- A `selftest` proof requires exit code 0 **and** `report.json` with `Passed: true`. The helper prints each check as `[PASS]`/`[FAIL]` and forces a non-zero exit if either is missing.
- For GUI proofs, use `capture ... --out <png>` (one-shot) or `launch` + `screenshot --out <png>` + `stop`. Name the PNG after the feature and state being proven.
- Exercise both clips (H.264 and HEVC Main10) when the feature claims codec-independent behavior.
- Restore anything a manual step changed (target selection, `config.json`) before leaving. Do not delete evidence or evidence-bearing PNGs/reports.

## Proof and skip reporting

- Capture the user action and the resulting state, not only the final screen.
- selftest proof includes `report.json`, `stdout.txt`, `exitcode.txt`, and `clipvault-log.txt` under `.artifacts/verify-clipvault/<name>/`.
- GUI proof includes the window PNG (title bar + video frame + time text + playback badge visible) and its `<png>.log.txt` excerpt.
- Mutation/side-effect proof requires a second view: the proxy file on disk probed by ffprobe (`<tier>p 代理文件（H.264 High <height>）` + `代理与原片时长对齐` checks, `metrics.proxy_path` exists), or the log's `startup: root=...` tool-resolution line.
- Record the feature ID, check names, and entry point used with every artifact.
- Report an unreachable or unscripted path with the attempted path and the unmet precondition. Known unscripted entry points: `打开视频` file picker, drag-drop onto the window, real pointer input (clicking the play/pause button, opening/selecting in the ComboBox popup, mouse press/move/release on the timeline), `config.json` `defaultQuality` values other than `source` and custom tool-path overrides, copying the package to another machine, and Windows SmartScreen/first-run prompts.
- Scripted but not OS-level: keyboard shortcuts are raised as in-window routed `KeyDown` events with the `QualityBox` ComboBox focused; proxy selection sets `QualityBox.SelectedItem` (fires the real `SelectionChanged` handler); timeline checks call the handlers `TimelineControl` raises directly; fallback failure is injected at the ffmpeg process boundary. State these limits when a task is specifically about OS input routing.
- Do not report a skipped entry point as verified through a different path (for example, startup-argument loading does not verify the file picker; `QualityBox.SelectedItem` does not verify opening/clicking the ComboBox popup).

## Feature entry contract

Each feature file starts with an H1 title and one paragraph describing the user-visible behavior. It then uses exactly four H2 sections in this order.

1. `Sub-features` lists short IDs with one line for each behavior.
2. `How to get to it (user POV)` lists every user entry point.
3. `Driving it with control-clipvault` starts with `Preconditions:` and uses labeled bullets that pair each user action with an exact command and observable result.
4. `Gotchas` lists traps that can waste or invalidate a verification run.

Keep implementation details out of the map. Name only user paths, stable handles, required state, commands, and observable proof.

## Features

- [Open a video and play it in-app](./open-play-video.md) covers startup-argument open (scripted), picker/drag-drop (unscripted), 4K playback progress, hardware decode, playback badge and metadata, and playback controls (Space / ←/→ / button label sync scripted; mouse click on the button unscripted).
- [Seek with the timeline](./timeline-seek.md) covers click-anywhere exact seek plus play, drag keyframe preview, release exact seek, and keyframe tick marks.
- [Choose a preview quality tier](./proxy-quality.md) covers original-first default with no auto proxy, on-demand 720p/1080p/480p proxy generation through the ComboBox selection path, state-preserving switching, proxy file shape and duration alignment, switching back to the original, and failure fallback.
- [Run the green packaged build](./portable-package.md) covers `dist/ClipVault` layout, bundled tool resolution, packaged selftest, packaged GUI launch, `pack` rebuild, and isolated writable root with bundled tools.
- [Manage the media library](./library.md) covers M1 SQLite library creation, ingest with FFprobe backfill, dedupe, metadata editing, file status, cascade delete, view switching, and system player boundary.
- [Search, filter, and relocate originals](./search-relocation.md) covers M2 combined filters (keyword/actor/director/category/code/duration/resolution/codec/status), pagination, UI filter bar, missing-file tracking, and relocation by size + content fingerprint from historical or chosen directories.
- [Export and import .mblib backups](./backup-restore.md) covers M3 archive export, replace rebuild, merge import with dedupe/metadata union, corrupt-archive validation, missing marking, and auto relocation from a target directory during import.
- [Edit with lossless cut and merge](./editing.md) covers M4 edit desk: thumbnail timeline, keyframe snapping, segment list, proxy preview while editing, single-cut/concat-copy lossless export, parameter-mismatch rejection with feedback, cancel cleanup, and system-player fallback.
- [Benchmark large-batch import and verify the portable package](./import-benchmark.md) covers M5: single-transaction batch ingest, parallel UI probe/fingerprint, 1000-entry synthetic timings, real clip batch timing, `.mblib` round-trip at scale, and copied green-package runs.
- [Verify the media process module](./media-process.md) covers the `IMediaProcess` seam: real adapter progress/failure/cancel, `MediaTempFile` atomic commit/cleanup, and fake-adapter checks for probe, keyframes, proxy, thumbnail, and edit single-cut.
- [Replay from the end of playback](./eof-playback.md) covers the EOF state:「重播」button label,「已播放完毕」badge, progress snapped to the full duration, and Space/button replay regression checks.
