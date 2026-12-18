# Seek with the timeline

Timeline seek lets a user jump anywhere in the current video: a single click on the timeline seeks exactly there and starts playback, dragging previews at keyframes for responsiveness and commits an exact seek on release; the bar draws keyframe tick marks when a keyframe list is loaded (entering the edit desk — plain playback does not parse keyframes). In the edit desk the timeline is also zoomable: 1× fits the whole video, `Ctrl+Wheel` zooms anchored at the pointer, `Shift+Wheel` pans, and a zoom bar plus a viewport scrollbar sit below the canvas.

## Sub-features

- `seek-paused-exact` seeks exactly to a target while paused and stays paused (setup path also used by selftest).
- `seek-click-anywhere` left-clicks anywhere on the timeline: exact seek plus playback starts even if the player was paused.
- `seek-drag-preview` dragging along the timeline issues throttled keyframe seeks (lands on the nearest keyframe) while the pointer is down.
- `seek-drag-release` releasing the drag issues an exact seek to the release position.
- `seek-ticks` once keyframes are loaded (entering the edit desk), the timeline draws keyframe ticks, progress fill, and knob from that list; in plain playback the keyframe list stays empty on a fresh open.
- `timeline-zoom` edit-desk zoom bar (1× fit, max zoom ~2 s visible span, logarithmic slider, 「适应」) and viewport scrollbar; zoomed thumbnails are re-extracted for the visible range after a 300 ms debounce; keyframe ticks are limited to the visible range with ≥3 px spacing. Clicking a segment block selects it (seeks as usual); clicking elsewhere never clears selection.

## How to get to it (user POV)

- Play or pause a video so the timeline is populated and then click any point on the bar below the video area.
- Press the left mouse button on the timeline, drag left or right (the knob follows the pointer), and release at the desired position.
- After opening the edit desk (`剪辑`), look at the small vertical ticks on the timeline for keyframe positions; they come from the edit desk's progressive FFprobe keyframe scan.
- In the edit desk, hold `Ctrl` and scroll over the timeline to zoom around the pointer (or use the − / + / slider / 「适应」 controls below it); hold `Shift` and scroll, or drag the viewport bar, to pan when zoomed. Zooming does not change the playhead or segment selection.

## Driving it with control-clipvault

Preconditions:

- `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target (add `--root <dir>` if isolating).
- `testdata/clip_4k_h264.mp4` (12 s, keyframes every 2 s at 0/2/4/6/8/10 s) and `testdata/clip_4k_hevc10.mp4` (8 s, keyframes at 0/2/4/6 s) exist; doctor validates their shape.
- No other `ClipVault.exe` is running.

- **Paused exact seek.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name timeline-h264`. Check `暂停态精确 seek` passes: target `5.000s`, landed within 0.35 s, `暂停=True`, `metrics.exact_seek_landed_s` and `metrics.exact_seek_ms` recorded. The same run also covers plain-playback volume (`监听音量（播放态）`).
- **Click seeks and starts playback.** In the same run, check `单击时间轴：精确 seek 并开始播放` passes: the detail reads `暂停状态单击 2.5s → pause=False，位置 <pos>s，开始播放耗时 <ms> ms` with position past `2.65s`; `metrics.click_to_play_ms` is recorded.
- **Drag preview lands on keyframes.** In the same run, check `拖拽 scrub：关键帧预览 seek 生效` passes: forward preview target ~7.0 s lands at the `6.0s` keyframe, backward preview target ~5.0 s lands at the `4.0s` keyframe; `metrics.scrub_preview_forward_landed_s` / `scrub_preview_back_landed_s` show the landing positions.
- **Release performs an exact seek.** In the same run, check `拖拽 scrub：松手精确 seek` passes: release target `6.500s` lands within 0.45 s, `metrics.scrub_release_to_exact_ms` recorded.
- **HEVC clip timeline.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name timeline-hevc10`. Exit code `0`; the four timeline checks above pass on the 8 s clip as well.
- **Keyframe ticks are drawn in the edit desk.** Run `... control_clipvault.cs capture --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/timeline-gui/ticks.png --settle 1.0 --edit` (enters the edit desk so keyframes load). The PNG timeline row shows evenly spaced tick marks (every 2 s for the test clip), the selected whole-video segment overlay and the zoom bar; a plain `capture` without `--edit` intentionally shows no ticks or zoom bar.
- **Zoom and range strip.** The M4 selftest (`--scenario m4`) calls the same zoom path as the zoom bar: `Timeline.SetZoom(MaxZoom, duration/2)` must produce a centered 2 s viewport, update the zoom label/slider/viewport scrollbar, re-extract `thumbs/<fingerprint>_view_..._strip.jpg` for the visible range (cache reused on a second `EnsureRangeStripAsync` call), and restoring 1× must reload the full strip. Wheel/scrollbar pointer input itself is unscripted.
- **Unscripted pointer path.** Real mouse press/move/release, pointer capture, wheel zoom/pan and click coordinates are not synthesized by the helper. Selftest calls `HandleTimelineScrubStarted/Preview/Completed` (the handlers `TimelineCanvas` raises) and the zoom/hit-test handlers directly. If the task is specifically about mouse hit-testing or pointer capture, report it as `not verified: no scripted pointer entry point`.

## Gotchas

- Click and drag-release are exact seeks; only the in-drag preview snaps to keyframes. Do not assert 5.0 s during the drag preview; expect 4.0 s or 6.0 s from the test clip's 2 s keyframe interval.
- Drag preview is throttled to 70 ms and requires at least 0.01 s of movement; a press with no movement is just a click (press = exact seek + play, release = exact seek).
- A click during paused playback starts playing; a click near EOF or while EOF-paused still seeks exact and resumes per handler logic.
- When paused, the landed position stays exactly at the target; after a click or release during playback the reported position keeps advancing, so tolerance windows are wider than for paused seeks.
- The timeline is disabled until a file is loaded (`HasFile` false): clicking it on the empty window does nothing.
- Range thumbnails are generated by a real FFmpeg call after a 300 ms debounce; wait for `Timeline.StripPath` to change (or `edit range strip ready:` in the log) before sampling, and allow up to ~15 s on busy machines. Leaving edit mode cancels pending strip work.
- Zoom is a pure view transform: `i` / `o` cut points and export always use original-video time; resetting to 1× (or exiting the edit desk) restores the full strip.
- Keep the app window focused/visible for screenshots; `capture` uses `PrintWindow`, which does not depend on z-order, but libmpv's child window still needs an interactive desktop to render frames.
