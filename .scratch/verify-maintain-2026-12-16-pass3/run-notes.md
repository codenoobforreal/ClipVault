# Maintain verification skill — run notes (2026-12-16, pass #3, helper-based)

Target: `.agents/skills/verify-clipvault/`. Outcome: **clean** — all features covered with the Python helper after installing Python 3.14.11 to `C:\code\Python`. No drift, no harness gap, no product regression.

## Environment
- Python 3.14.11 installed to `C:\code\Python`; user PATH updated by installer.
- Each command refreshed PATH from Machine+User; `C:\code\Git\bin` prepended for helper `pack` (System32 `bash.exe` is the WSL stub).
- ffmpeg/ffprobe 9.0.2 resolved from `C:\applications\ffmpeg\bin` on PATH; libmpv at `runtime/libmpv/win-x64/libmpv-2.dll`.

## Doctor
- dev: PASS 11/11.
- dist: PASS 12/12; dist + isolated root: PASS 13/13.
- Final dev doctor after all drives: PASS 11/11; no stray `ClipVault.exe`.

## Selftest live pass (control_clipvault.py helper, isolated roots)
| Feature | Scenario | Result | Evidence |
|---|---|---|---|
| open-play-video / timeline-seek / proxy-quality | default h264 | 20/20 | live-default-h264 |
| open-play-video (HEVC) | default hevc10 | 20/20 | live-hevc |
| proxy-quality (failure fallback) | proxy-failure | 6/6 | live-proxy-failure |
| proxy-quality (1080/480 tiers) | default, 1080 / 480 | 20/20 each | live-proxy-1080, live-proxy-480 |
| library M1 | library | 23/23 | live-library |
| search-relocation M2 | m2 | 22/22 | live-m2 |
| backup-restore M3 | m3 | 11/11 | live-m3 |
| editing M4 | m4 | 18/18 | live-m4 |
| import-benchmark M5 | m5 | 11/11 | live-m5 |
| media-process | media | 15/15 | live-media |
| eof-playback | eof | 6/6 | live-eof |

## Portable package (portable-package.md)
- `pack`: PASS exit=0, `dist/ClipVault/runtime/VERSIONS.txt` present, required files/dirs validated.
- dist selftest default: 20/20 (bundled `dist/ClipVault/runtime/...` tools in startup log).
- dist selftest isolated root: 20/20 (tools bundled, data/proxies/log in isolated root).
- dist library: 23/23; dist m5: 11/11.
- dist GUI capture: title bar, video frame, time, badge rendered.

## GUI captures (helper)
- playback: title bar, 4K frame, `00:03.90 / 00:12.00`, badge `原片 · 3840×2160 · H.264 · D3D11VA 硬解`, metadata, keyframe ticks.
- library (fresh root): 媒体库 empty hint, filter bar, toolbar buttons, `匹配 0 条 · 在线 0 · 丢失 0`.
- edit desk (`--edit`): thumbnail strip, edit panel, 6 keyframes, default 0→12 s, 0 segments.
- EOF (`launch` + 13 s wait + `screenshot`): `重播` label, `00:12.00 / 00:12.00`, badge `... · 已播放完毕`.
- Teardown: `stop` + `cleanup`; evidence PNGs/logs kept.

## Guard
- `python scripts/check-repeated-mistakes.py` -> PASS (playback state owner, media process boundary, version-source, color-token, app-resource rules intact).

## Outcome
clean — nothing to ship; no PR. All environment gates from pass #2 are now closed and helper drove every feature.
