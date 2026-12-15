# Replay from the end of playback

ClipVault's embedded libmpv uses `keep-open=yes` and `keep-open-pause=yes`, so playback stops and pauses on the last frame at EOF. The app exposes this as an explicit ended state instead of a silent pause: the play button becomes「重播」, the badge appends「已播放完毕」, the time display snaps to the full duration (`00:12.00 / 00:12.00`), and clicking the button or pressing Space seeks to 0 and resumes playback. End-state clearing ignores mpv's `eof-reached`/`pause` event ordering; ended state is cleared only by eof=false, an explicit replay, a seek away from the end, or loading/changing source.

## Sub-features

- EOF-1 `EofChanged` subscription sets `IsEnded`, snaps progress/time to duration, and shows button「重播」plus badge「已播放完毕」.
- EOF-2 `TogglePlayPause`/Space at end (detected via `EofReached`, `IsEnded`, or near-duration position) seeks 0, clears ended state, resumes and advances.
- EOF-3 Timeline click/drag scrub and ←/→ relative seek away from the end clear ended state immediately; new loads and source switches reset/recompute it.
- EOF-4 Progress ignores the stale final `time-pos` (11.99) while ended at EOF.

## How to get to it (user POV)

- Open or drag a video and let it play to the end: last frame stays, button says「重播」, badge has「已播放完毕」, time shows total duration.
- Click「重播」or press Space: playback restarts from 00:00 and the button returns to「暂停」.
- Click/drag timeline or use ←/→ from the end: seek leaves the end and ended state clears.

## Driving it with control-clipvault

Preconditions: build target, test clip exists, no other `ClipVault.exe` running, interactive desktop.

- **EOF self-test (6 checks, isolated root):**
  ```
  python .agents/skills/verify-clipvault/scripts/control_clipvault.py selftest --video testdata/clip_4k_h264.mp4 --name eof-selftest-dev --scenario eof --root .artifacts/verify-clipvault/roots/eof-verify
  ```
  Expect `selftest: PASS checks=6/6`; report `Metrics.selftest_mode == "eof"` with `eof_label == "重播"`, `eof_badge` containing「已播放完毕」, `eof_display_position_s == 12`.
- **Packaged EOF:** add `--target dist`; expect 6/6.
- **Live UI capture:** launch with `--video testdata/clip_4k_h264.mp4 --root ...`, wait ≥13 s, screenshot; expect「重播」+ `00:12.00 / 00:12.00` + badge「已播放完毕」.
- **Regressions:** default `--selftest` (20/20), `--scenario proxy-failure` (6/6), M1 23/23, M2 22/22, M3 11/11, M4 18/18, M5 11/11, media 11/11 on dev and dist.

## Gotchas

- The selftest seeks to `duration - 0.65` and lets playback run to natural EOF (about 0.7 s); it then waits for UI state via `WaitUntilAsync` rather than assuming a fixed event order.
- Do not clear ended state on `paused=false`: mpv can deliver `eof-reached=true` before `pause=true`, and clearing there makes the UI fall back to「播放」with `IsEnded=false` (this was caught by the first run of this selftest).
- Second replay uses `TogglePlayPause()` directly (same handler as the「重播」button); the first replay uses a real in-window Space key event through `RaiseWindowKey`.
