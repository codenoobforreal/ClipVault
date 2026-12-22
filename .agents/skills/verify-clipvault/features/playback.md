# Playback: open in-app, seek, quality tiers, and replay

## Sub-features

### Open a video and play it in-app

- `open-startup` opens the video path passed as the first positional argument (or any existing positional file); `open-dialog` opens the native `选择视频文件` picker from the `打开视频` button and loads the chosen file (not scripted); `open-drop` loads the first video file dropped onto the window (not scripted).
- `play-inapp` loads the clip and starts playing in the embedded libmpv child window, position advances during playback; `play-hwdec` decodes 4K H.264 and HEVC Main10 originals with hardware decode (`hwdec-current` is a hardware backend such as `d3d11va`) and renders 3840×2160; `play-info` shows the FFprobe metadata summary in the status bar (`MP4 · H.264 High · 3840×2160 · 30 fps · yuv420p · 13.3 Mbps · 19.0 MB · 音频 AAC 48 kHz 1 ch`) and the playback badge (`原片 · 3840×2160 · H.264 · D3D11VA 硬解`).
- `play-controls` toggles play/pause with the button or Space, seeks ±5 s with ←/→, restarts from 0 when Space is pressed at EOF, and keeps the button label (`暂停` while playing, `播放` while paused) in sync; Space/←/→ work even while the `画质档位` ComboBox has keyboard focus (scripted); clicking the button with a mouse is not scripted.
- `play-focus`: after a video opens, keyboard focus lands on the timeline rather than the `打开视频` button (`打开后焦点落在时间轴而非「打开视频」按钮`: `打开后焦点=Timeline`, `OpenButton.AllowFocusOnInteraction=True`; `metrics.focus_after_open`, `open_button_allow_focus_on_interaction`), so Space/←/→ work immediately without tabbing.
- `play-volume`: the right side of the control row carries monitoring volume shared with the edit desk (see `features/editing.md` EDIT-13): mute toggle (`MuteButton`, `M`) plus a 0–100 slider / `↑` `↓` in 5% steps and percentage text; writes mpv `volume`/`mute`, persists `volumePercent`/`muted` to `config.json` (debounced 400 ms) and never changes exported audio; check `监听音量（播放态）：↑/↓ 步进并写回 mpv、M 静音/取消、保存到 config.json`.
- `play-empty` shows the state when the `播放器` view is selected with no video loaded: disabled `播放`, time `--:-- / --:--`, status hint `点击「打开视频」或将视频文件拖入窗口`; launching with no argument opens the `媒体库` view instead (see `features/library.md`), switch to `播放器` to reach this empty player state. `play-cursor`: hovering the video area shows a normal arrow (or cursor auto-hidden by mpv while playing), never the system busy spinner.

### Seek with the timeline

- `seek-paused-exact` seeks exactly to a target while paused and stays paused (setup path also used by selftest); `seek-click-anywhere` left-clicks anywhere on the timeline: exact seek plus playback starts even if the player was paused.
- `seek-drag-preview` dragging along the timeline issues throttled keyframe seeks (lands on the nearest keyframe) while the pointer is down; `seek-drag-release` releasing the drag issues an exact seek to the release position.
- `seek-ticks` once keyframes are loaded (entering the edit desk), the timeline draws keyframe ticks, progress fill, and knob from that list; in plain playback the keyframe list stays empty on a fresh open.
- `timeline-zoom` edit-desk zoom bar (1× fit, max zoom ~2 s visible span, logarithmic slider, 「适应」) and viewport scrollbar; zoomed thumbnails are re-extracted for the visible range after a 300 ms debounce; keyframe ticks are limited to the visible range with ≥3 px spacing. Clicking a segment block selects it (seeks as usual); clicking elsewhere never clears selection.

### Choose a preview quality tier

- `quality-default-source`: opening a file plays the original and starts no proxy job; no proxy file is created automatically. `quality-select-proxy`: choosing a proxy tier (via the ComboBox selection path) generates `proxies/<fingerprint>_<height>p.mp4` on demand with progress text (`正在生成 720p 代理 N%`), then switches to it when ready (`720p 代理已就绪`); `--proxy-height` covers 1080p/720p/480p.
- `quality-preserve`: switching original -> proxy and proxy -> original preserves current position and paused/playing state. `quality-file`: generated proxy is H.264, height equals the tier (480/720/1080, clamped to source height, even), and its duration matches the original within 0.35 s. `quality-playback`: proxy plays in-app and advances normally with hardware decode. `quality-switch-back`: switching from a playing proxy back to the original restores original rendering size and hardware decode.
- `quality-config-default`: `config.json` `defaultQuality` chooses the startup tier; verification requires `source` (other values are not scripted). `quality-fallback`: a failed proxy generation falls back to the original, resets the ComboBox to `原始（原片 · 硬解）`, keeps the original playing, and shows the notice (scripted via `--scenario proxy-failure`). `quality-cancel`: switching tier/source during generation cancels the old job (not scripted).

### Replay from the end of playback

- EOF-1 `EofChanged` subscription sets `IsEnded`, snaps progress/time to duration, and shows button「重播」plus badge「已播放完毕」. EOF-2 `TogglePlayPause`/Space at end (detected via `EofReached`, `IsEnded`, or near-duration position) seeks 0, clears ended state, resumes and advances. EOF-3 timeline click/drag scrub and ←/→ relative seek away from the end clear ended state immediately; new loads and source switches reset/recompute it. EOF-4 progress ignores the stale final `time-pos` (11.99) while ended at EOF.

## How to get to it (user POV)

### Open a video and play it in-app

- Start `ClipVault.exe <video-path>` from a terminal, or drop a video file onto `ClipVault.exe`; click the `打开视频` button in the top-left toolbar (`Ctrl+O` opens the same picker; binding is OS-level and not scripted by selftest), then choose a file in the `选择视频文件` dialog; drag a video file from Explorer and drop it anywhere on the ClipVault window.
- Use the `播放`/`暂停` button in the control row, press Space to toggle playback, press ← or → to seek ∓5 s; right side of the control row has mute toggle, volume slider and percentage text (`M` mutes, `↑`/`↓` step 5%; playback and the edit desk share the setting).

### Seek with the timeline

- Play or pause a video so the timeline is populated and click any point on the bar below the video area; press the left mouse button on the timeline, drag left or right (the knob follows the pointer), and release at the desired position.
- After opening the edit desk (`剪辑`), look at the small vertical ticks on the timeline for keyframe positions; they come from the edit desk's progressive FFprobe keyframe scan.
- In the edit desk, hold `Ctrl` and scroll over the timeline to zoom around the pointer (or use the − / + / slider / 「适应」 controls below it); hold `Shift` and scroll, or drag the viewport bar, to pan when zoomed. Zooming does not change the playhead or segment selection.

### Choose a preview quality tier

- With a video loaded, open the `画质档位` ComboBox in the toolbar next to `打开视频` and choose `原始（原片 · 硬解）`, `代理 1080p`, `代理 720p`, or `代理 480p`. Watch the amber status text to the right of the ComboBox for generation progress (for example `正在生成 720p 代理 42%`) or readiness (`720p 代理已就绪`).
- On failure the ComboBox goes back to `原始（原片 · 硬解）`, the amber text reads `代理生成失败，已回退原片`, and the status bar shows `代理生成失败：<reason>`. Edit `config.json` `defaultQuality` in the app root (`source` / `1080p` / `720p` / `480p`) before launch to change the startup tier; select the proxy tier again later to reuse the cached proxy file under `proxies/`.

### Replay from the end of playback

- Open or drag a video and let it play to the end: last frame stays, button says「重播」, badge has「已播放完毕」, time shows total duration. Click「重播」or press Space: playback restarts from 00:00 and the button returns to「暂停」. Click/drag timeline or use ←/→ from the end: seek leaves the end and ended state clears.

## Driving it with control-clipvault

### Open a video and play it in-app

Preconditions: `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target (add `--root <dir>` if isolating); `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4` exist and match doctor's validation; no other `ClipVault.exe` is running.

- **Open the 4K H.264 clip through the real app load path.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name open-play-h264`. Exit code `0`; `report.json` has `Passed: true` with all checks passing; `libmpv 初始化` passes with the bundled libmpv path and its reported client API; `原片加载` reports duration `12.000s` and `MP4 · H.264 High · 3840×2160 · 30 fps`.
- **Playback advances in-app.** In the same run, `原片播放推进` passes with `1s 内 <p1>s → <p2>s，pause=False` where `p2` is more than `p1 + 0.35`; `metrics.source_advance_1s` is populated.
- **Focus lands on the timeline.** `打开后焦点落在时间轴而非「打开视频」按钮` passes: `打开后焦点=Timeline（期望 Timeline）；OpenButton.AllowFocusOnInteraction=True（期望 False，点击不抢焦点）`; `metrics.focus_after_open` and `open_button_allow_focus_on_interaction` are recorded.
- **Monitoring volume in playback.** `监听音量（播放态）：↑/↓ 步进并写回 mpv、M 静音/取消、保存到 config.json` passes: `初始=True`; `↓→95%` writes mpv volume 95 / slider 95 / text `95%`; `M` sets mpv mute `yes`; the test then restores 100 / unmuted and writes `config.json`.
- **4K render and hardware decode.** `4K 原片渲染尺寸` reports `mpv 渲染 3840×2160`; `4K 硬件解码` reports `hwdec-current=d3d11va` (non-empty, not `no`, not `sw*`) with an `[info] Using hardware decoding (...)` log line; `metrics.source_hwdec_current` and `metrics.source_drop_frames` are recorded; `mpv 运行日志无 error/fatal` passes with 0 errors.
- **Playback does not parse keyframes.** `播放态不解析关键帧（仅剪辑台解析）` passes: `keyframeSession=无，Keyframes=0，KeyframesReady=False` (keyframes are parsed only after entering the edit desk; keyframe ticks are not rendered on the playback timeline even if a cached list exists).
- **Button label is synced while playing.** `空格暂停与按钮文案同步（焦点在画质下拉时仍生效）` passes: detail shows `播放中文案=暂停（期望 暂停）`, `焦点=QualityBox` (selftest focused the real quality ComboBox first), `焦点确为下拉=True`; after sending Space the detail shows `pause=True`, `vm.IsPaused=True`, `文案=播放（期望 播放）` and `位置 <t>s 保持不推进=True`; `metrics.play_pause_label_before_space` is `暂停`.
- **Space / ← / → work with the ComboBox focused.** The Space check above proves Space while `QualityBox` focused; `←/→ 快捷键相对 seek ±5s` passes with `暂停于 <t>s；→ 目标 <t+5>s 落点 <...>s（暂停=True）；← 目标 <t>s 落点 <...>s（暂停=True）`; `空格恢复播放与按钮文案同步` passes with `pause=False`, `文案=暂停`, advancing position. `metrics.keyboard_test_focus`, `metrics.keyboard_seek_right_landed_s`, `metrics.keyboard_seek_left_landed_s`, `metrics.space_pause_ms`, `metrics.space_resume_ms` are recorded.
- **HEVC Main10 clip plays the same way.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name open-play-hevc10`. Exit code `0` and all checks pass for the 12.00 s HEVC clip, including the keyboard checks.
- **GUI proof of the opened state.** Run `... control_clipvault.cs capture --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/open-play-gui/opened.png --settle 1.5`. Command prints `capture: .artifacts/verify-clipvault/open-play-gui/opened.png (1200x760) title=ClipVault · 媒体库与播放` (the WxH is the actual window size; 1200x760 on the reference machine); the PNG shows the title bar, a rendered video frame, elapsed time text in `mm:ss.ff / 00:12.00` form, the next-action button label, the tier ComboBox `原始（原片 · 硬解）`, and the metadata summary (no keyframe tick marks: plain playback does not parse keyframes). The badge `原片 · 3840×2160 · H.264 · D3D11VA 硬解` is `wide`-tier only (≥1440 px, see `../SKILL.md` Drive), so a 1200×760 capture cannot show it: for badge evidence use `launch --video ... --root ...` → `resize --width 1600 --height 900` → `screenshot --out <png>` → `stop`.
- **GUI proof of the empty player state.** Open the app, switch from the default `媒体库` view to `播放器` with no video loaded (manual step; not scripted), then capture. A no-argument `capture` instead shows the media library view (`入库视频…`, filter bar, `媒体库为空。` hint) — that is the real first-launch state, not an empty player. The empty player shows the title bar, disabled `播放` button, time `--:-- / --:--`, default tier `原始（原片 · 硬解）`, and status hint `点击「打开视频」或将视频文件拖入窗口`; report it as unverified if only `capture` was run.
- **Unscripted entry points.** The `打开视频` dialog, drag-drop, and real mouse clicks on the `播放`/`暂停` button have no helper command; an EOF Space restart is only reachable by manual interaction (the scripted Space checks run around the ~1.7 s position); hovering the video area for `play-cursor` is also manual/pointer-driven (the log line `win mpv child enabled: ... ok=True` confirms the embedded child was re-enabled). If the task targets them, report `not verified: no scripted entry point` with the attempted path; do not substitute startup-argument or selftest results.

### Seek with the timeline

Preconditions: `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target (add `--root <dir>` if isolating); `testdata/clip_4k_h264.mp4` (12 s, keyframes every 2 s at 0/2/4/6/8/10 s; real footage, not a test pattern) and `testdata/clip_4k_hevc10.mp4` (12 s, keyframes at 0/2/4/6/8/10 s) exist, doctor validates their shape; no other `ClipVault.exe` is running.

- **Paused exact seek.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name timeline-h264`. `暂停态精确 seek` passes: target `5.000s`, landed within 0.35 s, `暂停=True`, `metrics.exact_seek_landed_s` and `metrics.exact_seek_ms` recorded.
- **Click seeks and starts playback.** Same run: `单击时间轴：精确 seek 并开始播放` passes with detail `暂停状态单击 2.5s → pause=False，位置 <pos>s，开始播放耗时 <ms> ms` and position past `2.65s`; `metrics.click_to_play_ms` is recorded.
- **Drag preview lands on keyframes.** Same run: `拖拽 scrub：关键帧预览 seek 生效` passes: forward preview target ~7.0 s lands at the `6.0s` keyframe, backward preview target ~5.0 s lands at the `4.0s` keyframe; `metrics.scrub_preview_forward_landed_s` / `scrub_preview_back_landed_s` show the landing positions.
- **Release performs an exact seek.** Same run: `拖拽 scrub：松手精确 seek` passes: release target `6.500s` lands within 0.45 s, `metrics.scrub_release_to_exact_ms` recorded.
- **HEVC clip timeline.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name timeline-hevc10`. Exit code `0`; the four timeline checks above pass on the 12 s clip as well.
- **Keyframe ticks are drawn in the edit desk.** Run `... control_clipvault.cs capture --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/timeline-gui/ticks.png --settle 1.0 --edit` (enters the edit desk so keyframes load). The PNG timeline row shows evenly spaced tick marks (every 2 s for the test clip), the selected whole-video segment overlay and the zoom bar; a plain `capture` without `--edit` intentionally shows no ticks or zoom bar.
- **Zoom and range strip.** The edit-desk selftest (`--scenario edit-desk`) calls the same zoom path as the zoom bar: `Timeline.SetZoom(MaxZoom, duration/2)` must produce a centered 2 s viewport, update the zoom label/slider/viewport scrollbar, re-extract `thumbs/<fingerprint>_view_..._strip.jpg` for the visible range (cache reused on a second `EnsureRangeStripAsync` call), and restoring 1× must reload the full strip. Wheel/scrollbar pointer input itself is unscripted.
- **Unscripted pointer path.** Real mouse press/move/release, pointer capture, wheel zoom/pan and click coordinates are not synthesized by the helper; selftest calls `HandleTimelineScrubStarted/Preview/Completed` (the handlers `TimelineCanvas` raises) and the zoom/hit-test handlers directly. If the task is specifically about mouse hit-testing or pointer capture, report it as `not verified: no scripted pointer entry point`.

### Choose a preview quality tier

Preconditions: `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target, including `config ... defaultQuality=source` (add `--root <dir>` if isolating); `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4` exist (both 3840×2160, so 480p/720p/1080p tiers are distinct from source); no other `ClipVault.exe` is running.

- **Original-first default, no automatic proxy.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264`. `默认原片播放，不自动生成代理` passes: `档位=原始（原片 · 硬解），播放源=原片，代理任务=无，720p 代理文件=未生成`; `metrics.default_quality_key` is `source`, `auto_proxy_started` is `false`, `metrics.requested_proxy_height` is `720`.
- **On-demand 720p generation and state preservation.** Same run: `切到 720p 代理：按需生成并保持播放位置与暂停状态` passes: `选择 720p（经 ComboBox）→ 生成并切换总耗时 <ms> ms（代理生成 <ms> ms）；切换前 3.000s（暂停）→ 切换后 3.000s（pause=True）`; `metrics.proxy_gen_ms` and `metrics.proxy_switch_wait_ms` are recorded. The switch is triggered by setting `QualityBox.SelectedIndex`, which raises the real ComboBox `SelectionChanged` -> `OnQualitySelectionChanged` path.
- **Proxy file side effects.** Same run: `720p 代理文件（H.264 High 720）` passes (height `720`, codec `h264`, size ~1.3 MB for the H.264 clip) and `代理与原片时长对齐` passes (duration difference `0.000s`, within 0.35 s). Confirm on disk: read `metrics.proxy_path` from `.artifacts/verify-clipvault/proxy-h264/report.json` and verify that file exists under the app root's `proxies/` (repo `proxies/` for dev without `--root`, `dist/ClipVault/proxies/` for dist, `<root>/proxies/` with `--root`); `metrics.effective_proxy_height` is `720`.
- **Proxy playback advances with hardware decode.** `代理播放推进` passes: position advances over ~1 s, detail shows `hwdec-current=d3d11va`, render `1280×720`, codec `H.264 / AVC ...`.
- **Switching back to the original while playing.** `播放中切回原片：保持位置与播放状态` passes (position before/after within 1.2 s and keeps playing) and `切回原片后恢复硬解` passes with render `3840×2160` and `hwdec-current=d3d11va`; metrics `back_pos_before_s`, `back_pos_after_s`, `back_hwdec_current`, `back_render_size` populated.
- **1080p tier.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264-1080 --proxy-height 1080`. Exit code `0` and all checks pass; `切到 1080p 代理：按需生成并保持播放位置与暂停状态` passes; `1080p 代理文件（H.264 High 1080）` reports height `1080`, codec `h264`; `代理播放推进` shows render `1920×1080`; `metrics.proxy_path` is `..._1080p.mp4`.
- **480p tier.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264-480 --proxy-height 480`. Exit code `0` and all checks pass; `480p 代理文件（H.264 High 480）` reports height `480` (size ~640 KB for the H.264 clip); `代理播放推进` shows render `854×480`; `metrics.proxy_path` is `..._480p.mp4`.
- **Failure fallback.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-fallback --scenario proxy-failure`. Exit code `0` and all checks pass (`metrics.selftest_mode` = `proxy-failure`): `代理生成失败自动回退原片` detail shows `选择 <tier>p（经 ComboBox，ffmpeg 指向不存在的路径）→ <ms> ms 后回退；档位=原始（原片 · 硬解），下拉选中=source，代理状态="代理生成失败，已回退原片"，状态栏="代理生成失败：未找到 ffmpeg.exe"，播放源=原片，播放源文件未变=True，代理文件=未生成`; `回退后原片继续播放且保持硬解` shows advancing position, render `3840×2160`, `hwdec-current=d3d11va`, `label=暂停`; `mpv 运行日志无 error/fatal` passes. The failure is injected only by pointing the proxy service at a non-existent ffmpeg executable path (process boundary); the fallback code path itself is real.
- **HEVC Main10 source proxies the same way.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name proxy-hevc10`. Exit code `0` and all checks pass; proxy check reports height `720`, codec `h264`, size ~840 KB, duration aligned.
- **Packaged target proxy location.** Run `... control_clipvault.cs selftest --target dist --video testdata/clip_4k_h264.mp4 --name proxy-dist`. Exit code `0`; `metrics.proxy_path` resolves under `dist\ClipVault\proxies\`, and `clipvault-log.txt` shows `proxy ready: ...\dist\ClipVault\proxies\..._720p.mp4`; with `--root <dir>` the proxy lands under `<root>\proxies\` while tools still come from `dist\ClipVault\runtime\`.
- **Unscripted entry points.** Opening/clicking inside the ComboBox popup with a pointer, cancelling an in-flight generation by switching tier/source, reusing an existing cached proxy without re-encoding, `defaultQuality` values other than `source`, and custom tool-path overrides are not scripted; report them as unverified unless driven manually.

### Replay from the end of playback

Preconditions: build target, test clip exists, no other `ClipVault.exe` running, interactive desktop.

- **EOF self-test (isolated root):** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name eof-selftest-dev --scenario eof-replay --root .artifacts/verify-clipvault/roots/eof-verify` — expect `selftest: PASS`; report `Metrics.selftest_mode == "eof-replay"` with `eof_label == "重播"`, `eof_badge` containing「已播放完毕」, `eof_display_position_s == 12`.
- **Packaged EOF:** add `--target dist`; expect `selftest: PASS`.
- **Live UI capture:** launch with `--video testdata/clip_4k_h264.mp4 --root ...`, resize to `wide` (`resize --width 1600 --height 900`; the badge is hidden in the default 1200×760 `standard` tier), wait ≥13 s, screenshot; expect「重播」+ `00:12.00 / 00:12.00` + badge「已播放完毕」. Without the resize the ended state is still proven by the button and time text plus the selftest report's `eof_badge`.
- **Regressions:** rerun default `--selftest`, `--scenario proxy-failure`, and every scenario on dev and dist; each expects `selftest: PASS`.

## Gotchas

### Open a video and play it in-app

- The startup video must be the first positional existing file; arguments starting with `--` are ignored, and a non-existent path falls through to the media library view.
- Space/←/→ are wired as window `KeyboardAccelerator`s and yield while text input is focused; if the label or pause state stops matching the detail, that is a regression of `MainViewModel.ApplyPlaybackState` / `MainWindow.ApplyPlaybackUi` or the shortcut handler. Keyboard checks call the same handlers wired to the `KeyboardAccelerator`s from the selftest, not OS key injection or Win32 focus; real accelerator binding is covered by `--phase1-validate` (real `SendInput` injection); selftest does not exercise OS keyboard routing.
- Before any video is loaded, the native host area renders as a light-gray panel instead of black — real M0 host-window behavior, not a broken capture. Hardware decode depends on the GPU/driver: the dev machine uses `d3d11va`; a `no` or `sw*` `hwdec-current` fails `4K 硬件解码`, record the detail, do not weaken the assertion. An interactive unlocked desktop is required for the libmpv child window and `PrintWindow`; locked or service sessions cannot produce proof. The 4K HEVC clip has no audio track; do not assert audio metadata for it. A single screenshot only proves one frame; pair it with the selftest report when claiming playback works.

### Seek with the timeline

- Click and drag-release are exact seeks; only the in-drag preview snaps to keyframes. Do not assert 5.0 s during the drag preview; expect 4.0 s or 6.0 s from the test clip's 2 s keyframe interval. Drag preview is throttled to 70 ms and requires at least 0.01 s of movement; a press with no movement is just a click (press = exact seek + play, release = exact seek).
- A click during paused playback starts playing; a click near EOF or while EOF-paused still seeks exact and resumes per handler logic. When paused, the landed position stays exactly at the target; after a click or release during playback the reported position keeps advancing, so tolerance windows are wider than for paused seeks.
- The timeline is disabled until a file is loaded (`HasFile` false): clicking it on the empty window does nothing. Range thumbnails are generated by a real FFmpeg call after a 300 ms debounce; wait for `Timeline.StripPath` to change (or `edit range strip ready:` in the log) before sampling, and allow up to ~15 s on busy machines; leaving edit mode cancels pending strip work.
- Zoom is a pure view transform: `i` / `o` cut points and export always use original-video time; resetting to 1× (or exiting the edit desk) restores the full strip. Keep the app window focused/visible for screenshots; `capture` uses `PrintWindow`, which does not depend on z-order, but libmpv's child window still needs an interactive desktop to render frames.

### Choose a preview quality tier

- Selftest deletes the clip's cached proxy for the requested tier (`_<height>p.mp4`) before running so every run performs a real FFmpeg encode; do not pre-seed the cache or expect `缓存` in these runs; other tiers' caches are left alone.
- `--proxy-height` accepts only `480`, `720`, `1080`; default is `720`. Check names and proxy-file details scale with the tier (`<tier>p 代理文件（H.264 High <height>）` where `<height>` is the effective height after clamping/evening). `defaultQuality` must stay `source` for selftest: any other value makes the clip start on a proxy and fails `默认原片播放，不自动生成代理` by design; restore `config.json` if you change it for a manual check.
- The proxy encodes only video + first audio track, tops out at the requested height (`scale=-2:<height>`, no upscaling), and converts 10-bit/HDR sources to 8-bit yuv420p; expect different sizes for H.264 and HEVC clips, do not hard-code a byte count. Effective proxy height is the requested height clamped to source height and rounded down to even; with 2160 p test clips 1080p/720p/480p mean heights exactly 1080/720/480.
- The ComboBox sits in a native-window (airspace) layout; popups are separate top-level windows. The progress/readiness text is displayed outside the video area on the toolbar or control row, never over the video. Proxy files go to the target root's `proxies/` directory and are keyed by content fingerprint + height, so renaming or moving the original still hits the same proxy. Proxy cache is not cleaned automatically; `cleanup` leaves it in place; deleting it is safe and only costs a re-encode next time.
- A proxy switch while playing is inherently timing-sensitive; tolerance in the state-preservation checks is ±0.5 s paused and ±1.2 s playing. A failed check under heavy load should be re-run and reported honestly, not loosened. The fallback scenario's failure is a missing ffmpeg executable, so the status bar reason reads `未找到 ffmpeg.exe`; do not assert a specific ffmpeg exit code there — the separate proxy generation paths cover real ffmpeg failures.

### Replay from the end of playback

- The selftest seeks to `duration - 0.65` and lets playback run to natural EOF (about 0.7 s); it then waits for UI state via `WaitUntilAsync` rather than assuming a fixed event order.
- Do not clear ended state on `paused=false`: mpv can deliver `eof-reached=true` before `pause=true`, and clearing there makes the UI fall back to「播放」with `IsEnded=false` (this was caught by the first run of this selftest).
- Second replay uses `TogglePlayPause()` directly (same handler as the「重播」button); the first replay uses a real in-window Space key event through `RaiseWindowKey`.
