# ClipVault 项目方案总结

> 记录时间：2026-12-15
> 状态：需求已锁定，技术栈已定稿（.NET 10 + Avalonia 11 + libmpv + FFmpeg CLI + SQLite）；**M0 技术验证已通过**（见 `docs/m0-report.md`），下一步 M1
> 项目目录：`C:\project\clipvault`

---

## 1. 项目目标

做一个 **Windows 桌面端的本地视频媒体库 + 无损剪辑工具**，后续支持 macOS。把散落在硬盘里的视频变成可管理、可检索、可迁移、可剪辑的结构化资产，离线优先、不依赖云端。

一句话概括核心闭环：

> 录入/自动识别 → 入库管理 → 搜索播放 → 备份迁移 → 无损合并剪辑

---

## 2. 需求清单（已确认）

### 2.1 功能需求

| 模块 | 需求 |
|---|---|
| 数据录入 | 手动填写演员、编号、类别、导演等字段 |
| 元数据自动分析 | **只读取文件本身的技术参数**（时长、分辨率、帧率、视频/音频编码、码率、大小、容器、流信息等），通过 FFprobe 自动回填 |
| 数据库 | 本地 SQLite，完整增删改查 |
| 备份导出 | 导出数据用于备份 |
| 导入重建 | 导入导出包可生成新的媒体库（也可合并进现有库） |
| 本地文件追踪 | 记录每条记录对应的本地视频文件路径与状态 |
| 文件自动重定位 | 文件被移动/改名后能自动重新定位 |
| 播放 | 可用系统默认播放器打开；**应用内播放是硬性要求** |
| 剪辑时播放 | 点击时间轴任意位置即可开始播放；**不管是否使用 720p 代理，原片（含 4K）都要能在应用内播放** |
| 搜索 | 按演员、导演、类别等多条件组合搜索/筛选 |
| 无损剪辑 | 类似 LosslessCut：关键帧无损裁剪、**核心是视频合并**（多段拼接） |
| 代理预览 | 类达芬奇：4K 剪辑时可显示/播放 720p（档位可选）以降低卡顿与资源消耗 |

### 2.2 约束与偏好

- **分发形态**：绿色版、免安装，**不要求单文件**（绿色目录，拷贝即用，不写注册表/AppData）
- **跨平台**：Windows 优先，后续可能有 macOS 要求
- **性能**：高；界面响应与视频预览流畅
- **FFmpeg 集成**：不内嵌进 exe，随包分发 CLI 二进制，并允许设置里覆盖自定义路径
- **剪辑预览**：应用内可看剪辑情况（时间轴 + 预览区 + 播放控制）

---

## 3. 技术选型历程与结论

### 3.1 考察过的方案

| 方案 | 结论 | 主要原因 |
|---|---|---|
| Tauri 2 + Rust + Web 前端 | 初选，后放弃 | 依赖系统 WebView2（老 Win10 需补装，破坏绿色版）；Windows（Chromium）与 macOS（WKWebView）双内核差异；libmpv 嵌入靠社区拼装；WebView 内存偏高 |
| **Avalonia（.NET 10）** | **最终选择** | `NativeControlHost` + libmpv `wid` 嵌入 + 硬解是最成熟路径；跨平台一致；弹层默认独立顶层窗口，airspace 可控；控件/表格/生态成熟 |
| CPUI（cpui.io，Rust，v0.3，Apache-2.0） | 备选，因硬性播放要求出局 | 极轻（3MB、28MB 内存、十万行列表 0.2ms/帧、CPU 绘制），表格/combobox/自绘/中文 IME 都好；但 CPU 渲染 + libmpv SW 渲染不支持硬解，4K 原片应用内播放不现实 |
| GPUI Kit（longbridge/gpui-kit，v1.0，Apache-2.0） | 不选 | GPU 120FPS、75+ 组件、DataTable/Dock 很强、Longbridge Pro 生产验证；但 libmpv 集成无公开方案（窗口句柄/外部纹理均未验证），风险最高 |
| Native Shell（nsh.dev，v0.8.x） | 观望 | TSX/Rust 跨 8 平台、原生视图组件机制适合嵌 libmpv；但 0.8.x 太新、许可证未明示、组件无样式、新工具链 |
| egui / Iced | 备选 | egui 生态大但控件/IME/无障碍需补；Iced 更精致但更慢 |

### 3.2 定稿技术栈

| 层 | 选型 |
|---|---|
| 语言/运行时 | **.NET 10 LTS（C#）**（.NET 8 LTS 已于 2026-11 停止支持） |
| UI 框架 | **Avalonia 11**（XAML + MVVM） |
| 应用内播放器 | **libmpv**（`wid` 原生子窗口嵌入 + 硬件解码；少量 P/Invoke 封装） |
| 媒体处理 | **FFmpeg CLI + FFprobe**（随包分发 `runtime/ffmpeg/`，设置可覆盖路径） |
| 数据库 | **SQLite**（Microsoft.Data.Sqlite，内置 FTS5；WAL 模式） |
| 哈希 | `System.IO.Hashing`（XxHash64） |
| 其他 | `System.Text.Json`、`System.IO.Compression`（.mblib）、`FileSystemWatcher`、`Process` 调 FFmpeg |

### 3.3 为什么是 Avalonia（按硬性要求排序）

1. **libmpv 集成成熟度第一**：`NativeControlHost` 官方一等公民 + `wid` 嵌入最经典，.NET 绑定/样例可复用，支持硬解。
2. **4K 原片应用内播放**：依赖硬解，只有原生子窗口路线稳妥；CPU 软渲染路线（CPUI）出局。
3. **绿色目录**：自包含发布后拷走即用，无运行时依赖。
4. **弹层不被视频盖住**：Avalonia 的 Popup/Flyout 默认走独立顶层窗口，airspace 问题可控。
5. **表格/表单/时间轴自绘**：DataGrid 虚拟化成熟，时间轴用自定义绘制控件（`DrawingContext`）。

---

## 4. 总体架构

```
界面层（Avalonia）
  媒体库管理 │ 搜索与筛选 │ 剪辑与合并 │ 备份与迁移
        ↓
核心层（C# 服务）
  入库探测(FFprobe) │ 文件追踪/重定位 │ 查询索引(SQLite FTS5) │ 剪辑引擎(FFmpeg)
        ↓
支撑层
  SQLite 单文件媒体库 │ FFmpeg/FFprobe CLI │ 本地视频文件+指纹 │ libmpv 内嵌播放器 / 系统默认播放器
```

---

## 5. 关键设计

### 5.1 元数据自动分析（FFprobe）

- 调用 `ffprobe -v quiet -print_format json -show_format -show_streams <file>`
- 提取：时长、容器、文件大小、总码率、视频流（编码、宽高、帧率、像素格式、码率、时长）、音频流（编码、采样率、声道、码率）
- 只填技术参数，**不做文件名智能解析**

### 5.2 数据模型（SQLite）

- `entries`：id、编号(code)、标题、时长、宽、高、帧率、视频编码、音频编码、码率、文件大小、容器、路径、指纹、状态、创建/更新时间等
- `people`：id、姓名、角色（actor / director）
- `categories`：id、名称
- `entry_people`、`entry_categories`：多对多关联
- `entries_fts`：FTS5 虚表，用于编号/标题等全文搜索
- 索引：code、people.name、categories.name、时长/分辨率等筛选列；WAL 模式

### 5.3 文件追踪与自动重定位

- 每条记录保存：`路径`、`大小`、`修改时间`、`内容指纹`
- 指纹：文件大小 + 文件首尾各 1MB 的 xxHash（小文件整体哈希），毫秒级完成；可选后台补全量哈希
- 状态：`在线 / 丢失`；应用启动时检查路径，丢失即标记
- 重定位：扫描历史媒体目录或用户指定目录 → 先按大小筛候选 → 比对指纹 → 命中后更新路径；改名、跨目录移动都能找回
- 后续可选接入 `FileSystemWatcher` 实时追踪

### 5.4 搜索

- 多条件组合：演员、导演、类别、编号、时长区间、分辨率、编码、文件状态等
- 文本走 FTS5，关联条件走 JOIN + 索引，结果分页/虚拟滚动

### 5.5 应用内播放（libmpv，硬性要求）

- **嵌入方式**：Avalonia `NativeControlHost` 创建原生子窗口（Windows HWND / macOS NSView），把句柄作为 `wid` 传给 libmpv；mpv 负责解码、硬解、音频、字幕、OSD、音画同步
- **硬件解码**：`hwdec=auto-safe`（Windows D3D11VA / macOS VideoToolbox / Linux VAAPI）
- **点击时间轴任意位置播放**：单击 → `mpv seek <时间> absolute+exact` → 播放（原本暂停则开始播放）；播放头由 `time-pos` 属性回传驱动
- **拖拽 scrub**：拖拽中用关键帧快速 seek（或代理帧），松手后精确 seek
- **播放源切换**：代理存在且画质档位选 720p/1080p 时用代理；否则、代理缺失或生成失败时自动回退原片；切换时保持播放位置与播放状态
- **兜底**：libmpv 打开失败（极少）→ 系统默认播放器打开
- **关键帧吸附**只作用于裁剪点，播放定位不受关键帧限制

### 5.6 代理预览（类达芬奇 Optimized/Proxy Media）

- 画质档位：`原始（原片·硬解）/ 1080p / 720p / 480p`；全局默认 + 单文件可覆盖
- 首次进入剪辑时后台生成代理：H.264 + AAC，MP4 faststart，`-vf scale=-2:720`（按档位）
- 存 `proxies/`，按内容指纹命名；原片移动/改名后仍命中；可清理/重建
- 代理保持原片时长、帧率、起点，时间轴坐标仍用原片时间，避免 seek 偏移
- **导出/合并始终读原片**，代理只服务预览、拖拽、缩略图（缩略图/波形也从代理生成，更快）
- 只做实时缩放不够：4K 卡顿瓶颈在解码，故采用「代理转码 + 播放器硬解」组合；代理是加速项，不是播放前提

### 5.7 无损裁剪与合并（核心）

- **关键帧列表**：`ffprobe -select_streams v:0 -skip_frame nokey -show_entries frame=pts_time`；时间轴只允许裁剪点吸附关键帧，切点不在关键帧时提示
- **单段裁剪**：`ffmpeg -ss <start> -to <end> -i in -map 0 -c copy -avoid_negative_ts make_zero -movflags +faststart out`
- **合并**：先探测所有片段（编码、分辨率、像素格式、帧率、时间基、音频参数）
  - 参数一致 → concat demuxer + `-c copy` 无损拼接
  - 参数不一致 → 自动降级 concat 滤镜统一重编码（x264/AAC），或提示用户先统一参数
- **多段流水线**：裁剪多段 → 按序合并；FFmpeg `-progress` 实时进度，可取消
- 时间轴缩略图条由 FFmpeg 预抽并缓存

### 5.8 备份导出与导入重建

- 单文件归档 `.mblib`（zip）：`manifest.json`（schema 版本、应用版本、导出时间）+ `library.json`（条目、演员、导演、类别、文件引用及指纹）
- 导入：空库重建新媒体库，或合并进现有库；文件引用带指纹，换机器后扫描目标目录自动重新绑定

---

## 6. 绿色目录结构（免安装、不写注册表）

```
ClipVault/
├─ ClipVault.exe            # macOS 为 ClipVault.app（目录形态）
├─ runtime/
│   ├─ ffmpeg/              # ffmpeg.exe + ffprobe.exe（随包分发）
│   └─ libmpv/              # libmpv-2.dll（Windows）/ libmpv.dylib（macOS）
├─ data/library.db          # SQLite 媒体库
├─ proxies/  thumbs/        # 代理与缩略图缓存（可删，不影响数据）
├─ backups/                 # .mblib 导出
└─ config.json              # 预览画质、自定义 ffmpeg 路径等
```

拷贝整个文件夹即可迁移；`proxies/`、`thumbs/` 可随时清理。

---

## 7. 里程碑

| 阶段 | 交付 |
|---|---|
| **M0 技术验证** | 窗口 + libmpv 硬解播放 4K 原片 + 点击时间轴 seek + 代理/原片切换 + 绿色目录打包 |
| M1 | 应用骨架 + SQLite 建表 + 入库/FFprobe 自动回填 + 增删改查 + 系统默认播放器打开 |
| M2 | 多条件搜索筛选（演员/导演/类别/编号/时长等）+ 文件追踪与重定位 |
| M3 | `.mblib` 导出 / 导入重建媒体库 |
| M4 | 剪辑台：内嵌播放器 + 代理预览（720p 可选）+ 关键帧时间轴 + 无损裁剪/合并 + 系统播放器兜底 |
| M5 | 绿色目录打包（含 ffmpeg、libmpv）、macOS 构建、大批量导入性能压测 |

---

## 8. 环境检查结果（2026-12-15 实测）

| 组件 | 状态 | 详情 |
|---|---|---|
| 操作系统 | ✅ | Windows 10.0.19045（x64） |
| .NET SDK | ✅ 已就绪 | 10.0.405（`C:\Program Files\dotnet\sdk`）；运行时 10.0.16 |
| FFmpeg / FFprobe | ✅ 已就绪 | 9.0.2-full build，`C:\applications\ffmpeg\bin\ffmpeg.exe`、`ffprobe.exe`（已在 PATH） |
| mpv（独立播放器） | ✅ 已安装 | v0.42.0-269-gafd386480，`C:\applications\mpv\mpv.exe` |
| **libmpv-2.dll** | ❌ 项目缺少 | 标准位置未找到；`C:\applications\SubtitleEdit\libmpv-2.dll` 有一份 v0.41.0-923（114MB）可临时开发用 |
| NuGet 源 | ✅ 可达 | nuget.org 已启用，经本机代理访问正常；首次构建会下载 Avalonia 11 等包 |
| Avalonia 模板 | 未安装（可选） | 不装也能手写工程；需要时 `dotnet new install Avalonia.Templates` |
| winget | ✅ 存在 | `%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe` |

### 需要你做的事（按优先级）

1. **下载 libmpv（唯一缺的硬依赖）**
   - 来源：mpv 官方 Windows 构建的 libmpv 包（7z）：`https://sourceforge.net/projects/mpv-player-windows/files/libmpv/`（或 shinchiro 的 mpv-winbuild-cmake Releases 里的 libmpv 压缩包）
   - 取 64 位包里的 `libmpv-2.dll`，放到：`C:\project\clipvault\runtime\libmpv\win-x64\libmpv-2.dll`
   - 同包里的 `include\mpv\client.h`、`render.h` 一并保留作 FFI 参考
   - 临时替代：先把 `C:\applications\SubtitleEdit\libmpv-2.dll` 复制过去跑通开发（版本 v0.41，正式分发前换成固定版本）
2. **（可选）安装 Avalonia 模板**
   ```
   dotnet new install Avalonia.Templates
   ```
3. **（可选）确认 NuGet 还原**：`dotnet nuget list source` 已显示 nuget.org，无需额外配置

> 说明：.NET 10 SDK 与 FFmpeg 已就绪，不需要额外安装；Avalonia 通过 NuGet 还原，无需单独安装 SDK。

---

## 9. 风险与待验证事项（M0）

- libmpv `wid` 子窗口在 Avalonia `NativeControlHost` 中的尺寸同步、DPI、焦点与弹层遮挡
- 4K 原片硬解播放 + 点击时间轴 seek 的实际延迟与稳定性
- 代理/原片切换时的位置对齐与状态恢复
- Windows 下 libmpv 版本固定与 LGPL/GPL 许可合规（libmpv 默认 GPLv2+，可编译 LGPL 版）
- macOS 后续适配：VideoToolbox 硬解、`NSView` 嵌入、签名/公证

---

## 10. 参考资料

- Avalonia：https://avaloniaui.net
- libmpv：https://mpv.io/manual/master/（client.h / render.h）
- FFmpeg：https://ffmpeg.org
- 考察过的其他方案：https://cpui.io/zh-cn/ ｜ https://gpui-kit.com ｜ https://nsh.dev
