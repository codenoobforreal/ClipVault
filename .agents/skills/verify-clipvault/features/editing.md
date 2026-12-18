# Edit with lossless cut and merge (M4)

The edit desk reuses the embedded libmpv player, its playback bar volume control and the proxy quality selector. Entering it turns the timeline into a zoomable keyframe timeline with a cached 10-frame thumbnail strip and creates a whole-video default segment that starts selected. Cut points are set at the playhead with `I` / `O`: when a segment is selected they adjust that segment's start/end; when nothing is selected `I` arms a pending start and `O` commits a new segment (appended to the list, overlap allowed) and returns to the unselected state. Starts must be strictly earlier than ends (snapped to keyframes; end may snap to EOF); invalid edits are rejected with the original values kept. `Esc` clears selection / pending start; `Delete`, the card trash icon or the panel button deletes the selected segment with a one-level undo in the InfoBar. Exports stay lossless: one segment with `-c copy` trim; multiple segments by cutting each to temp files, probing parameters, then concat demuxer when signatures match; mismatches are refused with feedback listing the differing fields (no re-encode fallback). libmpv load failure falls back to the system default player.

## Sub-features

- EDIT-1 Enter/exit edit desk from toolbar 「剪辑」/「退出剪辑」 or library entry 「剪辑」; panel visibility, timeline height (68 px + zoom bar in edit, 40 px in playback), segment list, export progress/cancel. Entering resets the viewport to 1× and selects the default whole-video segment.
- EDIT-2 `I` / `O` shortcuts (same handlers as the panel buttons) with keyframe snapping: start snaps to the nearest keyframe, end snaps to the nearest keyframe or EOF and reports the snap offset. Selected segment: `I` / `O` adjust its start/end, keeping selection; start ≥ end or end ≤ start is rejected with a warning and the old value kept. Unselected: `I` sets a pending start (drawn as a dashed marker; pressing `I` again replaces it), `O` without a pending start is rejected, `O` ≤ pending start is rejected keeping the pending start, `O` > pending start commits the segment (appended, overlap with existing segments allowed) and returns to unselected. Keyframes not ready blocks `I` / `O` with feedback.
- EDIT-3 Thumbnail strip: FFmpeg samples 10 frames into a 1600×90 JPG cached at `thumbs/<fingerprint>_strip.jpg`; prefers an existing proxy; cache reused without regeneration; rendered on the timeline with segment overlays (selected highlight + end handles, overlap split into two half-height lanes, index labels), pending-start dashed marker, playhead line and keyframe ticks (visible range only, thinned to ≥3 px spacing).
- EDIT-4 Segment list: WinUI cards with index badge, accent selection bar, monospace range, duration and per-card delete button; read-only start/end display, mode text (selected / pending / unselected), InfoBar feedback (Info/Success/Warning/Error) with an undo-delete action button; remove selected (Delete key / card button / panel button), clear all (confirm dialog when more than one segment); indexes renumbered; timeline ranges and count text (`片段 N 个 · 合计 X.XXs`) kept in sync; export with no segments is rejected before opening the picker.
- EDIT-5 Proxy preview while editing: real ComboBox selection of 720p/1080p/480p generates proxy on demand via FFmpeg, preserves edit panel, height, strip, segments and original time coordinates; switching back restores original hardware decode.
- EDIT-6 Export single segment: `single-cut`, lossless, output MP4, source stream parameters/signature preserved, keyframes present.
- EDIT-7 Export multiple parameter-identical segments: `concat-copy`, lossless, signature preserved, duration ≈ sum of segments.
- EDIT-8 Export parameter-mismatched segments: merge is refused (export returns null, no output file or `.part` left); export feedback and status bar show 「导出失败：片段技术参数不一致，无法合并：段2：…」 listing the differing fields (codec/profile/pixel format/audio presence etc.) and ask the user to unify parameters first; no re-encode is attempted.
- EDIT-9 Cancel export: kills FFmpeg process tree, reports 「已取消导出」, no output file or `.part` temp left behind; work dir removed.
- EDIT-10 System player fallback: edit panel button passes the original to `SystemPlayer.Open`; `OnFileLoadFailed` automatically calls `TrySystemFallback` once; missing original reports 「未找到原片」. The M4 check injects `SystemOpenLauncherOverride` so no OS shell association is triggered (Windows Media Player first-run dialogs and `Process.Start` returning null for shell handoffs made the old real-process check flaky); the real `.mp4` association is a manual check.
- EDIT-11 UI export uses a save-file picker (injectable via `EditExportPathOverride` for tests) with suggested `<stem>_cut|_merged_<timestamp>.mp4`.
- EDIT-12 Timeline zoom: 1× fits the whole video; max zoom shows a ~2 s span (short clips stay at 1×). `Ctrl+Wheel` zooms anchored at the pointer, `Shift+Wheel` and the bottom viewport scrollbar pan; the zoom bar under the timeline has − / + buttons, a logarithmic slider, a `N.N×` label and 「适应」. After the view settles (300 ms debounce) the thumbnail strip is re-extracted for the visible range (`ThumbnailService.EnsureRangeStripAsync`, cached as `thumbs/<fingerprint>_view_<start>_<end>_strip.jpg`); resetting to 1× restores the full strip. Clicking a segment block selects it (and seeks); clicking elsewhere only seeks and never clears selection.
- EDIT-13 Monitoring volume: the playback bar volume control (mute toggle `M`, 0–100 slider / `↑` `↓` in 5% steps, percentage text) is shared by playback and edit mode, writes mpv `volume` / `mute`, persists to `config.json` (`volumePercent`, `muted`, debounced 400 ms) and never changes exported audio.

## How to get to it (user POV)

- Open a video, click toolbar 「剪辑」 (or library entry 「剪辑」) → edit desk opens with thumbnail timeline and zoom bar; a default whole-video segment [first keyframe, duration] is already selected.
- Drag/click timeline to seek; press `I` / `O` to adjust the selected segment, or press `Esc` to deselect and then `I` (start) → `O` (end) to add a new segment (overlaps allowed; after adding you are back to unselected). Click a list card or timeline block to select a segment for `I` / `O` adjustment; press `Esc` to drop the selection or pending start.
- Press `Delete` (or the card trash icon / 「删除选中」) to delete the selected segment; click 「撤销删除」 in the InfoBar to restore it at its original position with selection. 「清空」 empties the list (confirming when more than one segment exists).
- Use `Ctrl+Wheel` / `Shift+Wheel`, the − / + / slider / 「适应」 controls and the viewport bar to zoom and pan a long video; the strip sharpens for the visible window once zooming settles.
- Adjust monitoring volume with the playback bar (mute button, slider, `M`, `↑` / `↓`) in both playback and edit mode.
- Optionally choose 代理 720p in 「画质档位」; continue editing on proxy, switch back to 原始.
- Click 「导出片段 / 合并…」, choose an MP4 output path; watch progress; cancel if needed. Result status shows 无损裁剪 / 无损合并; parameter-mismatched segments are refused with a mismatch feedback message.
- 「退出剪辑」 returns to the plain player timeline (1×, no segments); 「系统播放器打开原片」 opens the original externally.

## Driving it with control-clipvault

Preconditions: build target, test clips exist, no other `ClipVault.exe` or `mpv.exe` running (the test launches and kills its own mpv), interactive desktop.

- **M4 self-test (isolated temp DB/dirs/fixtures):**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m4-edit-desk --scenario m4 --root .artifacts/verify-clipvault/roots/m4-verify
  ```
  Expect `selftest: PASS` (20 checks); report `Metrics.selftest_mode == "m4"` with `thumbnail_strip_path`, `timeline_max_zoom`, `timeline_range_strip`, `timeline_range_span_s`, `volume_step_mpv`, `volume_slider_mpv`, `source_signature`, `single_cut_*`, `lossless_merge_*`, `mismatch_rejected_status`, `external_player_launched`, `system_fallback_launched`.
- **Packaged M4:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m4-dist --scenario m4 --root .artifacts/verify-clipvault/roots/m4-dist2
  ```
- **Edit desk screenshot:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m4-ui --video testdata/clip_4k_h264.mp4 --edit --out .artifacts/verify-clipvault/m4/edit-desk.png --settle 1.0
  ```
  Expect `edit thumbnails ready:` in the log and a window showing the thumbnail strip, selected default segment card (accent bar) and whole-video overlay, zoom bar, volume control and InfoBar hint.
- **Regressions:** rerun `--scenario m3`, `--scenario m2`, `--scenario library`, and default `--selftest` (dev and dist); each expects `selftest: PASS` (default covers plain-playback volume: 23 checks).

## Gotchas

- The thumbnail strip is cached under the isolated root's `thumbs/<fingerprint>_strip.jpg`; range strips use `thumbs/<fingerprint>_view_<start>_<end>_strip.jpg` (0.01 s quantized). Reruns reuse both (cache-hit assertions check mtime unchanged).
- Keyframe times of the 4K H.264 clip are 0,2,4,6,8,10 s (duration 12 s); the test snaps 2.5→2.0, 5.6→6.0, 7.0→6.0 (rejected as start ≥ end), 1.0→0.0 (rejected as end ≤ start), near-EOF→12.0. At 12 s the max zoom is 6× with a 2 s visible span.
- Cut output duration includes AAC priming/timestamp alignment (2–6 s yields ~4.147 s); assertions allow a tolerance window.
- `ClipTechInfo.Signature` excludes `avg_frame_rate` because concat demuxer remux recalculates it; `r_frame_rate`, codec/profile, resolution, pixel format, time base, SAR and audio params are compared.
- The mismatch check seeds an H.264 4K + HEVC 4K segment pair through the export picker path and asserts the merge is refused with mismatch feedback and no output; the cancel check drives the same UI path with a blocking `FakeMediaProcess`, waits for `裁剪` in the progress text, calls `CancelExport`, and asserts 「已取消导出」 with no output/`.part` left.
- The system-player button check injects `SystemOpenLauncherOverride` and asserts the exact video path plus status/feedback; it deliberately does **not** call ShellExecute. `.mp4` (video) and `.mp3` (music) have separate Windows associations — setting mpv as the default music player does not change `.mp4`; launching a fresh WMP association can pop the 「欢迎使用 Windows Media Player」 first-run dialog and return no `Process`, which is why the old real-process check failed on baseline as well. Verify the real association manually in 设置 → 应用 → 默认应用 → 按文件类型选择 `.mp4`. The automatic fallback check injects the same seam so it observes `OnFileLoadFailed → TrySystemFallback` without launching a second real player; the missing-original branch uses `pathOverride`.
- Save-file picker native windows are not OS-automated; `EditExportPathOverride` injects the path and drives the real export handler. Real pointer input (timeline click on a segment block, wheel zoom/pan, card button clicks) is not synthesized: selftest drives the same handlers/workspace methods and checks the resulting state; binding itself is covered by `--phase1-validate` for keyboard accelerators only.
