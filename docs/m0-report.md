# ClipVault M0 技术验证报告

> 日期：2026-12-15
> 结论：**M0 通过** —— 窗口 + libmpv 硬解播放 4K 原片 + 时间轴点击/拖拽 seek + 代理/原片切换 + 绿色目录打包 全部实测通过（H.264 4K / HEVC Main10 4K 各 17/17 项，打包产物 17/17 项）。
> 代理策略：默认仅播原片，**不自动生成代理**；用户主动选择代理档位时才按需生成并切换。

## 1. 环境

| 项 | 值 |
|---|---|
| OS | Windows 10.0.19045 x64 |
| GPU | AMD Radeon RX 6500 XT（D3D11VA 硬解） |
| .NET SDK | 10.0.405 |
| UI | Avalonia 11.3.23（Fluent 深色主题） |
| libmpv | `runtime/libmpv/win-x64/libmpv-2.dll`（临时使用 SubtitleEdit 副本，client API 2.5，v0.41.0-923） |
| FFmpeg / FFprobe | 9.0.2-full build；开发期从 PATH 回退，打包时拷入 `runtime/ffmpeg/` |
| 测试片 | `testdata/clip_4k_h264.mp4`（3840×2160@30 H.264 High 12s AAC）、`testdata/clip_4k_hevc10.mp4`（3840×2160@30 HEVC Main10 8s） |

## 2. 代码结构

```
src/ClipVault/
├─ Program.cs / App.axaml(.cs)         启动、命令行参数、服务初始化
├─ app.manifest                          PerMonitorV2 DPI + supportedOS 声明（关键，见 §4）
├─ AppPaths.cs / AppServices.cs / DiagLog.cs   绿色目录定位与诊断日志
├─ Config/AppConfig.cs                  config.json（工具路径覆盖、默认画质档位）
├─ Media/
│  ├─ MediaTools.cs                     ffmpeg/ffprobe/libmpv 定位（runtime → config → PATH）
│  ├─ MediaProbe.cs                     ffprobe JSON 探测（时长/分辨率/帧率/编码/码率/码流）
│  ├─ KeyframeService.cs                关键帧 pts 列表（-skip_frame nokey）
│  ├─ Fingerprint.cs                    大小 + 首尾 1MB XxHash64 快速指纹
│  └─ ProxyService.cs                   代理转码（H.264/AAC/faststart，-vf scale=-2:h，-progress 进度，可取消）
├─ Playback/
│  ├─ MpvNative.cs                      libmpv client.h P/Invoke（API 2.x）
│  └─ MpvPlayer.cs                      wid 嵌入、hwdec=auto-safe、事件循环、属性观测、精确/关键帧 seek
├─ Controls/
│  ├─ MpvNativeHost.cs                  NativeControlHost → 原生子 HWND 容器
│  └─ TimelineControl.cs                自绘时间轴：进度/缓冲态/关键帧刻度/拖拽 scrub
├─ ViewModels/MainViewModel.cs          状态与绑定
└─ Views/
   ├─ MainWindow.axaml(.cs)             工具栏(打开/画质档位/代理进度)、视频区、时间轴、播控、状态栏
   └─ MainWindow.SelfTest.cs            --selftest 端到端自动化（驱动真实交互路径）
scripts/pack.sh                         绿色目录打包 → dist/ClipVault/
scripts/make-testdata.sh                生成 4K 测试片
```

## 3. 已实现行为

- **窗口 + 播放**：`NativeControlHost` 创建 STATIC 子 HWND → 作为 `wid` 传给 mpv；`hwdec=auto-safe` + `vo=gpu`；`config=no`/`load-scripts=no` 保证绿色版行为不受用户 mpv 配置影响；`keep-open=yes` 停在末帧。
- **属性观测**：`time-pos`、`duration`、`pause`、`eof-reached`、`hwdec-current`、`video-codec`、`dwidth`、`dheight`，事件线程 → UI 线程。
- **点击时间轴任意位置**：`seek <t> absolute+exact`，原本暂停/到末尾则恢复播放。
- **拖拽 scrub**：拖拽中节流 70ms 发 `seek <t> absolute+keyframes` 关键帧快速预览；松手发 `absolute+exact`。
- **画质档位**：原始（原片）/ 1080p / 720p / 480p。打开文件默认播放原片，不预生成任何代理；用户选择代理档位时才开始生成对应档位代理并显示进度，完成后自动切换；若生成期间改回原片或换档则取消旧任务。生成失败自动回退原片并提示。代理按 `proxies/<指纹>_<高>p.mp4` 命名，原片改名/移动后仍命中。
- **切换保持**：切代理/切原片均记录当前位置与暂停状态，加载完成后 `seek exact` 恢复位置并还原暂停/播放状态。
- **播控**：播放/暂停按钮、空格切换、←/→ ±5s、文件对话框、拖放文件。
- **自测**：`ClipVault.exe --selftest <video> [--selftest-report <json>]`，走真实 UI 代码路径并输出 JSON 报告与进程退出码；包含「默认原片播放，不自动生成代理」断言。

## 4. 验证中发现并已解决的问题

1. **Avalonia 11.3 的 `NativeControlHost` 在 Windows 上需要 `supportedOS` 清单**：Avalonia 用 layered child window 作为宿主容器（`Win32NativeControlHost.DumbWindow`），`app.manifest` 未声明 `supportedOS` 时 `CreateWindowEx` 失败并抛 “Unable to create child window for native control host”。已在 `app.manifest` 加入 Win7/8/8.1/10 声明。
2. **mpv seek 标志是复数 `keyframes`**：写 `absolute+keyframe` 会被 mpv 拒绝（`Invalid flag for option seek`），且不影响最终松手精确 seek，容易漏测。已修正，并在自测中加入「关键帧预览生效」和「mpv 日志无 error/fatal」两项显式断言。
3. **airspace**：原生视频子窗口始终盖在 Avalonia 绘制内容之上，任何徽标/提示都不能叠加在视频区内部；播放源徽标、代理进度放在视频区外的播控行/工具栏，ComboBox 弹层走独立顶层窗口不受影响（已截图验证）。
4. `video-codec` 属性返回描述串（如 `H.264 / AVC / ...`），UI 取短名展示；`video-codec` 原始值保留在自测报告中。

## 5. 自测结果（2026-12-15 实测）

报告文件：`testdata/m0-selftest-h264.json`、`testdata/m0-selftest-hevc10.json`、`testdata/m0-selftest-packaged.json`；界面截图：`testdata/screenshot-main.png`。

**H.264 High 4K（开发构建）17/17 通过，总耗时 8.5s**

| 指标 | 结果 |
|---|---|
| 加载耗时 | 277 ms |
| 硬解 | `hwdec-current=d3d11va`，0 丢帧 |
| 默认行为 | 档位=原始（原片），代理任务=无，720p 代理文件未生成 |
| 暂停态精确 seek 5.0s | 落点 5.000s，123 ms |
| 单击时间轴（暂停→播放） | 289 ms 内恢复播放 |
| 拖拽关键帧预览 | 61 ms 落到最近关键帧（6.0/4.0） |
| 松手精确 seek 6.5s | 落点 6.600s，128 ms |
| 选择 720p → 按需生成代理 | 1996 ms 生成 1.3 MB（1280×720，与原片时长差 0.000 s），生成+切换总计 2022 ms |
| 切到代理（暂停态 3.000s） | 保持 3.000s 且仍暂停；代理播放 `d3d11va` 硬解、正常推进 |
| 播放中切回原片 | 4.300s → 4.300s 继续播放并推进，恢复 `d3d11va`、3840×2160 |
| mpv 日志 | 0 条 error/fatal |

**HEVC Main10 4K（开发构建）17/17 通过，总耗时 8.3s**
- 加载 190 ms；`hwdec-current=d3d11va`（硬解 10-bit）；0 丢帧；默认不生成代理；精确 seek 92 ms；选择 720p 后按需生成 2014 ms（838.7 KB）并保持 3.000s 暂停态切换；切回原片恢复 `d3d11va` 渲染 3840×2160。

**绿色目录打包产物 `dist/ClipVault/ClipVault.exe`（自包含 Release）17/17 通过，总耗时 8.6s**
- 日志确认 `root=dist\ClipVault`，`ffmpeg/ffprobe/libmpv` 均解析到包内 `runtime/`，代理写入包内 `proxies/`；未依赖 PATH 或工作区文件。代理生成 1933 ms，生成+切换 2006 ms，位置/暂停状态保持。
- 包体积 651 MB：.NET 自包含 + ffmpeg.exe/ffprobe.exe（218 MB ×2，full build）+ libmpv-2.dll（114 MB）。正式分发可换 ffmpeg essentials 构建瘦身。

## 6. 复现方式

```bash
# 1) 构建 & 运行（开发）
dotnet build src/ClipVault/ClipVault.csproj -c Debug
src/ClipVault/bin/Debug/net10.0/ClipVault.exe testdata/clip_4k_h264.mp4

# 2) 4K 端到端自测
src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest.json

# 3) 生成测试片（如需重建）
bash scripts/make-testdata.sh

# 4) 绿色目录打包 → dist/ClipVault/
bash scripts/pack.sh
dist/ClipVault/ClipVault.exe --selftest testdata/clip_4k_hevc10.mp4 --selftest-report testdata/m0-selftest-packaged.json
```

## 7. 已知限制与后续事项

- **libmpv 版本**：当前为 SubtitleEdit 附带的 v0.41 副本（API 2.5），正式分发前需固定一个官方 Windows 构建并确认 LGPL/GPL 合规（libmpv 默认 GPLv2+，如需闭源分发需 LGPL 构建）。
- **代理**：仅视频 + 首条音轨；10-bit/HDR 源直接转 8-bit yuv420p，未做色调映射；`scale=-2:<高>`，源高度低于档位时不放大（取源高度偶数化）；不做后台预生成，未选择的档位不会产生代理文件；代理缓存无自动清理入口（M0 手动删 `proxies/`）。
- **播放器**：单播放器实例；无音量/静音/全屏控件；EOF 状态下切换源按“停在末尾的暂停态”恢复；音频设备/音轨切换未做（M4 剪辑台再扩展）。
- **界面**：视频区不叠加 Avalonia 控件（airspace 约束），后续如需要视频上叠加交互（如画中画、字幕样式预览）需走独立顶层窗口或 mpv OSD。
- **DPI**：已声明 PerMonitorV2，1920×1080@100% 下截图验证正常；混合 DPI 多屏与 125%/150% 缩放待进一步验证。
- 下一步按计划进入 **M1**：应用骨架（导航/媒体库页）+ SQLite 建表（WAL）+ 入库/FFprobe 自动回填 + 增删改查 + 系统默认播放器打开（可复用 `MediaProbe`、`Fingerprint`、`AppPaths`）。
