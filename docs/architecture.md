# 架构与模块职责

按当前代码整理：谁拥有什么状态、边界接缝在哪、数据怎么流动。需求与选型见 [project-summary.md](project-summary.md)，决策理由见 [adr/](adr/)，验证方式见 [test-architecture.md](test-architecture.md) 与 [.agents/skills/verify-clipvault/SKILL.md](../.agents/skills/verify-clipvault/SKILL.md)。

## 分层

```text
Windows 壳  src/ClipVault.Win   WinUI 3 窗口/视图/控制器、Win2D 时间轴、真实窗口自测、打包入口
核心层      src/ClipVault.Core  媒体库、备份、剪辑规划、媒体进程、播放封装、配置、ViewModel、无窗口验证
外部边界    libmpv 子窗口（wid）、FFmpeg/FFprobe 进程、SQLite 文件、系统默认播放器
```

核心层不引用 WinUI；壳只通过核心层暴露的 module 与 ViewModel 工作。

## 核心层模块

| 目录 | 职责 | 关键类型与边界 |
|---|---|---|
| `Library/` | SQLite 媒体库（schema v5 + FTS5）、入库、条目/人员/分类查询、重定位、系统播放器 | `LibraryStore`（+ `Store.Metadata/Relations/Relocation` 分部）、`LibraryIntake`（事务化入库 + 指纹去重）、`LibraryWorkspace`（用例编排，UI 经 `ILibraryWorkspaceUi` 接缝注入）、`MetadataModule`（FFprobe→字段、字幕语言）、`EntryQuery`/`FilterCatalog`/`BrowseScope`（查询与筛选目录单一来源）、`SystemPlayer`（应用内唯一允许的 Shell 关联进程）、`ExportIngestService`（合并导出自动入库） |
| `Media/` | 外部媒体工具与派生缓存 | `MediaProcess`（`IMediaProcess`/`IMediaStreamProcess` seam：进程、进度、取消杀进程树、`MediaTempFile` 原子提交；真实 adapter `SystemMediaProcess`）、`MediaProbe`/`ClipProbe` 经 `FfprobeProbe`+`ProbeSnapshot` 共用解析、`KeyframeService`/`KeyframeCache`/`KeyframeSession`（渐进关键帧）、`ProxyService`（按需代理 + 失败回退）、`ThumbnailService`、`WaveformService`、`Fingerprint`、`MediaCache`、`VideoFormats`（支持的扩展名唯一来源） |
| `Playback/` | libmpv 封装与原片/代理切换 | `MpvNative`（P/Invoke）、`MpvPlayer`（adapter）、`PlaybackSourceMachine`（档位解析、代理任务生命周期、失败回退；mpv/代理经 `IPlaybackSourcePlayer`、UI 经 `IPlaybackSourceHost` 接缝） |
| `Editing/` | 无损剪辑与时间轴几何 | `EditPlan`（关键帧吸附、裁剪点校验、片段列表、导出前置校验）、`EditService`（单段裁剪/多段合并，走 `IMediaProcess`）、`ExportOptions`/`ExportTarget`、`KeyframeIndex`、`TimelineLayout`/`TimelineViewport`（纯几何，可单测）、`TimelineVisualSession`（缩略图/声波渐进加载，`ITimelineVisualSource`/`ITimelineVisualHost`）、`SegmentPalette` |
| `Backup/` | `.mblib` 备份包 | `BackupModels`（manifest/library.json/assets）、`BackupService`（导出、校验、导入）、`BackupModule`（空库重建/覆盖/合并与指纹重绑定编排） |
| `Config/` | 设置与 JSON | `AppConfig`（全部字段、默认值与范围常量的唯一来源，字段见 [settings.md](settings.md)）、`SettingsModule`（`DiffImmediate` 即时生效分类表）、`AppJsonContext`（source-gen 序列化） |
| `ViewModels/` | 与 UI 无关的界面状态 | `MainViewModel`（播放 UI 状态唯一所有者：`ApplyPlaybackState` 派生文案/暂停/片尾）、`LibraryViewModel`/`LibraryNavigator`/`ShellNavigator`、`EditWorkspace`（`IEditWorkspaceUi`）、`EntryMetadataDraft`、`ManualEntryInput` |
| `Verification/` | 无窗口端到端流程与假件 | `LibraryCoreVerification`、`SearchVerification`、`BackupVerification`、`ImportBenchmarkVerification`、`MediaVerification`；`FakeMediaProcess`、`FakeLibraryWorkspaceUi`、`SelfTestReport` |
| 根文件 | 根目录解析、服务聚合、日志 | `AppPaths`（可写根 = 捆绑根或 `CLIPVAULT_ROOT`）、`AppServices`、`WorkspaceLayout`、`DiagLog` |

## Windows 壳模块

| 文件 | 职责 |
|---|---|
| `Program.cs` / `App.xaml` | 入口、CLI 参数（`--selftest*`、`--phase1-validate`、视频路径）、资源字典合并（`App.xaml` 只合并字典） |
| `MainWindow.xaml.cs` | 组合根：窗口、导航状态、键盘加速器、日志、ViewModel 装配 |
| `MainWindow.Edit.cs` | 剪辑台交互（I/O 起止、分割、拖拽排序、撤销/重做接线） |
| `PlayerController.cs` | 播放控制（`IPlayerController`）：播放/暂停、seek、音量、徽标、代理档位切换 |
| `VideoOpener.cs` | 打开链路（`IVideoOpener`）：启动参数/选择器/拖放/播放选中 → 入库 → 播放 |
| `EditSessionController.cs` | 剪辑会话生命周期（`IEditSessionController`）：创建/释放 `KeyframeSession`、进入/退出剪辑台 |
| `SettingsApplier.cs` / `ShellChrome.cs` | 设置即时套用（`ISettingsApplier`）与响应式壳层（`IShellChrome`：播放条显隐、档位、三档布局） |
| `Views/`、`Controls/`、`Theme/` | 媒体库视图与对话框；Win2D `TimelineCanvas`、评分星等自绘控件；`Tokens.xaml` 是颜色唯一来源 |
| `SelfTest/`、`Validation/` | 真实窗口自测（`--selftest*`）与 WinUI/WinAppSDK 升级探针（`--phase1-validate`） |

## 关键接缝（可替换的真实边界）

- `IMediaProcess` / `IMediaStreamProcess`：FFmpeg/FFprobe 进程（生产 `SystemMediaProcess`，测试 `FakeMediaProcess`）。
- `IPlaybackSourcePlayer` / `IPlaybackSourceHost`：原片/代理切换不依赖具体 mpv 或 UI。
- `ILibraryWorkspaceUi` / `IEditWorkspaceUi`：选择器、确认对话框、导出选项经 UI 接缝注入，视图只做绑定与事件转发。
- `ITimelineVisualSource` / `ITimelineVisualHost`：缩略图/声波渐进加载与可视区重抽。
- `SystemOpenLauncherOverride`：系统播放器路径的可测注入（自动化里必须传回调，绝不传 null）。
- 壳层模块接口 `IPlayerController` / `IVideoOpener` / `IEditSessionController` / `ISettingsApplier` / `IShellChrome`：窗口只持接口，构造后绑定，避免循环依赖。

## 数据流

- **打开/入库**：`VideoOpener` → `LibraryIntake`（`FfprobeProbe` 探测 + `Fingerprint` 指纹，单事务写库）→ `LibraryStore` → `LibraryViewModel`/`LibraryView`。
- **播放**：`PlaybackSourceMachine` 解析档位 → `MpvPlayer`（`wid` 子窗口）→ `PlayerController` 更新 `MainViewModel` 播放状态。
- **代理**：切档 → `ProxyService`（`IMediaProcess` 调 ffmpeg，进度事件）→ `MediaCache` 落盘 → 切源保持位置；失败回退原片。
- **剪辑**：进入剪辑台 → `KeyframeSession`（渐进关键帧）→ `TimelineVisualSession`（缩略图/声波）→ `TimelineCanvas` 绘制；导出走 `EditPlan` 校验 → `EditService` → 可选 `ExportIngestService` 自动入库。
- **备份**：`BackupModule` 导出/校验/导入；原片缺失时按大小预筛 + 指纹重绑定。
- **配置**：`AppConfig` 读写 `config.json`；`SettingsModule.DiffImmediate` 决定即时生效项，其余重启生效。

## 持久化

- `data/library.db`：SQLite（WAL，FTS5）。主表：`entries`、`entry_numbering`、`entry_file_paths`、`entry_people`、`entry_categories`、`entry_images`、`content_groups`/`content_group_members`、`entry_segment_matches`、`activities`、`entries_fts`；人员：`people`、`person_former_names`、`person_name_usages`、`person_images`、`social_platforms`、`person_social_accounts`；名称实体：`categories`/`category_aliases`、`series`、`publishers`。字段取舍见 [database-field-audit.md](database-field-audit.md)。
- `proxies/`、`thumbs/`：可再生的代理与时间轴缓存（`MediaCache` 负责 LRU/过期）。
- `.mblib`：单文件备份包（`manifest.json` + `library.json` + 可选 `assets/`），schema 独立于数据库版本，向前兼容。

## 约束（由代码结构 + 防复发规则共同守住）

- 播放 UI 状态只在 `MainViewModel.ApplyPlaybackState` 写；`PlayPauseLabel` 是派生值。
- `KeyframeSession` 只在 `EditSessionController` 创建；播放链路不解析关键帧。
- 颜色只在 `Theme/Tokens.xaml`；支持的视频扩展名只在 `VideoFormats`；设置默认值与范围只在 `AppConfig`。
- FFmpeg/FFprobe 进程只在 `MediaProcess`，系统播放器关联只在 `SystemPlayer`。
- 完整规则清单见 [scripts/check-repeated-mistakes.cs](../scripts/check-repeated-mistakes.cs) 头部注释。
