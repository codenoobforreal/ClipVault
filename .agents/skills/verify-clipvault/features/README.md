# ClipVault verification map

This directory is the maintained source for verifying ClipVault's user-facing behavior (M0). Read this index before driving the app, then use the matching feature file as the recipe. The app has one GUI window and no HTTP/CLI/service surface.

## Baseline preconditions

Start from `../SKILL.md` (Launch / Doctor): repository root, helper invocation, dev|dist target, isolated root, build, doctor gate, teardown, and ready/pass rules. Feature-specific preconditions:

- Seed media: `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4`; regenerate with `dotnet run scripts/make-testdata.cs` if missing; doctor validates their shape.
- `config.json` in the app root must have `"defaultQuality": "source"` (if the root is fresh, the app creates the defaults on launch).
- An interactive, unlocked Windows desktop is required: selftest and GUI capture create a real window and libmpv child HWND. A headless/locked session is an environment failure, not a product failure.
- Each run writes evidence to `.artifacts/verify-clipvault/` (git-ignored); proof artifacts survive cleanup. Isolated root dirs under `.artifacts/verify-clipvault/roots/` are scratch cache/log, not evidence.

## Driving conventions

- Start every recipe from the baseline state above unless its preconditions say otherwise.
- Use the helper for all scripted behavior (`selftest`, `capture`, `launch`/`screenshot`). Type every command literally, with the exact clip paths, names, and flags shown in the recipe.
- Exercise both clips (H.264 and HEVC Main10) when the feature claims codec-independent behavior.
- Restore anything a manual step changed (target selection, `config.json`) before leaving. Do not delete evidence or evidence-bearing PNGs/reports.

## Proof and skip reporting

Follow `../SKILL.md` Evidence proof standards. In addition:

- Capture the user action and the resulting state, not only the final screen.
- Record the feature ID, check names, and entry point used with every artifact.
- Report an unreachable or unscripted path with the attempted path and the unmet precondition. Known unscripted entry points: `打开视频` file picker, drag-drop onto the window, real pointer input (clicking the play/pause button, opening/selecting in the ComboBox popup, mouse press/move/release on the timeline), the 设置 dialog (saving values or clearing the keyframe cache), `config.json` `defaultQuality` values other than `source` and custom tool-path overrides, copying the package to another machine, and Windows SmartScreen/first-run prompts.
- Scripted but not OS-level: keyboard shortcut checks invoke the same handlers wired to the window `KeyboardAccelerator`s (accelerator binding itself is covered by real `SendInput` injection in `--phase1-validate`, not by selftest); proxy selection sets `QualityBox.SelectedIndex` (fires the real `SelectionChanged` handler); timeline checks call the scrub handlers `TimelineCanvas` raises directly; fallback failure is injected at the ffmpeg process boundary. State these limits when a task is specifically about OS input routing.
- Do not report a skipped entry point as verified through a different path (for example, startup-argument loading does not verify the file picker; `QualityBox.SelectedIndex` does not verify opening/clicking the ComboBox popup).

## Features

- [Open a video and play it in-app](./open-play-video.md) covers startup-argument open (scripted), picker/drag-drop (unscripted), 4K playback progress, hardware decode, playback badge and metadata, and playback controls (Space / ←/→ / button label sync scripted; mouse click on the button unscripted).
- [Seek with the timeline](./timeline-seek.md) covers click-anywhere exact seek plus play, drag keyframe preview, release exact seek, keyframe tick marks once keyframes are loaded (entering the edit desk), and edit-desk timeline zoom (Ctrl+Wheel, zoom bar, viewport bar, range thumbnail strips).
- [Choose a preview quality tier](./proxy-quality.md) covers original-first default with no auto proxy, on-demand 720p/1080p/480p proxy generation through the ComboBox selection path, state-preserving switching, proxy file shape and duration alignment, switching back to the original, and failure fallback.
- [Run the green packaged build](./portable-package.md) covers `dist/ClipVault` layout, bundled tool resolution, packaged selftest, packaged GUI launch, `pack` rebuild, and isolated writable root with bundled tools.
- [Manage the media library](./library.md) covers M1 SQLite library creation, ingest with FFprobe backfill, dedupe, metadata editing, file status, cascade delete, view switching, and system player boundary.
- [Search, filter, and relocate originals](./search-relocation.md) covers M2 combined filters (keyword/actor/director/category/code/duration/resolution/codec/status), pagination, UI filter bar, missing-file tracking, and relocation by size + content fingerprint from historical or chosen directories.
- [Export and import .mblib backups](./backup-restore.md) covers M3 archive export, replace rebuild, merge import with dedupe/metadata union, corrupt-archive validation, missing marking, and auto relocation from a target directory during import.
- [Edit with lossless cut and merge](./editing.md) covers M4 edit desk: progressive thumbnail timeline (only after entering edit), zoom bar, selected whole-video default segment, `I` / `O` start/end shortcuts (adjust selected / create unselected with overlap), generation vs arrangement ordinals, drag-handle reorder and sort by start time, `S` split at playhead, `Esc` / `Delete` / one-level undo, shared monitoring volume, InfoBar feedback, proxy preview while editing, single-cut/concat-copy lossless export, parameter-mismatch rejection with feedback, cancel cleanup, and system-player fallback.
- [Benchmark large-batch import and verify the portable package](./import-benchmark.md) covers M5: single-transaction batch ingest, parallel UI probe/fingerprint, 1000-entry synthetic timings, real clip batch timing, `.mblib` round-trip at scale, and copied green-package runs.
- [Verify the media process module](./media-process.md) covers the `IMediaProcess` seam: real adapter progress/failure/cancel, `MediaTempFile` atomic commit/cleanup, and fake-adapter checks for probe, keyframes, proxy, thumbnail, and edit single-cut.
- [Replay from the end of playback](./eof-playback.md) covers the EOF state:「重播」button label,「已播放完毕」badge, progress snapped to the full duration, and Space/button replay regression checks.
