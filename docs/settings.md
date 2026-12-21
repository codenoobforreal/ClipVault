# 设置与配置参考（config.json）

> 字段、默认值与合法范围的**唯一来源**是 `src/ClipVault.Core/Config/AppConfig.cs`；本文件是对照代码整理的阅读版，新增/改名字段时同步更新。

## 文件与加载规则

- 位置：绿色根目录的 `config.json`；设置 `CLIPVAULT_ROOT` 时随数据根目录一起搬走。
- 格式：JSON（camelCase 键）。读取时允许 `//` 注释与尾逗号；缺失字段取默认值。
- 规范化：数值越界自动收敛到范围内；枚举值非法回退默认值；空白工具路径视为“未设置”。
- 版本：`schemaVersion` 单调递增；比程序支持版本更高的文件会被忽略并用默认值启动（日志记录原因）。
- 应用内「设置」对话框与「导出设置…/导入设置…」使用同一结构；导出文件带 `schemaVersion`，导入时拒绝更高版本。
- 保存即写盘；需要重启或下次使用时才生效的字段见文末「生效时机」。

## 工具路径

| 字段 | 默认 | 说明 |
|---|---|---|
| `ffmpegPath` | `null` | ffmpeg.exe 路径；`null`/空时依次查 `runtime/ffmpeg/`、`PATH` |
| `ffprobePath` | `null` | ffprobe.exe 路径；查找顺序同上 |
| `libmpvPath` | `null` | `libmpv-2.dll` 路径；`null`/空时查 `runtime/libmpv/win-x64/` |

工具路径在应用启动时解析并固定，修改后需重启应用。

## 播放与预览

| 字段 | 默认 | 取值 | 说明 |
|---|---|---|---|
| `defaultQuality` | `source` | `source` / `1080p` / `720p` / `480p` | 打开视频时的初始画质档位；`source` 为原片，其余按需生成代理 |
| `hardwareDecode` | `true` | 布尔 | 关闭后强制软解（HEVC 等播放异常时排障用） |
| `videoScaling` | `fit` | `fit` / `fill` / `original` | 画面适配方式：适应窗口 / 填充并裁剪 / 原始尺寸 |
| `timecodeDisplay` | `seconds` | `seconds` / `frames` | 时间显示为时间码或帧号 |
| `volumePercent` | `100` | 0–100 | 应用内监听音量；只影响播放与剪辑预览，不改变导出音轨 |
| `muted` | `false` | 布尔 | 应用内静音状态（音量/静音由播放条写回，不在设置对话框里） |

## 界面与确认

| 字段 | 默认 | 取值 | 说明 |
|---|---|---|---|
| `themeMode` | `dark` | `dark` / `light` / `system` | 主题；切换即时生效 |
| `confirmOnClose` | `true` | 布尔 | 关闭前确认（有未导出片段或正在导出时） |
| `askOnOpenNewFile` | `true` | 布尔 | 已有视频时打开新文件先询问 |
| `showExportDialog` | `true` | 布尔 | 导出前显示导出选项对话框；关闭后直接按当前默认导出 |

## 剪辑台与关键帧缓存

| 字段 | 默认 | 取值 | 说明 |
|---|---|---|---|
| `showThumbnails` | `true` | 布尔 | 剪辑台默认显示缩略图条（关闭后不抽帧、不占带区，已有缓存保留） |
| `showWaveform` | `true` | 布尔 | 剪辑台默认显示声波图 |
| `showKeyframeDensity` | `true` | 布尔 | 时间轴显示关键帧密度带 |
| `waveformHeight` | `40` | 24–80（DIP） | 声波轨道高度 |
| `keyframeWindowSeconds` | `15` | 1–120 | 播放头附近优先解析关键帧的半径（±秒） |
| `keyframeThreads` | `1` | 1–8 | 关键帧解析线程数 |
| `keyframeCacheCapacity` | `200` | 1–2000 | 关键帧缓存条数上限（LRU） |
| `keyframeCacheTtlDays` | `7` | 1–90 | 关键帧缓存保留天数 |

## 交互与时间轴

| 字段 | 默认 | 取值 | 说明 |
|---|---|---|---|
| `seekStepSeconds` | `5` | 1–60 | `←` / `→` 快进步长 |
| `segmentModifierKey` | `ctrl` | `ctrl` / `alt` / `shift` | 片段操作的修饰键 |
| `wheelZoomModifierKey` | `ctrl` | `ctrl` / `alt` / `shift` | 时间轴缩放滚轮修饰键 |
| `wheelFrameModifierKey` | `alt` | `ctrl` / `alt` / `shift` | 逐帧滚轮修饰键 |
| `wheelKeyframeModifierKey` | `shift` | `ctrl` / `alt` / `shift` | 逐关键帧滚轮修饰键 |
| `wheelSensitivity` | `50` | 10–100 | 时间轴滚轮灵敏度 |
| `wheelInvert` | `false` | 布尔 | 反转时间轴滚轮方向 |

## 导出默认值

| 字段 | 默认 | 取值 | 说明 |
|---|---|---|---|
| `exportContainer` | `mp4` | `mp4` / `mov` / `mkv` / `ts` | 导出容器；全链路 stream copy，容器与源编码不兼容会直接报错并保留原文件 |
| `exportCutMode` | `keep` | `keep` / `remove` | 保留选中片段 / 剔除选中片段 |
| `exportKeepAudio` | `true` | 布尔 | 保留音频轨道 |
| `exportKeepSubtitles` | `false` | 布尔 | 保留字幕轨道（部分容器/编码组合不支持 copy，会报错提示） |
| `exportFastStart` | `true` | 布尔 | MP4/MOV 索引前移（`+faststart`） |
| `exportKeepMetadata` | `false` | 布尔 | 保留源元数据（`-map_metadata 0`） |
| `exportKeepChapters` | `false` | 布尔 | 保留章节（MP4/MOV/MKV） |
| `exportOverwrite` | `ask` | `ask` / `overwrite` / `rename` | 同名文件处理：询问 / 覆盖 / 自动改名（追加 `_1`、`_2`…） |
| `exportFileNameTemplate` | `{name}_{mode}_{timestamp}` | 字符串 | 导出文件名模板；支持 `{name}` 源视频名、`{mode}`（`cut` / `merged` / `removed`）、`{timestamp}`（`yyyyMMdd-HHmmss`）、`{count}` 片段数 |
| `exportDirectory` | `null` | 路径 | 默认输出目录；`null`/空则用源视频同目录 |
| `exportRevealAfter` | `false` | 布尔 | 导出完成后打开所在文件夹 |
| `exportAutoIngest` | `true` | 布尔 | 合并导出成功后自动入库（继承来源标题并追加「（合并）」与元数据）；单段裁剪不自动入库 |

## 生效时机

保存后立即写盘并套用的字段（`SettingsModule.DiffImmediate` 的 16 项）：`themeMode`、`waveformHeight`、`showKeyframeDensity`、`wheelSensitivity`、`wheelInvert`、`wheelZoomModifierKey`、`wheelFrameModifierKey`、`wheelKeyframeModifierKey`、`segmentModifierKey`、`showThumbnails`、`showWaveform`、`timecodeDisplay`、`videoScaling`、`hardwareDecode`、`keyframeCacheCapacity`、`keyframeCacheTtlDays`。

需要重启应用：`ffmpegPath`、`ffprobePath`、`libmpvPath`。

在下次使用时读取：其余字段（例如 `seekStepSeconds` 在下一次按键、`defaultQuality` 在下次打开视频、`keyframeWindowSeconds`/`keyframeThreads` 在下次进入剪辑台新建关键帧会话、导出默认值在下次打开导出对话框时生效）。`volumePercent`/`muted` 由播放条直接写回，下次启动沿用。

## 相关文档

- 字段行为与默认值的代码位置：[`src/ClipVault.Core/Config/AppConfig.cs`](../src/ClipVault.Core/Config/AppConfig.cs)；即时生效分类表：[`SettingsModule.DiffImmediate`](../src/ClipVault.Core/Config/SettingsModule.cs)。
- 用户向的设置说明见 [README](../README.md) 的「设置」小节；模块边界见 [architecture.md](architecture.md)。
