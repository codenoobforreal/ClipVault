# Verify the media process module

ClipVault runs every FFmpeg / FFprobe call through one module (`src/ClipVault.Core/Media/MediaProcess.cs`). Its external seam is `IMediaProcess.RunAsync(exePath, args, expectedDurationSeconds, onProgress, ct)`; the production adapter (`SystemMediaProcess`) spawns real tools and parses `-progress pipe:1` output, while a fake adapter in the fast integration tests scripts stdout, progress, exit codes, and output files. `MediaTempFile.Beside(target)` owns unique `.part-<guid>` temp naming, atomic `Commit()` and `Dispose()` cleanup; `MediaFiles` owns usable-size checks and deletion.

## Sub-features

- MP-1 Real adapter: runs ffmpeg with `-progress pipe:1`, reports fractions in `0..0.999` with step ≥ 0.005, captures stdout/stderr and OutSeconds/Speed, and returns exit code.
- MP-2 Error contract: non-zero exit returns a result; `MediaProcessResult.EnsureSuccess()` throws `"{tool} 失败（退出码 X）：{stderr 尾部}"` with the tail truncated to 400 characters; progress callback exceptions are swallowed.
- MP-3 Cancellation: cancelling the token kills the process tree, throws `OperationCanceledException`, and lets callers' `using MediaTempFile` delete the partial output.
- MP-4 Atomic output: `MediaTempFile.Beside(target)` creates `<stem>.part-<guid><ext>` in the target directory, `Commit()` moves it over the target, `Dispose()` deletes uncommitted temp files.
- MP-5 Caller seams: `MediaProbe.ProbeAsync`, `ClipProbe.ProbeAsync`, `KeyframeService.GetKeyframesAsync`, `ThumbnailService.EnsureStripAsync`, and `EditService.ExportSegmentsAsync` accept an optional `IMediaProcess`; `ProxyService` accepts it in the constructor; `KeyframeService.Parse` is a pure stdout parser.
- MP-6 Fake-adapter coverage (always-run fast suite: `tests/ClipVault.Tests/Integration/Media/*`): probe JSON → MediaInfo/ClipTechInfo, keyframe CSV parsing, proxy args/progress/atomic commit/cache hit/failure/cancel cleanup, thumbnail filter/commit/cache hit, edit single-cut using fake ffmpeg + fake ffprobe, unified probe parse, `MediaTempFile`/`MediaFiles` boundaries.
- MP-7 Playback source machine coverage (fake player + fake proxy in `Integration/Playback/PlaybackSourceMachineTests.cs` / `PlaybackSourceMachineProxyTests.cs`): on-demand proxy generation/switch with position+pause restore and switch-back, proxy generation failure rolls quality back to source, proxy load failure falls back to original and resumes loader state.

## How to get to it (user POV)

This is an internal module checked through the app's selftest entry; users see it through playback, proxy generation, thumbnails, and edit export:

- Run `ClipVault.exe --selftest-media <video> --selftest-report <json>` (or the helper `selftest --scenario media`).
- Real adapter checks exercise a tiny lavfi encode, a missing-input ffmpeg failure, and cancelling a 1080p 60 s encode.
- Fake adapter checks live in the default fast `dotnet test` suite and never launch ffmpeg/ffprobe; `--selftest-media` only runs the three real-adapter checks. Default `dotnet test` excludes `TestCategory=EndToEnd`; run the real-media flows explicitly with `--settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings` (missing tools fail with a fix hint, never skip).

## Driving it with control-clipvault

Preconditions: build the target (`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`), test clips exist, no other `ClipVault.exe` running, interactive desktop, FFmpeg/FFprobe resolvable for the three real-adapter checks.

- **Dev media selftest:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name media-process-dev --root .artifacts/verify-clipvault/roots/media-dev --scenario media
  ```
  Expect `selftest: PASS`; report `Metrics.selftest_mode == "media"`, `real_progress_events > 0`, `real_failure_exit_code != 0`, `real_cancel_ms`.
- **Packaged media selftest:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name media-process-dist --root .artifacts/verify-clipvault/roots/media-dist2 --scenario media
  ```
  Expect `selftest: PASS` and report `ffmpeg_path` under `dist/ClipVault/runtime/ffmpeg/` when applicable.
- **Regressions:** rerun default `--selftest`, `--scenario proxy-failure`, `--scenario library`, `--scenario m2`, `--scenario m3`, `--scenario m4`, and `--scenario m5` (dev and dist); each expects `selftest: PASS`.

## Gotchas

- The 3 real-adapter checks need a working ffmpeg (`_tools.FfmpegPath`); all fake-adapter, unified probe parse and playback-source checks run in the default fast `dotnet test` suite without launching real media tools.
- The media selftest writes unique proxy/thumbnail fingerprints under the target root's `proxies/` and `thumbs/` and deletes them plus its temp directory in `finally`; use `--root` to keep the repo root clean.
- `ProxyService`/`ThumbnailService` pre-check that the exe path exists before calling the injected runner; tests pass the real resolved path and let the fake intercept.
- Error wording changed from `ffmpeg 退出码 X：…` to `ffmpeg 失败（退出码 X）：…` with a uniform 400-character stderr tail; thumbnail errors are wrapped with `缩略图条生成失败：`.
- `-progress pipe:1 -nostats` is still supplied by callers in their argument lists; the module parses stdout lines (`out_time_us`/`out_time_ms`/`speed`) and reports fractions up to 0.999; callers report final 1 after commit.
- MediaProbe/ClipProbe ffprobe JSON parsing is unified through `ProbeSnapshot` / `FfprobeProbe` (`src/ClipVault.Core/Media/ProbeSnapshot.cs`); `--selftest-media` only runs the three real-adapter checks, while the shared parse is exercised by `tests/ClipVault.Tests/Integration/Media/MediaProbeTests.cs` in the fast suite. Do not describe the two callers as still duplicating parse logic or claim a unified-parse check in `--selftest-media`.
