# Open a video and play it in-app

Open-and-play lets a user load a local video from a startup argument, the `打开视频` toolbar button, or drag-drop, then watch it inside the app in the embedded libmpv video area with hardware decoding, the FFprobe metadata summary, and a playback badge. The same window also carries the play/pause button and Space / ←/→ shortcuts, with the button label kept in sync with the playing/paused state.

## Sub-features

- `open-startup` opens the video path passed as the first positional argument (or any existing positional file).
- `open-dialog` opens the native `选择视频文件` picker from the `打开视频` button and loads the chosen file (not scripted).
- `open-drop` loads the first video file dropped onto the window (not scripted).
- `play-inapp` loads the clip and starts playing in the embedded libmpv child window; position advances during playback.
- `play-hwdec` decodes 4K H.264 and HEVC Main10 originals with hardware decode (`hwdec-current` is a hardware backend such as `d3d11va`) and renders 3840×2160.
- `play-info` shows the FFprobe metadata summary in the status bar (`MP4 · H.264 High · 3840×2160 · 30 fps · yuv420p · 13.3 Mbps · 19.0 MB · 音频 AAC 48 kHz 1 ch`) and the playback badge (`原片 · 3840×2160 · H.264 · D3D11VA 硬解`).
- `play-controls` toggles play/pause with the button or Space, seeks ±5 s with ←/→, restarts from 0 when Space is pressed at EOF, and keeps the button label (`暂停` while playing, `播放` while paused) in sync; Space/←/→ work even while the `画质档位` ComboBox has keyboard focus (scripted); clicking the button with a mouse is not scripted.
- `play-focus` after a video opens, keyboard focus lands on the timeline rather than the `打开视频` button (`打开后焦点落在时间轴而非「打开视频」按钮`: `打开后焦点=Timeline`, `OpenButton.AllowFocusOnInteraction=True`; `metrics.focus_after_open`, `open_button_allow_focus_on_interaction`), so Space/←/→ work immediately without tabbing.
- `play-volume` the right side of the control row carries monitoring volume shared with the edit desk (see `features/editing.md` EDIT-13): mute toggle (`MuteButton`, `M`) plus a 0–100 slider / `↑` `↓` in 5% steps and percentage text; writes mpv `volume`/`mute`, persists `volumePercent`/`muted` to `config.json` (debounced 400 ms) and never changes exported audio; check `监听音量（播放态）：↑/↓ 步进并写回 mpv、M 静音/取消、保存到 config.json`.
- `play-empty` shows the state when the `播放器` view is selected with no video loaded: disabled `播放`, time `--:-- / --:--`, status hint `点击「打开视频」或将视频文件拖入窗口`. Launching with no argument opens the `媒体库` view instead (see `features/library.md`); switch to `播放器` to reach this empty player state.
- `play-cursor` hovering the video area shows a normal arrow (or the cursor auto-hidden by mpv while playing), never the system busy spinner.

## How to get to it (user POV)

- Start `ClipVault.exe <video-path>` from a terminal, or drop a video file onto `ClipVault.exe`.
- Click the `打开视频` button in the top-left toolbar (`Ctrl+O` opens the same picker; binding is OS-level and not scripted by selftest), then choose a file in the `选择视频文件` dialog.
- Drag a video file from Explorer and drop it anywhere on the ClipVault window.
- Use the `播放`/`暂停` button in the control row, press Space to toggle playback, press ← or → to seek ∓5 s.
- Right side of the control row: mute toggle, volume slider and percentage text; `M` mutes, `↑`/`↓` step 5%; playback and the edit desk share the setting.

## Driving it with control-clipvault

Preconditions:

- `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target (add `--root <dir>` if isolating).
- `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4` exist and match doctor's validation.
- No other `ClipVault.exe` is running.

- **Open the 4K H.264 clip through the real app load path.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name open-play-h264`. Exit code `0`; `report.json` has `Passed: true` with all checks passing; check `libmpv 初始化` passes with the bundled libmpv path and its reported client API; check `原片加载` reports duration `12.000s` and `MP4 · H.264 High · 3840×2160 · 30 fps`.
- **Playback advances in-app.** In the same run, check `原片播放推进` passes with `1s 内 <p1>s → <p2>s，pause=False` where `p2` is more than `p1 + 0.35`; `metrics.source_advance_1s` is populated.
- **Focus lands on the timeline.** In the same run, check `打开后焦点落在时间轴而非「打开视频」按钮` passes: `打开后焦点=Timeline（期望 Timeline）；OpenButton.AllowFocusOnInteraction=True（期望 False，点击不抢焦点）`; `metrics.focus_after_open` and `open_button_allow_focus_on_interaction` are recorded.
- **Monitoring volume in playback.** In the same run, check `监听音量（播放态）：↑/↓ 步进并写回 mpv、M 静音/取消、保存到 config.json` passes: `初始=True`; `↓→95%` writes mpv volume 95 / slider 95 / text `95%`; `M` sets mpv mute `yes`; the test then restores 100 / unmuted and writes `config.json`.
- **4K render and hardware decode.** In the same run, `4K 原片渲染尺寸` reports `mpv 渲染 3840×2160`, and `4K 硬件解码` reports `hwdec-current=d3d11va` (non-empty, not `no`, not `sw*`) with an `[info] Using hardware decoding (...)` log line; `metrics.source_hwdec_current` and `metrics.source_drop_frames` are recorded; check `mpv 运行日志无 error/fatal` passes with 0 errors.
- **Playback does not parse keyframes.** In the same run, check `播放态不解析关键帧（仅剪辑台解析）` passes: `keyframeSession=无，Keyframes=0，KeyframesReady=False` (keyframes are parsed only after entering the edit desk; keyframe ticks are not rendered on the playback timeline even if a cached list exists).
- **Button label is synced while playing.** In the same run, check `空格暂停与按钮文案同步（焦点在画质下拉时仍生效）` passes: detail shows `播放中文案=暂停（期望 暂停）`, `焦点=QualityBox` (selftest focused the real quality ComboBox first), `焦点确为下拉=True`; after sending Space the detail shows `pause=True`, `vm.IsPaused=True`, `文案=播放（期望 播放）` and `位置 <t>s 保持不推进=True`. `metrics.play_pause_label_before_space` is `暂停`.
- **Space / ← / → work with the ComboBox focused.** In the same run: the Space check above proves Space while `QualityBox` focused; `←/→ 快捷键相对 seek ±5s` passes with `暂停于 <t>s；→ 目标 <t+5>s 落点 <...>s（暂停=True）；← 目标 <t>s 落点 <...>s（暂停=True）`; `空格恢复播放与按钮文案同步` passes with `pause=False`, `文案=暂停`, advancing position. `metrics.keyboard_test_focus`, `metrics.keyboard_seek_right_landed_s`, `metrics.keyboard_seek_left_landed_s`, `metrics.space_pause_ms`, `metrics.space_resume_ms` are recorded.
- **HEVC Main10 clip plays the same way.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name open-play-hevc10`. Exit code `0` and all checks pass for the 8.00 s HEVC clip, including the keyboard checks.
- **GUI proof of the opened state.** Run `... control_clipvault.cs capture --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/open-play-gui/opened.png --settle 1.5`. Command prints `capture: .artifacts/verify-clipvault/open-play-gui/opened.png (1200x760) title=ClipVault · 媒体库与播放` (the WxH is the actual window size; 1200x760 on the reference machine); the PNG shows the title bar, a rendered video frame, elapsed time text in `mm:ss.ff / 00:12.00` form, the next-action button label, the badge `原片 · 3840×2160 · H.264 · D3D11VA 硬解`, and the metadata summary (no keyframe tick marks: plain playback does not parse keyframes).
- **GUI proof of the empty player state.** Open the app, switch from the default `媒体库` view to `播放器` with no video loaded (manual step; not scripted), then capture. A no-argument `capture` instead shows the media library view (`入库视频…`, filter bar, `媒体库为空。` hint) — that is the real first-launch state, not an empty player. The empty player shows the title bar, disabled `播放` button, time `--:-- / --:--`, default tier `原始（原片 · 硬解）`, and status hint `点击「打开视频」或将视频文件拖入窗口`; report it as unverified if only `capture` was run.
- **Unscripted entry points.** The `打开视频` dialog, drag-drop, and real mouse clicks on the `播放`/`暂停` button have no helper command. An EOF Space restart is only reachable by manual interaction (the scripted Space checks run around the ~1.7 s position). Hovering the video area for `play-cursor` is also manual/pointer-driven; the log line `win mpv child enabled: ... ok=True` confirms the embedded child was re-enabled. If the task targets them, report `not verified: no scripted entry point` with the attempted path; do not substitute startup-argument or selftest results.

## Gotchas

- The startup video must be the first positional existing file; arguments starting with `--` are ignored, and a non-existent path falls through to the media library view.
- Space/←/→ are wired as window `KeyboardAccelerator`s and yield while text input is focused; if the label or pause state stops matching the detail, that is a regression of `MainViewModel.ApplyPlaybackState` / `MainWindow.ApplyPlaybackUi` or the shortcut handler.
- Keyboard checks call the same handlers wired to the `KeyboardAccelerator`s from the selftest, not OS key injection or Win32 focus. Real accelerator binding is covered by `--phase1-validate` (real `SendInput` injection); selftest does not exercise OS keyboard routing.
- Before any video is loaded, the native host area renders as a light-gray panel instead of black; that is real M0 host-window behavior, not a broken capture.
- Hardware decode depends on the GPU/driver: the dev machine uses `d3d11va`. A `no` or `sw*` `hwdec-current` fails `4K 硬件解码`; record the detail, do not weaken the assertion.
- An interactive unlocked desktop is required for the libmpv child window and `PrintWindow`; locked or service sessions cannot produce proof.
- The 4K HEVC clip has no audio track; do not assert audio metadata for it.
- A single screenshot only proves one frame; pair it with the selftest report when claiming playback works.
