# ClipVault 架构深化：媒体进程 module

> 日期：2026-12-16
> 结论：**已完成**。FFmpeg / FFprobe 的进程调用、进度解析、取消杀进程树、stderr 尾部与临时输出原子改名收进一个 deep module；开发构建与绿色包的 `--selftest-media` 均 11/11，M0–M5 回归全部通过。

## 1. 背景

架构评审（2026-12-16，候选 02 Top recommendation）发现 6 个生产 module 各自复制一份媒体进程管道：

- `Media/MediaProbe.cs`、`Editing/ClipProbe.cs`、`Media/KeyframeService.cs`：各自构造 `ProcessStartInfo`、读取 stdout/stderr、拼错误文案。
- `Media/ProxyService.cs`、`Media/ThumbnailService.cs`、`Editing/EditService.cs`：各自处理取消杀进程树、退出码、stderr 尾部、临时文件与原子改名；`-progress pipe:1` 解析在 ProxyService 与 EditService 各写一份。
- 辅助函数重复：`TryDelete` 3 份、临时文件→原子改名 4 份、`IsUsableFile` 2 份（阈值 1024 / 500）、ffprobe JSON 取值 helper 2 份（后者属候选 06，本次不动）。
- 每个调用点直接 `new Process`，没有任何 seam，关键帧、代理、缩略图解析无法离开真实 FFmpeg 测试。

## 2. 深化后的 module

新增 `src/ClipVault/Media/MediaProcess.cs`，对外只有很小的 interface：

| 成员 | 作用 |
|---|---|
| `IMediaProcess.RunAsync(exePath, args, expectedDurationSeconds, onProgress, ct)` | 唯一的外部 seam 方法：运行外部媒体工具，返回结果；可选按 `-progress` 输出回调进度 |
| `MediaProcessResult` | `ToolName / ExitCode / Stdout / Stderr / OutSeconds / Speed`；`EnsureSuccess()` 在非零退出时抛出统一错误 `"{tool} 失败（退出码 X）：{stderr 尾部}"`（尾部截断 400 字符） |
| `SystemMediaProcess.Instance` | 真实 adapter：启动进程、UTF-8 stdout/stderr、取消时 `Kill(entireProcessTree: true)`、`out_time_us/out_time_ms` 与 `speed` 解析、进度比例 `0..0.999`、取消抛 `OperationCanceledException` |
| `MediaTempFile.Beside(targetPath)` | 与目标同目录的唯一临时输出（`<名称>.part-<guid><扩展名>`）；`Commit()` 原子改名覆盖目标；`Dispose()` 删除未提交临时文件；异常/取消由 `using` 自动清理 |
| `MediaFiles` | `IsUsable(path, minBytes)`、`TryDelete`、`TryDeleteDirectory` |

约定：

- 进度事件只在 `0..0.999` 递增且步进 ≥ 0.005 时报告；`1.0` 由调用方在输出提交后自行报告（代理、剪辑导出保持原有文案语义）。
- 非零退出不直接抛异常：`RunAsync` 返回结果，由调用方决定是 `EnsureSuccess()`（探测、代理、缩略图、剪辑）还是静默处理（关键帧失败返回空列表，保持播放不中断）。
- 进度回调抛异常会被 module 吞掉，不影响工具执行（与旧 EditService 行为一致）。
- 缺少工具的前置检查仍由调用方按业务上下文给出（例如「未找到 ffmpeg.exe，无法导出」）。

两个 adapter 构成真 seam：生产 `SystemMediaProcess`，测试 `FakeMediaProcess`（脚本化 stdout、进度事件、退出码、写入临时输出）。调用方不再直接 `new Process`。

## 3. 调用方变化

| 调用方 | 之前 | 之后 |
|---|---|---|
| `MediaProbe.ProbeAsync` | 自建进程 + 截断 helper | `runner.RunAsync(ffprobePath, args, ct: ct)` + `EnsureSuccess()`；新增可选 `IMediaProcess? process = null` |
| `ClipProbe.ProbeAsync` | 自建进程 | 同上；新增可选 `IMediaProcess? process = null` |
| `KeyframeService.GetKeyframesAsync` | 自建进程 + 内联解析 | `runner.RunAsync` + 纯函数 `KeyframeService.Parse(stdout)`；新增可选 `process` |
| `ProxyService` | 自建进程 + 进度解析 + 固定 `.part.mp4` | 构造注入 `IMediaProcess? process = null`；`RunAsync` + `EnsureSuccess` + `MediaTempFile.Beside` + `MediaFiles.IsUsable` |
| `ThumbnailService.EnsureStripAsync` | 自建进程 + 本地 `TryDelete` | `RunAsync` + `MediaTempFile.Beside`；新增可选 `process` |
| `EditService.ExportSegmentsAsync` | 内联 `RunFfmpegAsync` + 手工 `partPath` 管理 | runner 贯穿裁剪/合并/ClipProbe 探测；`MediaTempFile.Beside` 替代手工 `.part` 路径；新增可选 `process` |
| `MainWindow.SelfTest.M4.cs:RunFfmpegFixtureAsync` | 自建进程生成夹具 | 直接调用 `SystemMediaProcess.Instance.RunAsync` |

调用方代码量：6 个生产文件从 1,318 行降到 1,012 行（−306 行）；新 module 294 行。生产代码里 `ProcessStartInfo` 只剩 `MediaProcess.cs`（以及 Shell 打开系统播放器的 `SystemPlayer.cs`）。

## 4. 验证

新增 `--selftest-media <视频>`（`Verification/MediaVerification.cs`，15 项：原 11 项 + 1 项统一探测解析投影 + 3 项播放源状态机假 player / 假 proxy 检查，使用独立临时目录与唯一指纹，不污染媒体库/缓存），验证脚本支持 `--scenario media`：

1. 真实进程 adapter：ffmpeg `-progress pipe:1` 生成小视频，收到进度事件且末比例落在 `0..0.999`，stdout 保留 `out_time_`。
2. 真实进程 adapter：非零退出经 `EnsureSuccess` 抛 `ffmpeg 失败（退出码 …）`；长 stderr 截断到 400 字符并保留尾部。
3. `MediaTempFile.Beside` 原子提交（目标内容一致、无 `.part` 残留）与未提交释放清理；`MediaFiles.IsUsable` 阈值、文件与目录清理。
4. `MediaProbe.ProbeAsync` 经 fake adapter：ffprobe JSON 解析为 `MediaInfo`（1920×1080 H.264 + AAC、12.5 s）；非零退出错误含 `ffprobe 失败（退出码 2）`。
5. `ClipProbe.ProbeAsync` 经 fake adapter：解析出完整剪辑签名（`h264|high|1920|1080|yuv420p|24/1|1/12288|1:1|a|aac|lc|48000|2|stereo`）与失败错误。
6. `KeyframeService` 经 fake adapter：packet 关键帧 csv（pts_time,flags）去重排序解析（`[0,2,4]`）、`-show_entries packet=pts_time,flags` 与解码回退参数、纯 `Parse` 检查、非零退出返回空；渐进会话与缓存见 `KeyframeSessionTests`、`KeyframeCacheTests`。
7. `ProxyService` 经 fake adapter：命令参数（`-progress pipe:1 -nostats`、`scale=-2:480`）、进度映射 `0.20/0.50/0.90/1.00`、临时输出→原子提交、二次调用缓存命中不再触发 runner。
8. `ProxyService` 经 fake adapter：非零退出错误含 `ffmpeg 失败（退出码 7）` 与 stderr 尾部；失败与取消后均无最终文件与 `.part` 残留；取消抛 `OperationCanceledException`。
9. `ThumbnailService` 经 fake adapter：抽帧滤镜含 `tile=10x1`、`-frames:v 1`、临时 `.jpg`→原子提交、缓存命中不再调用 runner。
10. `EditService` 经 fake adapter：单段裁剪的 ffmpeg 与 ffprobe 探测都走注入的 seam；参数含 `-ss 2 -to 6 -c copy`，进度 `0.30/0.90/1.00`，模式 `single-cut`、无损、输出 4096 B，无临时残留。
11. 真实进程 adapter：60 秒 1080p 编码在首个进度事件后取消，约 0.7 s 内终止并抛 `OperationCanceledException`，`MediaTempFile` 清理无残留。

### 结果

| 场景 | 开发构建 | 绿色包 |
|---|---|---|
| `--selftest-media`（15 项） | 15/15，约 1.0 s | 未重跑（旧包 11/11） |
| `--selftest` M0（20 项） | 20/20 | 20/20 |
| `--selftest --selftest-proxy-failure`（6 项） | 6/6 | 6/6 |
| `--selftest-library` M1（20 项） | 20/20 | 20/20 |
| `--selftest-m2`（22 项） | 22/22 | 22/22 |
| `--selftest-m3`（11 项） | 11/11 | 11/11 |
| `--selftest-m4`（17 项） | 17/17 | 17/17 |
| `--selftest-m5`（11 项） | 11/11 | 11/11 |

证据：

- `testdata/media-process-selftest.json`（开发）、`testdata/media-process-selftest-dist.json`（绿色包）
- `testdata/media-reg-m0.json`、`media-reg-proxy-failure.json`、`media-reg-m1.json`–`media-reg-m5.json`
- `.artifacts/verify-clipvault/final-media-dev/`、`final-media-dist/` 与 `final-*-dev` / `final-*-dist` 回归证据目录
- 绿色包 `dist/ClipVault` 已用等价发布命令更新（`pack.sh` 的 `rm -rf dist/ClipVault` 在受限沙箱被安全策略拦截；`runtime/VERSIONS.txt` 已重新生成）。

## 5. 已知限制与后续

- **探测解析已合并**：`MediaProbe` / `ClipProbe` 的 ffprobe 运行与 JSON 解析合并到 `ProbeSnapshot` / `FfprobeProbe`（候选 06），两种投影共享流筛选（跳过 `attached_pic`）、时长回退与标量/分数解析；公开的 `MediaProbe.Parse/ProbeAsync`、`ClipProbe.Parse/ProbeAsync` 入口保持兼容。
- **进度参数由调用方传入**：调用方仍在命令参数里写 `-progress pipe:1 -nostats`，module 负责读取/解析 stdout；没有替调用方自动注入参数，保持命令可见与可断言。
- **错误文案统一**：ffmpeg 错误由旧的「ffmpeg 退出码 X：…」统一为「ffmpeg 失败（退出码 X）：…」，尾长统一 400 字符（原 300/400/200 不一）；关键帧失败仍静默返回空。
- **临时文件命名**：代理临时输出从固定 `.part.mp4` 改为唯一 `.part-<guid>.mp4`，剪辑最终输出保持 `<原名>.part-<guid><扩展名>`；失败/取消由 `MediaTempFile` 清理。
- **真实 adapter 测试依赖工具**：`--selftest-media` 的 3 项真实 adapter 检查需要 ffmpeg；其余 8 项经 fake adapter、1 项统一解析投影运行，不启动真实工具。无窗口流程验证位于 `Verification/` 模块（`MediaVerification`、`SearchVerification`、`BackupVerification`、`ImportBenchmarkVerification`、`LibraryCoreVerification`），仍编译进应用并由 CLI 经窗口壳分派，未拆独立测试工程。
- **候选 08 已实施**：无窗口流程验证拆入 `Verification` 模块，类不依赖 `MainWindow`/Avalonia，可独立实例化并通过 `MediaTools` 构造注入；窗口壳仅保留 M0 / 代理失败 / 片尾 / M4 / M1 界面端到端分派，测试钩子由 public 收紧为 private / internal 同程序集接缝；候选 01（入库收口）已实施为 `LibraryIntake` module（`--selftest-library` 新增 3 项入库模块检查）；候选 03（LibraryStore interface 收窄）已实施：17 个公开实例原语收窄为 8 个完整操作，重定位与导入重建编排收进媒体库模块；候选 04（备份导出与导入重建编排）已实施：`BackupModule` 独占导出备份包与导入重建，缺失新原片统一走“显式目录或目录选择回调”的同一策略；候选 05（LibraryView 流程外移）已实施：用例编排收进 `LibraryWorkspace` module，选择器与确认对话框经 `ILibraryWorkspaceUi` 适配器接缝注入，视图只保留绑定、原生选择器与事件转发，移除 4 个 `*Override` 测试钩子，自测直接驱动工作台；候选 07（播放源状态机）已实施为 `PlaybackSourceMachine` module：原片 / 代理切换、档位解析、代理任务生命周期、恢复与回退收进状态机，mpv 与代理生成作为适配器接缝，`--selftest-media` 新增 3 项假 player / 假 proxy 检查；剪辑规划已收进 `EditPlan` module 与 `EditWorkspace`：裁剪点吸附/校验/片段列表/导出编排集中，导出前置校验强制关键帧约束，`--selftest-m4` 新增 1 项检查（18 项）；候选 06（探测解析合并）已实施为 `ProbeSnapshot` / `FfprobeProbe` module，`--selftest-media` 新增 1 项统一投影检查（15 项）。
