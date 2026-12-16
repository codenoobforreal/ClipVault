# Choose a preview quality tier

Quality selection lets a user keep playing the original by default, or pick a lower preview tier (`代理 1080p` / `代理 720p` / `代理 480p`) in the toolbar; choosing a tier with no cached proxy generates an H.264/AAC proxy on demand and switches to it while preserving playback position and paused state. Switching back to `原始（原片 · 硬解）` restores the original without losing position. If proxy generation fails, the app falls back to the original with a notice.

## Sub-features

- `quality-default-source` opening a file plays the original and starts no proxy job; no proxy file is created automatically.
- `quality-select-proxy` choosing a proxy tier (via the ComboBox selection path) generates `proxies/<fingerprint>_<height>p.mp4` on demand with progress text (`正在生成 720p 代理 N%`), then switches to it when ready (`720p 代理已就绪`); `--proxy-height` covers 1080p/720p/480p.
- `quality-preserve` switching original -> proxy and proxy -> original preserves the current position and the paused/playing state.
- `quality-file` the generated proxy is H.264, height equals the tier (480/720/1080, clamped to source height, even), and its duration matches the original within 0.35 s.
- `quality-playback` the proxy plays in-app and advances normally with hardware decode.
- `quality-switch-back` switching from a playing proxy back to the original restores original rendering size and hardware decode.
- `quality-config-default` `config.json` `defaultQuality` chooses the startup tier; verification requires `source` (other values are not scripted).
- `quality-fallback` a failed proxy generation falls back to the original, resets the ComboBox to `原始（原片 · 硬解）`, keeps the original playing, and shows the notice (scripted via `--scenario proxy-failure`).
- `quality-cancel` switching tier/source during generation cancels the old job (not scripted).

## How to get to it (user POV)

- With a video loaded, open the `画质档位` ComboBox in the toolbar next to `打开视频` and choose `原始（原片 · 硬解）`, `代理 1080p`, `代理 720p`, or `代理 480p`.
- Watch the amber status text to the right of the ComboBox for generation progress (for example `正在生成 720p 代理 42%`) or readiness (`720p 代理已就绪`).
- On failure the ComboBox goes back to `原始（原片 · 硬解）`, the amber text reads `代理生成失败，已回退原片`, and the status bar shows `代理生成失败：<reason>`.
- Edit `config.json` `defaultQuality` in the app root (`source` / `1080p` / `720p` / `480p`) before launch to change the startup tier.
- Select the proxy tier again later to reuse the cached proxy file under `proxies/`.

## Driving it with control-clipvault

Preconditions:

- `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for the chosen target, including `config ... defaultQuality=source` (add `--root <dir>` if isolating).
- `testdata/clip_4k_h264.mp4` and `testdata/clip_4k_hevc10.mp4` exist (both 3840×2160, so 480p/720p/1080p tiers are distinct from source).
- No other `ClipVault.exe` is running.

- **Original-first default, no automatic proxy.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264`. Check `默认原片播放，不自动生成代理` passes: detail shows `档位=原始（原片 · 硬解），播放源=原片，代理任务=无，720p 代理文件=未生成`; metrics `default_quality_key` is `source` and `auto_proxy_started` is `false`; `metrics.requested_proxy_height` is `720`.
- **On-demand 720p generation and state preservation.** In the same run, check `切到 720p 代理：按需生成并保持播放位置与暂停状态` passes: `选择 720p（经 ComboBox）→ 生成并切换总耗时 <ms> ms（代理生成 <ms> ms）；切换前 3.000s（暂停）→ 切换后 3.000s（pause=True）`; `metrics.proxy_gen_ms` and `metrics.proxy_switch_wait_ms` are recorded. The switch is triggered by setting `QualityBox.SelectedItem`, which raises the real ComboBox `SelectionChanged` -> `OnQualitySelectionChanged` path.
- **Proxy file side effects.** In the same run, check `720p 代理文件（H.264 High 720）` passes (height `720`, codec `h264`, size ~1.3 MB for the H.264 clip) and `代理与原片时长对齐` passes (duration difference `0.000s`, within 0.35 s). Confirm on disk: read `metrics.proxy_path` from `.artifacts/verify-clipvault/proxy-h264/report.json` and verify that file exists under the app root's `proxies/` (repo `proxies/` for dev without `--root`, `dist/ClipVault/proxies/` for dist, `<root>/proxies/` with `--root`). `metrics.effective_proxy_height` is `720`.
- **Proxy playback advances with hardware decode.** In the same run, check `代理播放推进` passes: position advances over ~1 s, detail shows `hwdec-current=d3d11va`, render `1280×720`, codec `H.264 / AVC ...`.
- **Switching back to the original while playing.** In the same run, check `播放中切回原片：保持位置与播放状态` passes (position before/after within 1.2 s and keeps playing) and `切回原片后恢复硬解` passes with render `3840×2160` and `hwdec-current=d3d11va`; metrics `back_pos_before_s`, `back_pos_after_s`, `back_hwdec_current`, `back_render_size` are populated.
- **1080p tier.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264-1080 --proxy-height 1080`. Exit code `0`, `20/20` checks pass; `切到 1080p 代理：按需生成并保持播放位置与暂停状态` passes; `1080p 代理文件（H.264 High 1080）` reports height `1080`, codec `h264`; `代理播放推进` shows render `1920×1080`; `metrics.proxy_path` is `..._1080p.mp4`.
- **480p tier.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-h264-480 --proxy-height 480`. Exit code `0`, `20/20` checks pass; `480p 代理文件（H.264 High 480）` reports height `480` (size ~640 KB for the H.264 clip); `代理播放推进` shows render `854×480`; `metrics.proxy_path` is `..._480p.mp4`.
- **Failure fallback.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_h264.mp4 --name proxy-fallback --scenario proxy-failure`. Exit code `0`, `6/6` checks pass (`metrics.selftest_mode` = `proxy-failure`): `代理生成失败自动回退原片` detail shows `选择 <tier>p（经 ComboBox，ffmpeg 指向不存在的路径）→ <ms> ms 后回退；档位=原始（原片 · 硬解），下拉选中=source，代理状态="代理生成失败，已回退原片"，状态栏="代理生成失败：未找到 ffmpeg.exe"，播放源=原片，播放源文件未变=True，代理文件=未生成`; `回退后原片继续播放且保持硬解` shows advancing position, render `3840×2160`, `hwdec-current=d3d11va`, `label=暂停`; `mpv 运行日志无 error/fatal` passes. The failure is injected only by pointing the proxy service at a non-existent ffmpeg executable path (process boundary); the fallback code path itself is real.
- **HEVC Main10 source proxies the same way.** Run `... control_clipvault.cs selftest --video testdata/clip_4k_hevc10.mp4 --name proxy-hevc10`. Exit code `0`, `20/20` checks pass; proxy check reports height `720`, codec `h264`, size ~840 KB, duration aligned.
- **Packaged target proxy location.** Run `... control_clipvault.cs selftest --target dist --video testdata/clip_4k_h264.mp4 --name proxy-dist`. Exit code `0`; `metrics.proxy_path` resolves under `dist\ClipVault\proxies\`, and `clipvault-log.txt` shows `proxy ready: ...\dist\ClipVault\proxies\..._720p.mp4`. With `--root <dir>` the proxy lands under `<root>\proxies\` while tools still come from `dist\ClipVault\runtime\`.
- **Unscripted entry points.** Opening/clicking inside the ComboBox popup with a pointer, cancelling an in-flight generation by switching tier/source, reusing an existing cached proxy without re-encoding, `defaultQuality` values other than `source`, and custom tool-path overrides are not scripted. Report them as unverified unless driven manually.

## Gotchas

- Selftest deletes the clip's cached proxy for the requested tier (`_<height>p.mp4`) before running so every run performs a real FFmpeg encode; do not pre-seed the cache or expect `缓存` in these runs. Other tiers' caches are left alone.
- `--proxy-height` accepts only `480`, `720`, `1080`; default is `720`. Check names and proxy-file details scale with the tier (`<tier>p 代理文件（H.264 High <height>）` where `<height>` is the effective height after clamping/evening).
- `defaultQuality` must stay `source` for selftest: any other value makes the clip start on a proxy and fails `默认原片播放，不自动生成代理` by design. Restore `config.json` if you change it for a manual check.
- The proxy encodes only video + first audio track, tops out at the requested height (`scale=-2:<height>`, no upscaling), and converts 10-bit/HDR sources to 8-bit yuv420p. Expect different sizes for H.264 and HEVC clips; do not hard-code a byte count.
- Effective proxy height is the requested height clamped to the source height and rounded down to even; with 2160 p test clips 1080p/720p/480p mean heights exactly 1080/720/480.
- The ComboBox sits in a native-window (airspace) layout; popups are separate top-level windows. The progress/readiness text is displayed outside the video area on the toolbar or control row, never over the video.
- Proxy files go to the target root's `proxies/` directory and are keyed by content fingerprint + height, so renaming or moving the original still hits the same proxy.
- Proxy cache is not cleaned automatically; `cleanup` leaves it in place. Deleting it is safe and only costs a re-encode next time.
- A proxy switch while playing is inherently timing-sensitive; tolerance in the state-preservation checks is ±0.5 s paused and ±1.2 s playing. A failed check under heavy load should be re-run and reported honestly, not loosened.
- The fallback scenario's failure is a missing ffmpeg executable, so the status bar reason reads `未找到 ffmpeg.exe`. Do not assert a specific ffmpeg exit code there; the separate proxy generation paths cover real ffmpeg failures.
