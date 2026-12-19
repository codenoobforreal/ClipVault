# Configure app settings

The toolbar `设置` button opens the modal `应用设置` dialog, a separate top-level window that edits a copy of `config.json` (`AppConfig`). It covers playback defaults, the ←/→ seek step, edit-desk thumbnail/waveform toggles, keyframe window/thread/cache limits, a keyframe-cache clear button and custom tool paths. Saving writes the normalized values back to `config.json`; keyframe/cache/seek-step/thumbnail-waveform changes apply immediately, while default quality and tool paths take effect on the next launch.

## Sub-features

- SET-1 Open/save/cancel: `设置` opens the dialog over the main window (owner disabled while open); `保存` (or `Enter`) returns the normalized config copy, while `取消`, `Esc` or closing the window returns no result and leaves `config.json` untouched. After `保存` the status bar shows `设置已保存（关键帧/缓存/快进步长/剪辑台缩略图与声波开关立即生效；默认画质与工具路径下次启动生效）`; a failed write shows `设置已应用，但写入 config.json 失败（只读介质？）`.
- SET-2 Playback settings: `默认预览画质（下次启动生效）` (`source` / `1080p` / `720p` / `480p`), `←/→ 快进步长（秒）` (range constants in `AppConfig`, default 5, used by ←/→ immediately), and the edit-desk toggles `剪辑台显示缩略图条` / `剪辑台显示声波图` (`showThumbnails` / `showWaveform`, applied immediately and shared with the timeline zoom bar `ThumbToggle` / `WaveToggle`).
- SET-3 Keyframe parsing and cache limits: `播放头附近优先解析半径（±秒）`, `解析线程数`, `关键帧缓存` `条数上限` and `保留天数（按最近使用滚动过期）`; each label displays the legal range derived from the `AppConfig` `Min*`/`Max*` constants; saving applies capacity/TTL to the keyframe cache immediately (`AppServices.Keyframes.ApplySettings`).
- SET-4 Clear keyframe cache: `清理关键帧缓存` clears the cache immediately (even if the dialog is later cancelled) and updates the label to `当前缓存 N 条（已清理）`; a failure shows `清理缓存失败：<error>`.
- SET-5 Tool paths: `ffmpeg.exe`, `ffprobe.exe`, `libmpv-2.dll` text boxes (`ffmpegPath` / `ffprobePath` / `libmpvPath`); blank means resolve from `runtime/` or `PATH`; the new paths are used on the next launch.
- SET-6 Validation and persistence: integer fields reject non-integers in place with `…必须是整数` and keep the dialog open; out-of-range values are clamped to the allowed range and reflected in the box; `AppConfig.Normalize()` maps an unknown `defaultQuality` back to `source` and blank paths to `null`, fills missing fields with defaults, and `TrySave` writes camelCase JSON. The unit/integration coverage lives in `tests/ClipVault.Tests/Integration/Config/AppConfigTests.cs`.

## How to get to it (user POV)

- Click `设置` on the right side of the toolbar; the `应用设置` dialog opens over the main window.
- Change quality/seek step/thumbnail-waveform toggles/keyframe and cache limits/tool paths; click `保存` (or press `Enter`) to write `config.json`, or `取消`/`Esc` to close without changes.
- Click `清理关键帧缓存` to drop the cached keyframe lists immediately; the label shows the remaining count.
- Equivalent `config.json` edits before launch have the same effect; `src/ClipVault.Core/Config/AppConfig.cs` is the single source for fields, defaults and ranges.

## Driving it with control-clipvault

Preconditions: build target, `doctor` exits 0, interactive desktop, no other `ClipVault.exe` running.

- **Unscripted dialog.** The helper has no command to click `设置`, type into the dialog controls, press `Enter`/`Esc` or click `清理关键帧缓存`; opening and driving this dialog is manual pointer/keyboard input. Attempt the route with `launch` (the `设置` button is visible in the toolbar), then report it as `verified-unreachable` with the unmet prerequisite (no pointer/keyboard injection in the helper) unless it is driven by hand.
- **Scripted coverage of the underlying settings:** `dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug` runs `tests/ClipVault.Tests/Integration/Config/AppConfigTests.cs` (defaults, camelCase round-trip, range clamping/invalid quality, `TrySave`) and keyframe cache tests under `tests/ClipVault.Tests/Integration/Media/`. Live selftests observe persisted settings: the default `--selftest` checks ←/→ uses the 5 s step and volume writes `config.json`; `--scenario m4` flips `ShowThumbnails`/`ShowWaveform` in the timeline bar and asserts the `config.json` round-trip; `--scenario proxy-failure` / default check `defaultQuality=source` is read at startup.
- **`--phase1-validate`** covers real `SendInput` keyboard accelerators and ComboBox/Flyout behavior on the shell, not the settings dialog.

## Gotchas

- Ranges and defaults come only from `AppConfig` constants (`Min*`/`Max*`/`Default*`); the dialog labels derive from them, so do not copy numeric limits into verification docs.
- `默认预览画质` and tool paths are "next launch" settings; `←/→` step, thumbnail/waveform toggles, keyframe window/threads and cache capacity/TTL are applied to the running app on save.
- `清理关键帧缓存` acts immediately and is not undone by `取消`.
- `保存` sets values from the dialog's own copy; hidden fields such as `volumePercent`/`muted` keep their current runtime values because `ApplySettings` copies field by field.
- The dialog is modal over the owner HWND; if the owner handle is unavailable (`ShowAsync` gets zero) it returns no result and no settings change.
