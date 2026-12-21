# ClipVault verification map

This directory is the maintained source for verifying ClipVault's user-facing behavior (M0). Read this index before driving the app, then use the matching feature file as the recipe. The app has one main GUI window plus modal dialogs (confirm, manual entry, settings, file/folder pickers) and no HTTP/CLI/service surface.

## Baseline preconditions

Start from `../SKILL.md` (Launch / Doctor): repository root, helper invocation, dev|dist target, isolated root, build, doctor gate, teardown, and ready/pass rules. Feature-specific preconditions:
- Seed media: `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4`; regenerate with `dotnet run scripts/make-testdata.cs` if missing; doctor validates their shape.
- `config.json` in the app root must have `"defaultQuality": "source"` (if the root is fresh, the app creates the defaults on launch).
- An interactive, unlocked Windows desktop is required: selftest and GUI capture create a real window and libmpv child HWND; a headless/locked session is an environment failure, not a product failure.

## Driving conventions

- Start every recipe from the baseline state above unless its preconditions say otherwise. Use the helper for all scripted behavior (`selftest`, `capture`, `launch`/`screenshot`); type every command literally, with the exact clip paths, names, and flags shown in the recipe. Exercise both clips (H.264 and HEVC Main10) when the feature claims codec-independent behavior. Restore anything a manual step changed (target selection, `config.json`) before leaving; do not delete evidence or evidence-bearing PNGs/reports.
- Screenshot tier matters: the shell is responsive (`compact` <1080, `standard` 1080–1439, `wide` ≥1440 px), the playback badge renders only in `wide`, and a fresh isolated root launches at 1200×760 (`standard`). State the tier with every PNG; for a badge screenshot use `launch` → `resize --width 1600 --height 900` → `screenshot --out <png>` → `stop`, since `capture` cannot pick a size.

## Proof and skip reporting

Follow `../SKILL.md` Evidence proof standards. In addition: capture the user action and the resulting state, not only the final screen; record the feature ID, check names, and entry point used with every artifact; report an unreachable or unscripted path with the attempted path and the unmet precondition. Known unscripted entry points: `打开视频` file picker, drag-drop onto the window, real pointer input (clicking the play/pause button, opening/selecting in the ComboBox popup, mouse press/move/release on the timeline, expanding 「更多筛选」), the 新建条目 dialog (`ManualEntryDialog`), the 关联本地文件… picker, the 设置 dialog (opening/saving values or clicking 清理关键帧缓存), the main-window Ctrl accelerators (`Ctrl+O`/`Ctrl+L`/`Ctrl+S`/`Ctrl+E`/`Ctrl+Shift+E`, whose binding is covered only by `--phase1-validate`), `config.json` `defaultQuality` values other than `source` and custom tool-path overrides, copying the package to another machine, and Windows SmartScreen/first-run prompts.

Scripted but not OS-level: keyboard shortcut checks invoke the same handlers wired to the window `KeyboardAccelerator`s (accelerator binding itself is covered by real `SendInput` injection in `--phase1-validate`, not by selftest); proxy selection sets `QualityBox.SelectedIndex` (fires the real `SelectionChanged` handler); timeline checks call the scrub handlers `TimelineCanvas` raises directly; fallback failure is injected at the ffmpeg process boundary. State these limits when a task is specifically about OS input routing. Do not report a skipped entry point as verified through a different path (for example, startup-argument loading does not verify the file picker; `QualityBox.SelectedIndex` does not verify opening/clicking the ComboBox popup).

## Features

- [Open a video and play it in-app](./open-play-video.md) · [Seek with the timeline](./timeline-seek.md) · [Choose a preview quality tier](./proxy-quality.md) · [Run the green packaged build](./portable-package.md)
- [Manage the media library](./library.md) · [Search, filter, and relocate originals](./search-relocation.md) · [Export and import .mblib backups](./backup-restore.md) · [Edit with lossless cut and merge](./editing.md)
- [Benchmark large-batch import and verify the portable package](./import-benchmark.md) · [Verify the media process module](./media-process.md) · [Replay from the end of playback](./eof-playback.md) · [Configure app settings](./settings.md)
