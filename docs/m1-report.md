# ClipVault M1 报告：媒体库骨架与 SQLite

> 日期：2026-12-15
> 结论：**M1 通过**。开发构建 H.264 / HEVC Main10 媒体库自测均 20/20，绿色包媒体库自测 20/20，M0 播放自测回归 20/20。

## 1. 交付范围

- 应用骨架：默认启动进入媒体库视图，播放器视图保留 M0 全部能力，两个视图通过工具栏按钮切换；播放器「打开视频」、拖放和启动参数打开视频都会自动入库。
- SQLite 建表：`data/library.db`，`Microsoft.Data.Sqlite` 10.0.16（`SQLitePCLRaw.bundle_e_sqlite3` 2.1.14，随包携带 `e_sqlite3.dll`），WAL 模式，外键级联，`PRAGMA user_version = 1`。
- 入库：FFprobe 自动回填时长、分辨率、帧率、视频/音频编码、像素格式、码率、大小和容器；计算内容指纹；按路径或内容指纹去重，改名后的同一原片复用条目。
- 元数据增删改查：编号、标题、演员、导演、类别；多值输入支持逗号、顿号、分号、换行分隔并自动去重；编号非空时唯一；删除条目级联清理关联、孤儿人员和类别、FTS5 行，不删除原片。
- 搜索准备：`entries_fts`（FTS5，unicode61）随元数据更新同步编号、标题、人员与类别；M2 再接入查询界面与多条件筛选。
- 文件状态：刷新列表时检查原片路径，标记在线/丢失；重新探测可回填技术参数。
- 系统默认播放器：`SystemPlayer.Open` 用 `UseShellExecute=true` 走系统文件关联；文件丢失时给出错误提示。
- 绿色打包：`scripts/pack.sh` 产物已包含 SQLite 原生库 `dist/ClipVault/e_sqlite3.dll`。

依赖下载位置：SQLite 相关 NuGet 包已另存到 `C:\code\sqlite\nuget`。

## 2. 代码结构（M1 新增/修改）

```text
src/ClipVault/
├─ Library/
│  ├─ LibraryEntry.cs         条目模型、展示字段（时长/分辨率/编码摘要）
│  ├─ LibraryStore.cs         SQLite 建表、WAL、FTS5、入库、元数据更新、状态刷新、级联删除
│  └─ SystemPlayer.cs         系统默认播放器打开
├─ ViewModels/LibraryViewModel.cs   列表、选中回填、编辑字段、脏标记与详情
├─ Views/
│  ├─ LibraryView.axaml(.cs)  媒体库列表 + 详情录入 + 入库/保存/重探/播放/删除
│  ├─ ConfirmDialog.axaml(.cs) 删除确认对话框
│  └─ MainWindow.SelfTest.Library.cs  --selftest-library 20 项自测
├─ AppPaths.cs                新增 data/library.db 路径
├─ AppServices.cs             启动时初始化媒体库
└─ Views/MainWindow.axaml(.cs) 媒体库/播放器视图切换、打开视频自动入库
```

## 3. 数据库表

- `entries`：`id`、`code`、`title`、`duration`、`width`、`height`、`fps`、`video_codec`、`video_profile`、`pixel_format`、`audio_codec`、`audio_sample_rate`、`audio_channels`、`bitrate`、`file_size`、`container`、`file_path`、`fingerprint`、`file_status`、`file_mtime_utc`、`created_at`、`updated_at`。
- `people`：`id`、`name`、`role`（`actor` / `director`），`(name, role)` 唯一。
- `categories`：`id`、`name` 唯一。
- `entry_people` / `entry_categories`：多对多关联，带 `position` 保持录入顺序，删除条目时外键级联。
- `entries_fts`：FTS5 虚表（列 `code`、`title`、`people`、`categories`，`rowid = entries.id`），写入与删除时显式同步。
- 索引：`code`（非空唯一部分索引）、`fingerprint`、`duration`、`(width,height)`、`file_status`、`people.name`、`categories.name` 及关联表反向索引。

## 4. 自测结果

| 场景 | 命令 | 结果 |
|---|---|---|
| 开发构建 H.264 4K 媒体库 | `ClipVault.exe --selftest-library testdata/clip_4k_h264.mp4` | 20/20，耗时约 2.6 s |
| 开发构建 HEVC Main10 4K 媒体库 | 同上换 `testdata/clip_4k_hevc10.mp4` | 20/20，耗时约 2.4 s |
| 绿色包 H.264 媒体库 | 验证脚本 `--target dist --scenario library` | 20/20 |
| M0 播放回归（开发构建） | `--selftest` | 20/20，耗时 8.7 s |
| M0 播放回归（绿色包） | 验证脚本 `--target dist` | 20/20，耗时约 10.2 s |

媒体库自测 20 项覆盖：SQLite 建表/WAL/FTS5、入库回填技术参数、重复打开复用、按指纹识别改名原片、元数据录入与 FTS 同步、编号唯一约束、重开数据库持久化、界面列表与字段回填、媒体库文件选择器入口复用、界面保存元数据、界面重新探测、真实外部播放器进程启动、从媒体库进入应用内播放器、窗口拖放 DragOver/Drop 路由事件、播放器文件选择器入口、文件状态在线/丢失、删除确认对话框取消、删除确认对话框确认并级联清理、清空无残留、系统播放器 Shell 边界。

新增接上的真实交互路径：
- **文件选择器**：`LibraryView.PickAndIngestAsync` 与 `MainWindow.PickAndOpenAsync` 保留原生 Avalonia 文件选择器；自测通过可替换的 `FilePickerOverride` / `PlayerFilePickerOverride` 注入选择结果，驱动真实按钮处理路径。原生对话框窗口本身不由脚本输入控制。
- **窗口拖放**：自测用真实 `IStorageFile` 构造 `DataObject`，向窗口投递 `DragOver` 与 `Drop` 路由事件，验证 `DragEffects=Copy`、视图切回播放器并加载原片。
- **删除确认对话框**：自测打开真实 `ConfirmDialog` 窗口，通过 `OpenedHook` 在窗口上读取文案并点击「取消」或「删除」，验证保留/删除与级联清理。
- **真实外部播放器进程**：自测通过「系统播放器打开」实际启动系统关联播放器（本机为 `C://applications//mpv//mpv.exe`），校验新进程 PID、进程名、可执行路径与窗口标题，随后只终止该 PID 并确认退出。

报告与证据：

- `testdata/m1-selftest-library.json`、`testdata/m1-selftest-library-hevc10.json`
- `testdata/m1-selftest-m0-regression.json`
- `.artifacts/verify-clipvault/m1-library-h264/`、`.artifacts/verify-clipvault/m1-library-dist/`
- 界面截图：`.artifacts/verify-clipvault/m1/library-selected.png`（媒体库列表 + 详情 + 技术参数）

## 5. 已知限制

- **界面验证边界**：原生文件选择器对话框窗口、从资源管理器拖入的实际 OLE 拖放、操作系统级鼠标/键盘输入没有做 OS 级自动化；已验证的是真实按钮处理器、真实拖放路由事件（真实 `IStorageFile` 数据）、真实确认对话框窗口与按钮点击、真实外部播放器进程启动与清理。
- **外部播放器**：自测会短暂启动系统默认播放器窗口并自动关闭该进程；若目标机器未配置文件关联，该检查会失败并在报告中给出错误。
- **搜索界面**：FTS5 表和索引维护已就绪，但没有搜索框和多条件筛选（M2）。
- **重定位**：入库时按路径或内容指纹复用条目（改名后再次打开可命中），但没有丢失文件扫描与重定位界面（M2）。
- **并发与外部修改**：单进程桌面应用，未处理多个 ClipVault 实例并发写同一媒体库的冲突；外部文件被替换后依赖「重新探测」更新技术参数。
- **元数据**：只保存文件修改时间用于展示，不参与变更检测；未实现全量哈希。
- **界面验证边界**：与 M0 相同，媒体库截图来自 `PrintWindow`，输入控件与按钮点击仍以仓库内自测调用真实视图模型/服务路径为主，不含操作系统级鼠标输入注入。
