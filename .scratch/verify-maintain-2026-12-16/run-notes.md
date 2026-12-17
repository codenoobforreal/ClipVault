# Maintain verification skill — run notes (2026-12-16)

Target: `.agents/skills/verify-clipvault/` (single candidate). Outcome: changed (doc drift only).

## Index hygiene
SKILL.md feature map (12 entries incl. README) == directory (11 features + README). No missing/extra/duplicate/dead entries.

## Features covered (11/11 source + live)
Source wave: 11 concurrent read-only subagents, one per feature file. All returned summaries. Live pass: coordinator-owned, doctor before each session, isolated `--root`, evidence verified after each.

| Feature | Scenario | Result | Artifact |
|---|---|---|---|
| open-play-video | default h264 | 20/20 | live-default-h264 |
| timeline-seek | default h264 (same run) | 20/20 | live-default-h264 |
| proxy-quality | default + proxy-failure + 480/1080 | 20/20, 6/6 | live-proxy-* |
| portable-package | dist doctor/selftest + pack | 13/13, 20/20, pack PASS | live-dist, pack |
| library | library | 23/23 | live-library |
| search-relocation | m2 | 22/22 | live-m2 |
| backup-restore | m3 | 11/11 | live-m3 |
| editing | m4 | 18/18 | live-m4 |
| import-benchmark | m5 dev + dist | 11/11 | live-m5, live-m5-dist |
| media-process | media | 15/15 | live-media |
| eof-playback | eof | 6/6 | live-eof |

Extra: HEVC default 20/20 (live-hevc); GUI screenshots with/without video (live-gui-playback.png, live-gui-library.png) prove title bar, video frame, time, badge. All reports/PNGs survived `cleanup`; no stray ClipVault.exe.

Doctor: dev 11/11 PASS; dist (no root) 12/12 PASS; dist (with root) 13/13 PASS.

## Confirmed drift (all fixed, all proven by source + live)
- Check counts: library 20->23, m4 17->18, media 11->15 (SKILL.md:15/53/74, feature docs). Live reports prove 23/18/15.
- Renamed method `OnQualitySelected` -> `OnQualitySelectionChanged` (SKILL.md:15/67, proxy-quality.md:34). Source: MainWindow.axaml.cs:687.
- First-launch state: no-arg opens media library view, not empty player (open-play-video.md). GUI capture proves it.
- Title string `M0 技术验证（...）` -> `ClipVault · 媒体库与播放` (open-play-video.md:37). GUI capture proves it.
- Stale UI seams: FilePickerOverride/FolderPickerOverride/ExportPathOverride/ImportPathOverride -> FakeLibraryWorkspaceUi.OnPick* / ILibraryWorkspaceUi seams; M3 confirm uses OnConfirm not ConfirmDialog.OpenedHook (which is M1-only). Source: FakeLibraryWorkspaceUi.cs:8-12.
- `SyncPausedUi` -> `MainViewModel.ApplyPlaybackState` / `MainWindow.ApplyPlaybackUi` (open-play-video.md:44).
- M5 `--benchmark-count 200/5000` advice fails: pagination hardcodes offsets 800/1000. Live proof: `--benchmark-count 200` -> 10/11, FAIL `大库分页与在线/丢失统计`. Corrected to "keep 1000".
- M5 ffprobe count: two timed ingest rounds, 40 real probes (doc said 20).
- media-process.md:46 claimed probe JSON parsing still duplicated; c458492 unified via ProbeSnapshot/FfprobeProbe. Corrected.
- eof-playback.md:29 "media 11/11" -> 15/15.
- portable-package.md had 2 literal `\n` sequences breaking markdown; fixed.

## Unreachable / unscripted (honestly, no drift)
File picker, drag-drop, real pointer clicks on button/ComboBox/timeline, config defaultQuality != source, custom tool paths, copying package to another machine, SmartScreen — documented as unscripted in SKILL.md:77 and features/README.md:36. Not driven; not claimed verified.

## Triage
- Doc drift: all above -> fixed in this PR.
- Harness gap: none. Harness drove every feature; no fix needed.
- Product gap: none. All app behavior PASS.

## Failed-drive handling
`--benchmark-count 200` intentionally failed to prove the drift. Doctor re-run after failure: PASS. Evidence kept at `.artifacts/verify-clipvault/live-m5-count200/`. No stray instance.

## Outcome
changed — one PR of doc-only corrections to `.agents/skills/verify-clipvault/`.
