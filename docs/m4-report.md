# ClipVault M4 报告：剪辑台（无损裁剪 / 多段合并）

> 日期：2026-12-16
> 结论：**M4 通过**。开发构建与绿色包的 M4 自测均 17/17；M3 回归 11/11、M2 回归 22/22、M1 回归 20/20、M0 回归 20/20。
>
> 更新（2026-12-16）：合并需求已变更——片段技术参数不一致时不再降级重编码，而是拒绝合并并向用户反馈差异字段（导出失败提示，不生成输出）。下文涉及“重编码合并”的描述为原实现历史记录。

## 1. 交付范围

### 剪辑台界面
- 播放器工具栏新增 **剪辑 / 退出剪辑** 切换；媒体库条目详情新增 **剪辑** 按钮（打开原片后直接进入剪辑台）。
- 剪辑台复用内嵌 libmpv 播放器与画质档位下拉：**代理预览（720p/1080p/480p）** 在剪辑中照常按需生成与切换，时间轴坐标仍为原片时间，剪辑面板与已规划片段保持不变；也可随时切回原片。
- 右侧剪辑面板：原片与关键技术信息、关键帧数量/范围、起点/终点秒数输入、「起点 = 播放头（吸附）」「终点 = 播放头（吸附）」「添加片段」、片段列表（按导出顺序）、移除选中/清空、导出进度条与取消导出，以及「系统播放器打开原片」。
- 时间轴（`TimelineControl`）进入剪辑模式后变高并显示 **缩略图条**：FFmpeg 预抽 10 帧拼成 1600×90 JPG，缓存于 `thumbs/<内容指纹>_strip.jpg`；有可用代理时优先从代理抽帧，否则读原片；缓存命中直接复用。时间轴叠加已添加片段的区间高亮，播放头贯穿缩略图条，关键帧刻度仍保留。

### 关键帧裁剪
- 裁剪点只能落在关键帧上（终点允许落在片尾）；起点/终点按钮取当前播放头位置并吸附到最近关键帧，状态区显示吸附偏移（如「起点已吸附到关键帧 2.000s（播放头 2.500s，偏移 0.500s）」）。
- 手动输入的起止时间在「添加片段」时校验：非关键帧、终点越过原片时长、起点不早于终点、非数字均拒绝并在剪辑提示中说明原因。
- 播放/拖拽时间轴继续使用原有精确 seek 与关键帧预览，不受裁剪点吸附限制。

### 无损裁剪与合并
- 新增 `Editing/` 剪辑引擎（FFmpeg CLI）：
  - **单段裁剪**：`ffmpeg -ss <start> -to <end> -i in -map 0 -c copy -avoid_negative_ts make_zero -movflags +faststart out`，输出 MP4、不重新编码。
  - **多段流水线**：先把每段裁剪到临时文件，再探测所有裁剪后片段（编码、profile、分辨率、像素格式、帧率、时间基、音频编码/采样率/声道/布局）。
  - **参数一致 → 无损合并**：concat demuxer + `-c copy`（`-safe 0`、`-avoid_negative_ts make_zero`、`-movflags +faststart`）。
  - **参数不一致 → 重编码合并**：自动降级 concat 滤镜统一参数（缩放/补边到首段分辨率与帧率、`yuv420p`、48 kHz 立体声；无音频片段补静音）后编码 x264 + AAC；结果标记 `Lossless=false`，消息与状态明确标注「重编码合并」及差异字段。
  - 所有 FFmpeg 调用走 `-progress pipe:1` 实时解析进度，合并阶段映射为整体进度；`CancellationToken` 触发时终止进程树并清理 `.part` 与临时目录；成功后临时输出原子改名为目标文件。
- 导出入口：「导出片段 / 合并…」通过保存文件选择器指定输出 MP4（默认建议名 `<原名>_cut_<时间>.mp4` / `<原名>_merged_<时间>.mp4`）；完成后面板与状态栏显示模式、段数、时长、大小、耗时与输出路径。

### 系统播放器兜底
- 剪辑台「系统播放器打开原片」按钮通过系统文件关联启动原片。
- libmpv 应用内播放失败（`OnFileLoadFailed`）时，自动调用系统默认播放器打开原片并在状态栏说明原因；原片缺失或 Shell 启动失败时给出组合错误状态。每次打开文件只尝试一次兜底。

## 2. 代码结构（M4 新增/修改）

```text
src/ClipVault/
├─ Editing/EditModels.cs         ClipSegment、SegmentRange、EditProgress、MergeResult
├─ Editing/KeyframeSnap.cs       裁剪点吸附/校验（起点关键帧、终点关键帧或片尾）
├─ Editing/ClipProbe.cs          ffprobe 片段参数、兼容签名与差异说明
├─ Editing/EditService.cs        裁剪、无损 concat、重编码合并、进度/取消/原子输出
├─ Media/ThumbnailService.cs     10 帧缩略图条预抽与缓存（优先代理）
├─ Controls/TimelineControl.cs   缩略图条、片段区间叠加、播放头贯穿
├─ ViewModels/MainViewModel.cs   剪辑字段、片段集合、导出进度/状态
├─ Views/MainWindow.Edit.cs      剪辑台视图逻辑、片段增删、导出、系统播放器兜底
├─ Views/MainWindow.axaml(.cs)   编辑面板、剪辑切换按钮、--start-edit、--selftest-m4 路由
├─ Views/LibraryView.axaml(.cs)  详情「剪辑」按钮与 EditRequested 事件
└─ Views/MainWindow.SelfTest.M4.cs  --selftest-m4 17 项自测
```

## 3. 自测结果

| 场景 | 命令 | 结果 |
|---|---|---|
| 开发构建 M4 | `ClipVault.exe --selftest-m4 testdata/clip_4k_h264.mp4` | 17/17，约 10.0 s |
| 验证脚本 M4 | `control_clipvault.py selftest --scenario m4 --name m4-edit-desk` | 17/17，wall 约 11 s |
| 绿色包 M4 | `--target dist --scenario m4 --name m4-dist` | 17/17，wall 约 12 s |
| M3 回归（开发/绿色包） | `--selftest-m3` / `--scenario m3` | 11/11 |
| M2 回归（开发/绿色包） | `--selftest-m2` / `--scenario m2` | 22/22 |
| M1 回归（开发/绿色包） | `--selftest-library` / `--scenario library` | 20/20 |
| M0 回归（开发/绿色包） | `--selftest` / `--target dist` | 20/20 |

M4 自测 17 项覆盖：libmpv 初始化、原片加载、进入剪辑台（面板/关键帧/默认裁剪点）、缩略图条预抽与缓存命中、播放头吸附起点/终点/片尾、非关键帧与非法区间拒绝、手动字段添加多段片段与时间轴区间、移除/清空/无片段导出拒绝、剪辑中 720p 代理预览（生成、状态保留、坐标一致、切回原片硬解）、单段无损裁剪（参数签名不变、关键帧与音频保留）、参数一致多段无损合并（concat copy、参数签名不变）、参数不一致自动重编码合并（x264/AAC、640×360@30fps、补齐静音音轨、差异说明）、导出取消与临时文件清理、真实外部播放器进程（mpv 启动与清理）、退出剪辑台恢复、应用内播放失败自动系统播放器兜底与缺失原片分支、mpv 日志无 error/fatal。

证据：
- `testdata/m4-selftest.json`、`testdata/m4-m3-regression.json`、`testdata/m4-m2-regression.json`、`testdata/m4-m1-regression.json`、`testdata/m4-m0-regression.json`
- `.artifacts/verify-clipvault/m4-edit-desk/`、`.artifacts/verify-clipvault/m4-dist/`
- `.artifacts/verify-clipvault/m3-dist-regression/`、`m2-dist-regression/`、`m1-dist-regression/`、`m0-dist-regression/`
- 剪辑台截图：`.artifacts/verify-clipvault/m4/edit-desk.png`（`capture --video ... --edit`）

## 4. 已知限制

- **单条目剪辑**：界面片段列表中的片段都来自当前打开的原片；`EditService` 支持跨文件片段合并（已在小夹具上验证参数不一致重编码合并），但界面尚未提供多原片入队。
- **裁剪点约束**：起点必须是关键帧；终点允许关键帧或片尾。直接调用导出服务不会强制关键帧校验，界面入口会校验。
- **封装与时长**：输出固定为 MP4（`-movflags +faststart`）；因音频 priming / 时间戳零对齐，裁剪结果时长可能比标称区间长约 0.1–0.2 s（例：2.000s→6.000s 输出约 4.147s，首关键帧 PTS 约 0.08s）。
- **重编码合并**：参数不一致时统一到首段分辨率与帧率、`yuv420p`、AAC 48 kHz 双声道，不保留多音轨/字幕/数据轨；结果明确标记非无损。
- **缩略图条**：固定 10 帧等间隔采样后拉伸到时间轴宽度，不是逐秒缩略图；缓存按内容指纹命名，原片内容不变则复用，需清理可直接删除 `thumbs/`。
- **兜底**：自动兜底仅在 libmpv 文件加载失败时触发一次，且依赖系统已建立视频文件关联；真实外部播放器进程在自测中会被启动并强制结束。
- **原生对话框**：导出保存文件选择器对话框本身未做 OS 级 UI 自动化，自测通过 `EditExportPathOverride` 注入输出路径驱动真实导出按钮处理路径。
