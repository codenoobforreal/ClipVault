# ClipVault M0 技术验证报告

> 日期：2026-12-15
> 结论：**M0 通过**。默认自测 20 项全部通过，覆盖 H.264 4K、HEVC Main10 4K 和绿色打包产物。补充场景覆盖 1080p、480p 代理档位、代理失败回退和隔离数据根目录。
> 代理策略：打开文件后只播放原片，不自动生成代理。用户选择代理档位时才按需生成并切换。生成或加载失败时自动回退原片。

## 1. 环境

| 项 | 值 |
|---|---|
| 操作系统 | Windows 10.0.19045，x64 |
| GPU | AMD Radeon RX 6500 XT，D3D11VA 硬件解码 |
| .NET SDK | 10.0.405 |
| UI | Avalonia 11.3.23，Fluent 深色主题 |
| libmpv | `runtime/libmpv/win-x64/libmpv-2.dll`，client API 2.5，v0.41.0-923 |
| FFmpeg 与 FFprobe | 9.0.2-full build。开发期从 PATH 回退，打包时复制到 `runtime/ffmpeg/` |
| 测试片 | `testdata/clip_4k_h264.mp4`（3840×2160，30 fps，H.264 High，12 秒，AAC）和 `testdata/clip_4k_hevc10.mp4`（3840×2160，30 fps，HEVC Main10，8 秒，无音频） |

libmpv 当前使用 SubtitleEdit 附带的副本。正式分发前需要换成固定的官方构建并确认许可。

## 2. 代码结构

```text
src/ClipVault/
├─ Program.cs / App.axaml(.cs)          启动、命令行参数、服务初始化
├─ app.manifest                         PerMonitorV2 DPI 和 supportedOS 声明
├─ AppPaths.cs / AppServices.cs / DiagLog.cs   绿色目录定位、CLIPVAULT_ROOT 覆盖和诊断日志
├─ Config/AppConfig.cs                  config.json：工具路径覆盖和默认画质档位
├─ Media/
│  ├─ MediaTools.cs                     定位 ffmpeg、ffprobe 和 libmpv：配置覆盖、捆绑目录、PATH
│  ├─ MediaProbe.cs                     FFprobe JSON 探测：时长、分辨率、帧率、编码、码率、码流
│  ├─ KeyframeService.cs                关键帧 pts 列表，使用 -skip_frame nokey
│  ├─ Fingerprint.cs                    文件大小加首尾 1 MB 的 XxHash64 快速指纹
│  └─ ProxyService.cs                   代理转码：H.264、AAC、faststart，支持进度和取消
├─ Playback/
│  ├─ MpvNative.cs                      libmpv client.h P/Invoke，API 2.x
│  └─ MpvPlayer.cs                      wid 嵌入、hwdec=auto-safe、事件循环、属性观测、精确 seek 和关键帧 seek
├─ Controls/
│  ├─ MpvNativeHost.cs                  NativeControlHost 到原生子 HWND 的宿主
│  └─ TimelineControl.cs                自绘时间轴：进度、关键帧刻度、拖拽 scrub
├─ ViewModels/MainViewModel.cs          状态与绑定
└─ Views/
   ├─ MainWindow.axaml(.cs)             工具栏、视频区、时间轴、播控、状态栏、档位切换和快捷键
   ├─ MainWindow.SelfTest.cs            --selftest 默认场景：20 项端到端检查
   └─ MainWindow.SelfTest.Fallback.cs   --selftest-proxy-failure：6 项回退检查
scripts/pack.sh                         绿色目录打包，产物到 dist/ClipVault/
scripts/make-testdata.sh                生成 4K 测试片
```

## 3. 已实现行为

- **窗口和播放**：`NativeControlHost` 创建 STATIC 子 HWND，作为 `wid` 传给 mpv。播放器设置 `hwdec=auto-safe`、`vo=gpu`、`config=no`、`load-scripts=no`、`keep-open=yes`，绿色版行为不受用户 mpv 配置影响。
- **属性观测**：观测 `time-pos`、`duration`、`pause`、`eof-reached`、`hwdec-current`、`video-codec`、`dwidth`、`dheight`。事件线程把变化投递到 UI 线程。
- **点击时间轴**：`seek <t> absolute+exact`。原本暂停或已到末尾时恢复播放。
- **拖拽 scrub**：拖拽中每 70 毫秒发一次 `seek <t> absolute+keyframes` 做关键帧预览。松手后发 `absolute+exact`。
- **画质档位**：提供原始、1080p、720p、480p 四档。默认播放原片，不预生成代理。选择代理档位后才开始生成，显示进度并在完成后切换。生成期间改回原片或换档会取消旧任务。生成失败时自动回退原片并显示提示。
- **代理文件**：按 `proxies/<指纹>_<高度>p.mp4` 命名。原片改名或移动后仍命中同一指纹的代理。
- **切换保持**：切换代理或切回原片时记录当前位置和暂停状态。加载完成后精确 seek 恢复位置，并还原暂停或播放状态。
- **播控**：播放和暂停按钮、空格切换、← 和 → 前后 5 秒、文件对话框、拖放文件。按钮文案随播放状态同步，播放中显示“暂停”，暂停时显示“播放”。
- **快捷键路由**：播控快捷键在窗口隧道阶段处理，只有画质下拉展开或文本输入框获得焦点时放行。画质下拉收起时，即使它持有键盘焦点，空格和方向键仍控制播放。
- **档位切换路径**：真实点击和自测都经 ComboBox 的 `SelectionChanged` 进入 `OnQualitySelected`。回退或静默切档时同步更新下拉选中项。
- **数据根目录**：默认使用程序根目录。设置 `CLIPVAULT_ROOT` 后，`config.json`、`data/clipvault.log` 和 `proxies/` 写到该目录。工具仍从捆绑目录、配置覆盖或 PATH 查找。
- **自测**：提供 `--selftest <video> [--selftest-report <json>] [--selftest-proxy-height 480|720|1080] [--selftest-proxy-failure]`。自测走真实 UI 代码路径、真实 libmpv 窗口、真实 FFmpeg 和 FFprobe，输出 JSON 报告和进程退出码。
- **验证技能**：`.agents/skills/verify-clipvault/` 提供 doctor、selftest、capture、launch、screenshot、stop、pack 和 cleanup 命令，并把报告和窗口截图保存在 `.artifacts/verify-clipvault/`。

## 4. 验证中发现并已解决的问题

1. **Avalonia 的 `NativeControlHost` 需要 `supportedOS` 清单**：Avalonia 11.3 在 Windows 上使用分层子窗口作为宿主容器。`app.manifest` 未声明 `supportedOS` 时，`CreateWindowEx` 失败并抛出 “Unable to create child window for native control host”。已在 `app.manifest` 加入 Win7、Win8、Win8.1 和 Win10 声明。
2. **mpv seek 标志是复数 `keyframes`**：写成 `absolute+keyframe` 会被 mpv 拒绝并报 `Invalid flag for option seek`。已修正。自测新增“关键帧预览生效”和“mpv 日志无 error 或 fatal”两项检查。
3. **airspace 约束**：原生视频子窗口始终盖在 Avalonia 绘制内容之上。播放源徽标和代理进度放在视频区外的播控行或工具栏。ComboBox 弹层使用独立顶层窗口，不受影响。
4. **`video-codec` 返回描述串**：属性值形如 `H.264 / AVC / ...`。界面取短名展示，自测报告保留原始值。
5. **打开文件后按钮文案不同步**：`OnFileLoaded` 调用 `SetPaused(false)` 时，如果 mpv 原本就是未暂停状态，不会触发属性变化事件，按钮停留在“播放”。新增 `SyncPausedUi` 在打开、暂停、恢复、切换播放源和时间轴点击时同步 `IsPaused` 与按钮文案。自测新增文案检查。
6. **ComboBox 持有焦点时快捷键失效**：原实现在焦点元素是 ComboBox 时直接忽略空格和方向键。窗口打开后默认焦点落在画质下拉，导致快捷键不可用。改为隧道阶段处理，只有下拉展开时把按键交还给 ComboBox。自测先把焦点放到 `QualityBox`，再投递窗口按键事件验证。
7. **隔离根目录首次启动不生成 `config.json`**：根目录不存在时写配置失败并被忽略。`AppConfig.LoadOrCreate` 现在先创建父目录，再写默认配置。

## 5. 自测结果

报告文件：[testdata/m0-selftest-h264.json](../testdata/m0-selftest-h264.json)、[testdata/m0-selftest-hevc10.json](../testdata/m0-selftest-hevc10.json)、[testdata/m0-selftest-packaged.json](../testdata/m0-selftest-packaged.json)。界面截图位于 `testdata/screenshot-main.png`，该文件不入库。

| 指标 | H.264 4K 开发构建 | HEVC Main10 4K 开发构建 | 绿色包 H.264 |
|---|---|---|---|
| 检查项 | 20/20 | 20/20 | 20/20 |
| 总耗时 | 8806 ms | 9062 ms | 8688 ms |
| 原片加载 | 213 ms，12.000 s | 185 ms，8.000 s | 218 ms，12.000 s |
| 硬件解码 | `d3d11va`，0 丢帧 | `d3d11va`，0 丢帧 | `d3d11va`，0 丢帧 |
| 默认行为 | 档位为原始，无代理任务，720p 代理未生成 | 同左 | 同左 |
| 按钮文案和快捷键 | 焦点 `QualityBox`。播放中文案为“暂停”，按空格 3 ms 后暂停且文案变为“播放”，恢复播放耗时 213 ms | 同左。恢复播放耗时 455 ms | 同左。恢复播放耗时 174 ms |
| ← 和 → 相对 seek | 暂停于 1.767 s。→ 落点 6.767 s，← 落点 1.767 s | 同左 | 同左 |
| 暂停态精确 seek 5.000 s | 落点 5.000 s，134 ms | 落点 5.000 s，121 ms | 落点 5.000 s，121 ms |
| 单击时间轴 2.5 s 并播放 | 215 ms 内恢复播放 | 347 ms 内恢复播放 | 202 ms 内恢复播放 |
| 拖拽关键帧预览 | 7.0 s 落到 6.033 s，82 ms。回退 5.0 s 落到 4.067 s | 7.0 s 落到 7.000 s，39 ms。回退 5.0 s 落到 4.033 s | 7.0 s 落到 7.000 s，80 ms。回退 5.0 s 落到 4.067 s |
| 松手精确 seek 6.500 s | 落点 6.600 s，129 ms | 落点 6.567 s，123 ms | 落点 6.600 s，129 ms |
| 720p 代理按需生成 | 2067 ms，1.3 MB | 2049 ms，838.7 KB | 2016 ms，1.3 MB |
| 生成并切换总耗时 | 2123 ms | 2071 ms | 2066 ms |
| 暂停态切换代理 | 3.000 s 原位保持，`pause=True` | 同左 | 同左 |
| 代理文件 | 高度 720，编码 h264，与原片 12.000 s 相差 0.000 s | 高度 720，编码 h264，与原片 8.000 s 相差 0.000 s | 同 H.264 |
| 代理播放 | 1280×720，`d3d11va`，1 秒内推进约 0.9 s | 同左 | 同左 |
| 播放中切回原片 | 4.300 s 到 4.300 s，继续播放并恢复 `d3d11va` 和 3840×2160 | 同左 | 同左 |
| mpv error 和 fatal 日志 | 0 条 | 0 条 | 0 条 |

补充场景的实跑结果：

| 场景 | 命令参数 | 结果 |
|---|---|---|
| 1080p 代理档位 | `--selftest-proxy-height 1080` | 20/20。代理高度 1080，大小 2.9 MB，播放渲染 1920×1080 |
| 480p 代理档位 | `--selftest-proxy-height 480` | 20/20。代理高度 480，大小 641.9 KB，播放渲染 854×480 |
| 代理失败回退 | `--selftest-proxy-failure` | 6/6。ffmpeg 指向不存在的路径，31 ms 内回退。下拉选中 `source`，代理状态为“代理生成失败，已回退原片”，状态栏为“代理生成失败：未找到 ffmpeg.exe”，代理文件未生成。原片继续播放并保持 `d3d11va` 和 3840×2160 |
| 打包产物加隔离根目录 | `--target dist --root <目录>` | 20/20。日志中的 `root` 指向隔离目录，ffmpeg、ffprobe 和 libmpv 仍解析到 `dist/ClipVault/runtime/`，代理写到隔离目录的 `proxies/` |

绿色包目录 `dist/ClipVault/` 体积 651 MB，包含 .NET 自包含运行时、`ffmpeg.exe` 和 `ffprobe.exe`（各 218 MB，full build）以及 `libmpv-2.dll`（114 MB）。正式分发时可换用精简版 FFmpeg 构建减小体积。

## 6. 复现方式

```bash
# 1) 构建并运行（开发）
dotnet build src/ClipVault/ClipVault.csproj -c Debug
src/ClipVault/bin/Debug/net10.0/ClipVault.exe testdata/clip_4k_h264.mp4

# 2) 默认 20 项端到端自测
src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest-h264.json

# 3) 代理档位与失败回退场景
src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-proxy-height 1080 --selftest-report testdata/m0-selftest-1080.json
src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-proxy-failure --selftest-report testdata/m0-selftest-fallback.json

# 4) 生成测试片（如需重建）
bash scripts/make-testdata.sh

# 5) 绿色目录打包并自测
bash scripts/pack.sh
dist/ClipVault/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest-packaged.json

# 6) 通过验证技能运行并归档证据
python .agents/skills/verify-clipvault/scripts/control_clipvault.py doctor
python .agents/skills/verify-clipvault/scripts/control_clipvault.py selftest --video testdata/clip_4k_h264.mp4 --name h264
```

验证技能还支持 `--root <目录>` 隔离数据目录、`--proxy-height 480|720|1080`、`--scenario proxy-failure`、`capture` 窗口截图和 `pack` 重新打包。完整用法见 `.agents/skills/verify-clipvault/SKILL.md`。

## 7. 已知限制与后续事项

- **libmpv 版本**：当前为 SubtitleEdit 附带的 v0.41 副本，API 2.5。正式分发前需要换成固定的官方 Windows 构建，并确认 LGPL 或 GPL 合规。
- **代理**：只编码视频和第一条音轨。10-bit 和 HDR 源直接转为 8-bit yuv420p，不做色调映射。`scale=-2:<高度>` 不放大低于档位的源。只生成用户选择过的档位。代理缓存没有自动清理入口，可手动删除 `proxies/`。
- **播放器**：单播放器实例。没有音量、静音、全屏和音轨切换控件。末尾暂停时按空格从头播放。音频设备切换未做。
- **界面**：视频区不能叠加 Avalonia 控件，这是 airspace 约束。后续需要在视频上叠加内容时，使用独立顶层窗口或 mpv OSD。DPI 只验证了 1920×1080 单屏 100% 缩放，混合 DPI 多屏和 125%、150% 缩放待验证。
- **验证边界**：`打开视频` 文件对话框、拖放和真实鼠标点击（播放按钮、ComboBox 弹层、时间轴指针捕获）没有脚本入口，需要人工验证。空格和方向键由自测通过窗口内路由的按键事件验证，不经过操作系统输入。时间轴自测直接调用 `TimelineControl` 触发的处理器。回退场景只在 ffmpeg 进程边界注入失败，回退代码路径本身是真实的。
- **数据持久化**：M0 没有媒体库数据库和条目管理，只写诊断日志、代理缓存和 `config.json`。下一步 M1 实现应用骨架、SQLite 建表、入库与 FFprobe 回填、增删改查和系统默认播放器打开。
