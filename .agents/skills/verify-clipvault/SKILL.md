---
name: verify-clipvault
description: Drive and prove ClipVault, a Windows desktop GUI app (WinUI 3 + Windows App SDK 2.7 + libmpv + FFmpeg CLI) that opens videos, plays 4K originals in-app with hardware decoding, seeks by clicking or dragging a timeline, handles playback shortcuts, and generates 1080p, 720p, or 480p proxies on demand with failure fallback. Use when asked to verify playback, controls, timeline seek, proxy or quality switching, the green packaged build, or when fixing edit-desk/timeline/window-shell UI behavior (including WinUI XAML/data-template issues) and adding/adjusting automated or window-shell selftest checks, or when checking a WinUI / Windows App SDK upgrade. Launch the real app, run the built-in --selftest entry, capture window evidence, and inspect reports; use the test-layer map below to choose unit, windowless-flow or real-window checks.
---

# Verify ClipVault (M0)

ClipVault has no HTTP or CLI interface; its media library lives in `data/library.db` (SQLite) and is driven through the same window: the `打开视频` button, a startup argument, drag-drop, the `画质档位` ComboBox, the timeline bar, the play/pause button, Space, and ←/→. Scripted driving uses the app's own end-to-end selftest:

```
ClipVault.exe --selftest <video> --selftest-report <report.json>
    [--selftest-proxy-height 480|720|1080] [--selftest-proxy-failure]
```

It runs the real UI code paths (`OpenFileAsync`, ComboBox `SelectionChanged` -> `OnQualitySelectionChanged`, shortcut handlers wired to the window key handling (Root `PreviewKeyDown` / `KeyboardAccelerator`), the timeline handlers, proxy failure fallback) on a real WinUI 3 window with a real libmpv child HWND, real FFmpeg/FFprobe, real hardware decode, and writes a JSON report plus a process exit code. Scenario names are listed below; the helper asserts each scenario's expected check count (`ExpectedChecks` dictionary in `control_clipvault.cs`, keyed by scenario name) and fails the run on a mismatch, so a truncated or silently-extended scenario cannot pass; adding or removing a check in a selftest scenario requires updating that dictionary in the same change (all use isolated temporary databases/directories/caches, never the real library). GUI-only states (startup, media-library view, layout) are proven with window screenshots. Do not inject synthetic OS keyboard/mouse input into the shared desktop and do not move the cursor; the helper never does.

## Automated test layers

Choose the cheapest layer that can fail for the change under test:

- `tests/ClipVault.Tests/` (MSTest 4.5.2, by `TestCategory`): default `dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug` runs the hermetic fast suite (Unit + Integration; local fakes/DB/files, zero external dependencies, zero skips). `EndToEnd` wraps the windowless `Verification/` flows (`LibraryCore`, `Search`, `Backup`, `MediaProcess`, bulk import) and needs runtime tools + test clip; missing resources FAIL with a fix hint. The default runsettings excludes it, and a command-line `--filter` is AND-combined with that filter (not an override), so `--filter "TestCategory=EndToEnd"` selects zero tests: run EndToEnd with `--settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings`. Writable root is an isolated GUID temp dir via `CLIPVAULT_ROOT`; layer boundaries in `docs/test-architecture.md`.
- `--selftest*` on the WinUI shell: drives the real window (libmpv child HWND, Win2D timeline, dialogs, pickers via test seams) in-process; it is the only automated layer that exercises the window shell. There is no in-memory XAML headless test project after the WinUI 3 migration; do not add UI tests back to `ClipVault.Tests`.
- `--phase1-validate` (WinUI / Windows App SDK upgrade probe): run `ClipVault.exe --phase1-validate <outdir> [--video <clip>] [--only v1,v6]` on a built or packaged exe when upgrading WinUI / Windows App SDK, or when a change needs proof of platform-sensitive paths. It covers mpv under AOT, SQLite/XxHash64/Json source-gen, Win2D timeline draw performance, per-monitor DPI awareness, Flyout/ComboBox over the video child HWND, drag/picker construction, keyboard accelerator binding via real `SendInput`, and Unicode text input; it writes `<outdir>/phase1-validation.json` and exits non-zero on failure. The probe stays in the shipping app for upgrade regressions.
- `gate --full`: runs the fast MSTest suite and the explicit `EndToEnd` suite (zero-skip enforced via TRX counters and time budgets) plus real-window smoke scenarios `default`, `eof` and `proxy-failure` through this helper. The `library`, `m2`, `m3`, `m4`, `m5` window-shell flows stay release-time manual checks: their windowless logic runs in the EndToEnd suite, while their shells spawn external player processes or take longer and are less stable in the routine gate.
- Reading gate results from a background run: the task runner can mark a shell `failed` even when the process exited 0 (its status parsing misreads long redirected output). Judge the gate by the process exit code and the final `[gate] PASS wall=...` / `FAIL` line in the output, not by the background task's status label. To be certain, rerun with output redirected to a file and echo `$?` after the command.
- Waiting on long runs: never poll a background gate/pack/selftest with shell `sleep N; tail` loops. Bounded repo commands (gate --full ≈2 min, pack-zip --verify ≈5 min) fit the 10-minute foreground timeout: run them in the foreground with output redirected to a log and echo `$?`; if launched in the background, wait for the automatic completion notification/process exit and judge by exit code + final log line. `sleep` only idles, adds turns, and looks like stalling.

## Launch

Run everything from the repository root.

- **Dev target** (`--target dev`, default): build once, then run the Debug exe.
  ```
  dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug
  ```
  Exe: `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe`. Bundle root resolves upward to the repo root because `runtime/libmpv/` lives there; by default its writable root is also the repo root (`data/`, `proxies/`, `config.json`).
- **Packaged target** (`--target dist`): `dist/ClipVault/ClipVault.exe` (self-contained green directory). Bundle root is `dist/ClipVault/`; tools come from `dist/ClipVault/runtime/`. Rebuild with `dotnet run scripts/pack.cs` or the helper's `pack` command.
- **Ad-hoc bundle** (packaging/runtime experiments; the helper's `--target` only knows dev|dist): stage the candidate bundle under `.artifacts/verify-clipvault/<label>/ClipVault/` (copy the current package, then swap binaries inside the copy), set `CLIPVAULT_ROOT` to a fresh isolated dir, and drive `<bundle>/ClipVault.exe --selftest* --selftest-report <artifact>/report.json` directly — same ready/pass rules as above, evidence under `.artifacts/verify-clipvault/`. Validate candidates here first; only swap the canonical `runtime/ffmpeg/` or `runtime/libmpv/` binaries after the candidate is green **and** the user approves (overwriting them breaks dev + pack, they are git-ignored, and the sandbox may reject it).
- **Isolated writable root** (`--root <dir>` on doctor/selftest/capture/launch): the helper sets `CLIPVAULT_ROOT=<dir>` for the app and uses that dir for `config.json`, `data/clipvault.log`, and `proxies/`. Tools still resolve from the target's bundle root (`AppPaths.BundleRoot`). Use `--root .artifacts/verify-clipvault/roots/<label>` for fresh-profile runs, parallel-safe data, and proof that launch works from an empty data dir. Without `--root`, dev and dist share nothing with each other but concurrent runs of the same target would collide, so the helper still refuses to double-drive.
- **Linked worktree under a filesystem sandbox:** `worktree-add.cs --path .artifacts/worktree-*` keeps the worktree inside the writable repo, but the `runtime/ffmpeg` and `runtime/libmpv/win-x64` junctions it links can be redirected to inaccessible sandbox paths: selftests fail with `libmpv 初始化失败` and `check-repeated-mistakes` reports missing runtime paths. Replace those junctions with real copies of the main worktree's `runtime/ffmpeg/` and `runtime/libmpv/win-x64/libmpv-2.dll` inside the worktree before running gate/selftest (or point tool paths in an isolated root's `config.json` at the main checkout); assets are git-ignored, so `git status` stays clean. Run final release/verification evidence from the main checkout, or copy `.artifacts/` out before `worktree-remove.cs` (removing a worktree deletes its own `.artifacts/`).
- **WinUI shell XAML note:** in a `Window` (for example `MainWindow.xaml`) do not use `{x:Bind ..., Converter={StaticResource ...}}` inside a `DataTemplate` — the generated code calls `SetConverterLookupRoot(this)` and a `Window` is not a `FrameworkElement` (compile error CS1503); falling back to `{Binding}` triggers the WMC1510 AOT warning. Resolve theme-token brushes in code-behind on `Loaded`/`DataContextChanged` (`Tag="{x:Bind Slot, Mode=OneTime}"` + `Application.Current.Resources`) or move the template into a `UserControl`.
- **Ready means usable:**
  - selftest: the run itself is the lifecycle; it is usable only when the process exits 0 **and** `<artifact>/report.json` exists with `Passed: true` and every `Checks[].Passed` true.
  - GUI (`launch`): the helper waits for a visible top-level window titled `ClipVault · 媒体库与播放` **and** a fresh `mpv initialized:` or `library ready:` line in the target root's `data/clipvault.log`, then settles (2.5 s with a startup video so probe + first frame arrive, 0.5 s without). Starting without a video argument opens the media library view; `library ready: entries=N` reports its count. `launch` prints `launch: READY pid=... hwnd=...`.
- **Empty data dir is fine:** the app creates the root dir (if missing), `data/`, `proxies/`, `thumbs/`, `backups/` and a default `config.json` on startup (`AppPaths` / `AppConfig`). Do not pre-create them.
- **Teardown:** `capture` and `selftest` tear down themselves. `launch` keeps one recorded PID; stop it with `stop` or `cleanup`. Never kill by process name.

## Doctor

```
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor [--target dev|dist] [--root <dir>]
```

Read-only; exit 0 only if every check passes. Run it first whenever anything looks off. It prints one `[OK]`/`[WARN]`/`[FAIL]` line per check (exe freshness, tool resolution, config, root writability, test-clip shape, evidence dir); the detail is in the output, not repeated here. `WARN` lines do not fail the check but should be read (for example custom tool paths in `config.json` or a stale helper state file). With `--root`, a passing `root override` line shows the isolated root.

Troubleshooting: a dev selftest that fails across every scenario with a bare exit code like `2147516566`, empty stdout, and "You must install or update .NET to run this application" on stderr means the machine-global runtime (`C:\Program Files\dotnet` on Windows) does not cover the TFM in `ClipVault.Win.csproj`. Windows apphosts never fall back to a per-user SDK dir such as `~/.dotnet`; the self-contained dist target is unaffected. Fix: install the matching runtime/SDK machine-wide (merge alongside existing versions; xcopy of the user dir works), or set `DOTNET_ROOT` per process as a stopgap. Do not set `DOTNET_ROOT` persistently — it shadows the machine install for other apps.

## Drive

Helper (C# file-based app, Win32 via P/Invoke; never sends synthetic input). Commands, flags and defaults: `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- --help`.

- `selftest --scenario m5` defaults to 1000 synthetic entries; `--benchmark-count 10000` covers the large-batch duplicate-ingest regression.
- `capture` is one-shot launch+ready+screenshot+stop; `launch`/`screenshot`/`status`/`stop`/`cleanup` share `state.json`.
- OS shell association is a manual check, not an automated one: drive the system-player button through the `SystemOpenLauncherOverride` launcher seam (`SystemPlayer.Open(path, override, started)`) and assert the exact path plus status/feedback. Never call `SystemPlayer.Open` with a null launcher from a selftest or `Core.Verification`. A real `.mp4` ShellExecute on a clean machine can pop Windows Media Player's first-run dialog and return no `Process`; the repo checker enforces this boundary (rule 38).
- `pack` refuses while a launched instance is running; `bench` times cold start and working set on fresh isolated roots.
- Run `control_clipvault.cs` invocations sequentially: two parallel `dotnet run` processes of the same file-based script share a runfile build output and fail with `CS2012` (or invoke a prebuilt executable).
- Per-feature handles, check names, commands and known unscripted/scripted limits: `features/README.md` and the matching `features/*.md` recipe.
- Code-change gate: `scripts/gate.cs`（档位见 `AGENTS.md`）。

## Evidence

Everything goes under `.artifacts/verify-clipvault/` (git-ignored). Evidence survives every `control_clipvault cleanup`; removing a linked worktree deletes that worktree's own `.artifacts/`, so keep final evidence in the main checkout or copy it out first (see the linked-worktree note under Launch).

- **selftest** (`<name>/`): `command.txt`, `report.json` (`Passed`, `Checks[]` name/passed/detail, `Metrics`, `RelevantMpvLogs`), `stdout.txt` (the `[SELFTEST] PASS|FAIL | name | detail` lines), `stderr.txt`, `exitcode.txt`, `clipvault-log.txt` (only log lines appended during this run).
- **GUI**: `<out>.png` (whole window including title bar and video area) plus `<out>.log.txt` (log lines appended since this launch).
- **pack**: `.artifacts/verify-clipvault/pack/pack.log` and `pack.exit.txt`.
- **bench**: `.artifacts/verify-clipvault/bench/bench-<target>-<timestamp>.json` (`summary` medians + per-run `rows`).

Proof standards:

- Drive the real path: the selftest report must come from the exe under test, and its `VideoPath`, `LibmpvPath`, and metrics must point at the target/root being verified (`startup: root=...` for isolated runs; bundled `runtime/...` paths for dist).
- Baseline triage for real-window checks: when a check fails, rerun the same scenario on unmodified `main` with a fresh `--root` before calling it a regression. If baseline fails identically, report it as an environment limitation with both report paths; fix only failures introduced by the change under test.
- Release evidence is quoted from the final tree: re-run `gate --full` (and any cited selftest, for example M4) on the exact commit the release tag points to, and quote that run's numbers in `docs/releases/vX.Y.Z.md` — never copy numbers from an earlier gate run on a different tree. Quote only stable assertions (stage totals, pass/fail counts, check counts, scenario names); never quote run-dependent wall time, ready milliseconds, working-set/private memory or performance medians in release notes — they drift between runs and live in `.artifacts/gate-full-*.log` (`scripts/pack-zip.cs --check-note <file>` rejects them). If a tracked file changes after tagging (including `ExpectedChecks` sync in `control_clipvault.cs`), delete and re-create the tag locally while it is still unpushed (never rewrite a pushed tag), rerun `gate --full` and `pack-zip --verify`, then push.
- Require both the process exit code and `report.json` `Passed: true` with `Checks` all passing; the helper only exits 0 when both hold. A `RESULT PASS` stdout line without the JSON report is not proof.
- Snapshot evidence immediately: after each selftest action copy the message, range, index or selection into a local variable and build the check detail from that snapshot. Do not read mutable VM/Timeline fields (for example `EditMessage`, `StripStart`/`StripEnd`, selected segment) after later actions or resets in the same check — the assertion can still pass while the detail prints the next action's message or the reset viewport.
- Verify side effects alongside what is visible: proxy generation must be proven by the `<tier> 代理文件（H.264 High <height>）` and `代理与原片时长对齐` checks (ffprobe reads the file on disk at `metrics.proxy_path`, which must exist under the target root's `proxies/`); decode must be proven by `hwdec-current` being non-empty, not `no`, and not `sw*`; mpv errors by `mpv 运行日志无 error/fatal`.
- Fallback proof: `代理生成失败自动回退原片` must show `档位=原始`, `下拉选中=source`, `代理状态="代理生成失败，已回退原片"`, `状态栏="代理生成失败：..."`, `播放源=原片`, `播放源文件未变=True`, `代理文件=未生成`; `回退后原片继续播放且保持硬解` must show advancing position, 3840×2160 render, hardware decode.
- GUI proof: the PNG must show the ClipVault title bar, the loaded video frame, the time text, and the playback badge (`原片 · 3840×2160 · H.264 · D3D11VA 硬解`); state the check IDs/feature IDs with the artifact path.
- Known gaps and screenshot-capture limits: see `features/README.md`. A screenshot alone never proves playback progress; pair it with a selftest run or note that it is a single-frame snapshot.

## Cleanup

- `selftest` and `capture` always stop the instance they started (on failure too).
- `launch` -> `stop`/`cleanup` stops only `state.json`'s PID after checking it is `ClipVault.exe`; if the file is missing, re-running `cleanup` prints `no recorded instance`.
- Cleanup removes only scratch state (`state.json`). It never deletes `.artifacts/verify-clipvault/**` evidence. After cleanup, confirm the artifacts still exist, for example:
  ```
  ls .artifacts/verify-clipvault/<name>/report.json .artifacts/verify-clipvault/<name>/*.png
  ```
- Verification leaves cache/log side effects in the target app root: the clip's `proxies/<fingerprint>_<height>p.mp4` and lines in `data/clipvault.log`. With `--root`, those land in the isolated root dir instead (also under `.artifacts/verify-clipvault/roots/<label>/` when you follow the recipe). These roots are scratch cache/log, not evidence; leaving them is fine, deleting them forces a real re-encode next run, and `cleanup` does not remove them.
- Isolation: without `--root`, dev uses the repo's `data/` and `proxies/`, dist uses `dist/ClipVault/data` and `dist/ClipVault/proxies/`. With `--root`, the app writes only to that root while still loading bundled tools. The helper refuses to launch or selftest while any `ClipVault.exe` is already running. Do not drive an instance you did not start.

## Helper

`.agents/skills/verify-clipvault/scripts/control_clipvault.cs` implements every command and prints its flags; feature recipes and known gaps start at `features/README.md`.
