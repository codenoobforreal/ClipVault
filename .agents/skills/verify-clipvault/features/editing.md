# Edit with lossless cut and merge (M4)

The edit desk reuses the embedded libmpv player and proxy quality selector. Entering it turns the timeline into a keyframe timeline with a cached 10-frame thumbnail strip; the right panel sets cut starts/ends (snapped to keyframes, end may be EOF), validates manual times, manages an ordered segment list, and exports: one segment with lossless `-c copy` trim; multiple segments by cutting each to temp files, probing parameters, then lossless concat demuxer when signatures match; when signatures differ the merge is refused with user-visible feedback listing the mismatched fields (no re-encode fallback). libmpv load failure falls back to the system default player.

## Sub-features

- EDIT-1 Enter/exit edit desk from toolbar 「剪辑」/「退出剪辑」 or library entry 「剪辑」; panel visibility, timeline height, segment list, export progress/cancel.
- EDIT-2 Keyframe snapping: 「起点 = 播放头（吸附）」 and 「终点 = 播放头（吸附）」 snap to nearest keyframe (end also EOF) and report the snap offset; non-keyframe start/end or start≥end are rejected with a message.
- EDIT-3 Thumbnail strip: FFmpeg samples 10 frames into a 1600×90 JPG cached at `thumbs/<fingerprint>_strip.jpg`; prefers an existing proxy; cache reused without regeneration; rendered on the timeline with segment overlays and playhead line.
- EDIT-4 Segment list: add from fields, remove selected/at index, clear; indexes renumbered; timeline ranges and count text (`片段 N 个 · 合计 X.XXs`) kept in sync; export with no segments is rejected before opening the picker.
- EDIT-5 Proxy preview while editing: real ComboBox selection of 720p/1080p/480p generates proxy on demand via FFmpeg, preserves edit panel, height, strip, segments and original time coordinates; switching back restores original hardware decode.
- EDIT-6 Export single segment: `single-cut`, lossless, output MP4, source stream parameters/signature preserved, keyframes present.
- EDIT-7 Export multiple parameter-identical segments: `concat-copy`, lossless, signature preserved, duration ≈ sum of segments.
- EDIT-8 Export parameter-mismatched segments: merge is refused (export returns null, no output file or `.part` left); export feedback and status bar show 「导出失败：片段技术参数不一致，无法合并：段2：…」 listing the differing fields (codec/profile/pixel format/audio presence etc.) and ask the user to unify parameters first; no re-encode is attempted.
- EDIT-9 Cancel export: kills FFmpeg process tree, reports 「已取消导出」, no output file or `.part` temp left behind; work dir removed.
- EDIT-10 System player fallback: edit panel button launches the real system-associated player (mpv on the reference machine) with the original; `OnFileLoadFailed` automatically calls `TrySystemFallback` once; missing original reports 「未找到原片」.
- EDIT-11 UI export uses a save-file picker (injectable via `EditExportPathOverride` for tests) with suggested `<stem>_cut|_merged_<timestamp>.mp4`.

## How to get to it (user POV)

- Open a video, click toolbar 「剪辑」 (or library entry 「剪辑」) → edit desk opens with thumbnail timeline, default start = first keyframe, end = duration.
- Drag/click timeline to seek, press 「起点 = 播放头（吸附）」 / 「终点 = 播放头（吸附）」, optionally type seconds, click 「添加片段」; add more segments; remove/clear as needed.
- Optionally choose 代理 720p in 「画质档位」; continue editing on proxy, switch back to 原始.
- Click 「导出片段 / 合并…」, choose an MP4 output path; watch progress; cancel if needed. Result status shows 无损裁剪 / 无损合并; parameter-mismatched segments are refused with a mismatch feedback message.
- 「退出剪辑」 returns to the plain player timeline; 「系统播放器打开原片」 opens the original externally.

## Driving it with control-clipvault

Preconditions: build target, test clips exist, no other `ClipVault.exe` or `mpv.exe` running (the test launches and kills its own mpv), interactive desktop.

- **M4 self-test (isolated temp DB/dirs/fixtures):**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m4-edit-desk --scenario m4 --root .artifacts/verify-clipvault/roots/m4-verify
  ```
  Expect `selftest: PASS`; report `Metrics.selftest_mode == "m4"` with `thumbnail_strip_path`, `source_signature`, `single_cut_*`, `lossless_merge_*`, `mismatch_rejected_status`, `external_player_*`, `system_fallback_launched`.
- **Packaged M4:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m4-dist --scenario m4 --root .artifacts/verify-clipvault/roots/m4-dist2
  ```
- **Edit desk screenshot:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m4-ui --video testdata/clip_4k_h264.mp4 --edit --out .artifacts/verify-clipvault/m4/edit-desk.png --settle 1.0
  ```
  Expect `edit thumbnails ready:` in the log and a window showing the thumbnail strip, edit panel, keyframes and 0 segments.
- **Regressions:** rerun `--scenario m3`, `--scenario m2`, `--scenario library`, and default `--selftest` (dev and dist); each expects `selftest: PASS`.

## Gotchas

- The thumbnail strip is cached under the isolated root's `thumbs/<fingerprint>_strip.jpg`; reruns reuse it (cache-hit assertion checks mtime unchanged).
- Keyframe times of the 4K H.264 clip are 0,2,4,6,8,10 s (duration 12 s); the test snaps 2.5→2.0, 5.6→6.0, near-EOF→12.0.
- Cut output duration includes AAC priming/timestamp alignment (2–6 s yields ~4.147 s); assertions allow a tolerance window.
- `ClipTechInfo.Signature` excludes `avg_frame_rate` because concat demuxer remux recalculates it; `r_frame_rate`, codec/profile, resolution, pixel format, time base, SAR and audio params are compared.
- The mismatch check seeds an H.264 4K + HEVC 4K segment pair through the export picker path and asserts the merge is refused with mismatch feedback and no output; the cancel check drives the same UI path with a blocking `FakeMediaProcess`, waits for `裁剪` in the progress text, calls `CancelExport`, and asserts 「已取消导出」 with no output/`.part` left.
- The real external player check launches the system-associated `mpv.exe`, records PID/name/exe/title, then kills only that process tree and waits for exit. The automatic fallback check injects `SystemOpenLauncherOverride` so it observes `OnFileLoadFailed → TrySystemFallback` without launching a second real player; the missing-original branch uses `pathOverride`.
- Save-file picker native windows are not OS-automated; `EditExportPathOverride` injects the path and drives the real export handler.
