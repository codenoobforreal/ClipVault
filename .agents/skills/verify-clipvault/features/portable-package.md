# Run the green packaged build

The green build is the self-contained portable directory `dist/ClipVault/`: copy it anywhere and run `ClipVault.exe` with no installer and no registry/AppData writes. It is a WinUI 3 slim + NativeAOT exe bundling the Windows App SDK self-contained runtime, `runtime/ffmpeg/{ffmpeg.exe,ffprobe.exe}`, `runtime/libmpv/win-x64/libmpv-2.dll`, writable dirs, and `config.json`, and resolves tools from its own bundle directory first.

## Sub-features

- `pack-layout` `dist/ClipVault/` contains `ClipVault.exe`, `ClipVault.pri`, `e_sqlite3.dll`, the self-contained Windows App SDK runtime DLLs (no pdb, language resources limited to `zh-CN`/`en-us`), `runtime/ffmpeg/ffmpeg.exe`, `runtime/ffmpeg/ffprobe.exe`, `runtime/libmpv/win-x64/libmpv-2.dll`, `data/`, `proxies/`, `thumbs/`, `backups/`, `config.json`, `THIRD-PARTY-NOTICES.txt`, and `licenses/{GPL-3.0,LGPL-2.1}.txt`.
- `pack-selftest` the packaged exe passes the full selftest (all checks pass, including keyboard shortcuts pushed to the real ComboBox focus) using bundled tools, proving libmpv and FFmpeg resolve inside `dist/ClipVault`.
- `pack-root` the packaged app uses `dist/ClipVault` as its bundle/writable root by default: its log goes to `dist/ClipVault/data/clipvault.log` and proxies to `dist/ClipVault/proxies/`.
- `pack-gui` the packaged exe opens the ClipVault window and plays a 4K original in-app like the dev build.
- `pack-rebuild` the helper's `pack` command (or `dotnet run scripts/pack.cs`) rebuilds `dist/ClipVault/` from sources, writes `runtime/VERSIONS.txt` (app/FFmpeg/FFprobe/libmpv/SQLite versions and SHA-256) and fails if a required file or writable dir is missing.
- `pack-copy` the package folder can be copied elsewhere and run from the copy; with `CLIPVAULT_ROOT` redirected, bundled tools resolve to the copy's own `runtime/` and the run does not write to the copy's `data/` (a copy made from a freshly packed dist keeps an empty `data/`; a copy of a used dist carries its prior `data/` bytes unchanged).
- `pack-isolated-root` `--root <dir>` (sets `CLIPVAULT_ROOT`) moves `config.json`, log, and proxies to that dir while tools still resolve from the packaged `dist/ClipVault/runtime/`.
- `pack-override` `config.json` in the package root can override `ffmpegPath` / `ffprobePath` / `libmpvPath` / `defaultQuality` (not scripted beyond default `source`).

## How to get to it (user POV)

- Copy the `dist/ClipVault` folder to a machine and double-click `ClipVault.exe`, or run `ClipVault.exe <video-path>` from a terminal.
- From the repo, rebuild the folder with `dotnet run scripts/pack.cs` (optional env: `CONFIG=Release|Debug`, `FFMPEG_DIR=<dir>`, `LIBMPV_DLL=<path>`).
- Set `CLIPVAULT_ROOT=<dir>` (or use the helper's `--root`) to keep data/proxies/log outside the install folder.
- Inspect `dist/ClipVault/data/clipvault.log` and `dist/ClipVault/config.json` when troubleshooting the package.

## Driving it with control-clipvault

Preconditions:

- `dist/ClipVault/ClipVault.exe` exists (if missing, run `... control_clipvault.cs pack` or report the blocker).
- `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor` exits 0 for dev target (test data and clips live in the repo).
- `dist/ClipVault/config.json` has `"defaultQuality": "source"` and no custom tool-path overrides.
- No other `ClipVault.exe` is running.

- **Package layout and tool resolution.** Run `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor --target dist`. Exit code `0`; output confirms `exe: dist/ClipVault/ClipVault.exe ... bundle root=dist/ClipVault`, `libmpv: ...\dist\ClipVault\runtime\libmpv\win-x64\libmpv-2.dll`, `ffmpeg: ...\dist\ClipVault\runtime\ffmpeg\ffmpeg.exe`, `ffprobe: ...\dist\ClipVault\runtime\ffmpeg\ffprobe.exe`, `config: dist/ClipVault/config.json defaultQuality=source`, and `app root: dist/ClipVault writable (...)`; the `git` line records HEAD and whether the tree is dirty.
- **Packaged selftest with bundled tools.** Run `... control_clipvault.cs selftest --target dist --video testdata/clip_4k_h264.mp4 --name package-h264`. Exit code `0` and all checks pass; `.artifacts/verify-clipvault/package-h264/report.json` records `LibmpvPath` under `dist\ClipVault\runtime\libmpv\win-x64\`; `clipvault-log.txt` starts with a `startup: root=C:\project\clipvault\dist\ClipVault; ffmpeg=...\dist\ClipVault\runtime\ffmpeg\ffmpeg.exe; ffprobe=...\dist\ClipVault\runtime\ffmpeg\ffprobe.exe; libmpv=...\dist\ClipVault\runtime\libmpv\win-x64\libmpv-2.dll` line; `metrics.proxy_path` is under `dist\ClipVault\proxies\`.
- **HEVC clip in the package.** Run `... control_clipvault.cs selftest --target dist --video testdata/clip_4k_hevc10.mp4 --name package-hevc10`. Exit code `0` and all checks pass with the same bundled-tool paths.
- **Packaged GUI proof.** Run `... control_clipvault.cs capture --target dist --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/package-gui/opened.png --settle 1.5`. Prints `capture: .artifacts/verify-clipvault/package-gui/opened.png (1200x760) title=ClipVault · 媒体库与播放` (the WxH is the actual window size; 1200x760 on the reference machine); PNG shows the title bar, 4K video frame, time text, and badge `原片 · 3840×2160 · H.264 · D3D11VA 硬解`; `opened.log.txt` shows `startup: root=C:\project\clipvault\dist\ClipVault` with bundled tool paths; `stopped pid=...` confirms teardown.
- **Rebuild the package.** Run `... control_clipvault.cs pack`. Exit code `0`; prints `pack: PASS exit=0 wall=<s>s exe=present log=.artifacts/verify-clipvault/pack/pack.log`; `pack.log` ends with `[pack] done. size:` plus the app/runtime size breakdown; `dist/ClipVault/ClipVault.exe` mtime is refreshed. Re-run doctor/selftest after rebuilding to prove the new binaries.
- **Copied package run (M5):** copy `dist/ClipVault` to `.artifacts/verify-clipvault/portable-copy-m5` and run its `ClipVault.exe --selftest-m5 <abs video> --selftest-report <abs artifact json, e.g. .artifacts/verify-clipvault/m5-copy/report.json>` with `CLIPVAULT_ROOT` pointing at an isolated root (use absolute paths for the video, report and root; do not write the report into `testdata/`, which is tracked). Expect `selftest: PASS`; report `Metrics.ffmpeg_path`/`ffprobe_path` point under the copied folder's `runtime/ffmpeg/`, and the run does not write to the copy's `data/` (empty when the copy came from a freshly packed dist; a copy of a used dist keeps its prior `data/` bytes unchanged).
- **Isolated writable root with bundled tools.** Run `... control_clipvault.cs doctor --target dist --root .artifacts/verify-clipvault/roots/iso-dist` (expects `root override: CLIPVAULT_ROOT -> ...` and tools still under `dist\ClipVault\runtime\`), then `... control_clipvault.cs selftest --target dist --root .artifacts/verify-clipvault/roots/iso-dist --video testdata/clip_4k_h264.mp4 --name package-iso`. Exit code `0` and all checks pass; `clipvault-log.txt` shows `startup: root=C:\project\clipvault\.artifacts\verify-clipvault\roots\iso-dist; ffmpeg=...\dist\ClipVault\runtime\ffmpeg\ffmpeg.exe; ...`; `metrics.proxy_path` is under the isolated root's `proxies\`; the isolated root gains `config.json`, `data\`, `proxies\`.
- **Unscripted paths.** Copying the folder to another machine/directory, `config.json` overrides, and Windows SmartScreen/first-run prompts are not driven by the helper. Report them as unverified if the task requires them.

## Gotchas

- `dist/` is git-ignored and may be stale relative to sources. `doctor --target dist` prints `git HEAD` and `(dirty tree; dist may not match sources)` when there are local changes; if code changed since packaging, run `pack` first or state that only the older package was verified. Never claim a source change is proven by a stale `dist` run.
- By default the packaged app writes `data/clipvault.log` and `proxies/` inside `dist/ClipVault/`, not the repo root. With `--root` it writes under that root instead while tools still come from `dist/ClipVault/runtime/`. Evidence always goes to `.artifacts/verify-clipvault/`.
- Do not move `ClipVault.exe` out of its folder; self-contained runtime DLLs sit beside it. The bundle root is found by walking up from the exe to `runtime/libmpv`.
- `scripts/pack.cs` requires `ffmpeg.exe` and `ffprobe.exe` via `FFMPEG_DIR` or `PATH`, and a `libmpv-2.dll` via `LIBMPV_DLL` or `runtime/libmpv/win-x64/libmpv-2.dll`; it deletes and recreates `dist/ClipVault` (publishes with `PublishAot`, strips pdb and non-`zh-CN`/`en-us` language dirs, rejects onnxruntime/DirectML, copies ~218 MB ffmpeg binaries and ~114 MB libmpv) and refuses to run through the helper while a launched instance is alive.
- Running the packaged selftest writes/overwrites the requested tier's proxy under the root's `proxies/`; that is cache, not evidence; leaving it is fine.
- Isolated root dirs (`.artifacts/verify-clipvault/roots/...`) are scratch cache/log/config, not evidence; `cleanup` does not delete them.
- Only Windows 10 x64 was validated here (with `d3d11va` hardware decode); macOS packaging/`VideoToolbox` is future work, not verifiable with this helper.
