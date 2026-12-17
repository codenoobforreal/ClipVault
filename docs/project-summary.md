# ClipVault 项目方案

> 记录时间：2026-12-15
> 状态：需求已锁定，技术栈已定稿（.NET 10、Avalonia 11、libmpv、FFmpeg CLI、SQLite）。M0 技术验证、M1 媒体库骨架、M2 多条件搜索/文件追踪重定位、M3 `.mblib` 备份导出/导入重建、M4 剪辑台与 M5 Windows 端（绿色打包、大批量导入压测）已完成，结果见 `docs/m0-report.md`–`docs/m5-report.md`。macOS 构建（M5 剩余部分）暂缓。架构评审后的首个深化项（媒体进程 module）已完成，见 `docs/media-process-module.md`。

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
| 无原片建条目 | 没有视频文件也能按已知元数据建立占位条目；标题留空时写入递增的占位标题（至少三位、溢出扩位、删除后不回收），状态为待关联 |
| 未知标题原片 | 原片标题乱码或无意义时仍可入库，写占位标题并保留原始文件名，随后可录入真实标题 |
| 原片关联 | 占位条目拿到文件后关联本地视频，回填技术参数并转为在线；同一原片不允许关联到两个条目 |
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
- **播放源切换**：选中代理档位且对应代理已存在时用代理；否则、代理缺失或生成失败时自动回退原片；切换时保持播放位置与播放状态
- **兜底**：libmpv 打开失败（极少）→ 系统默认播放器打开
- **关键帧吸附**只作用于裁剪点，播放定位不受关键帧限制

### 5.6 代理预览（类达芬奇 Optimized/Proxy Media）

- 画质档位：`原始（原片·硬解）/ 1080p / 720p / 480p`；全局默认 + 单文件可覆盖
- 代理按需生成：打开文件或进入剪辑时只播放原片，不自动生成；用户选择代理档位时才后台生成 H.264 + AAC、MP4 faststart、`-vf scale=-2:720`（按档位）
- 存 `proxies/`，按内容指纹命名；原片移动/改名后仍命中；可清理/重建
- 代理保持原片时长、帧率、起点，时间轴坐标仍用原片时间，避免 seek 偏移
- **导出/合并始终读原片**，代理只服务预览、拖拽、缩略图（缩略图/波形也从代理生成，更快）
- 只做实时缩放不够：4K 卡顿瓶颈在解码，故采用「代理转码 + 播放器硬解」组合；代理是加速项，不是播放前提

### 5.7 无损裁剪与合并（核心）

- **关键帧列表**：`ffprobe -select_streams v:0 -skip_frame nokey -show_entries frame=pts_time`；时间轴只允许裁剪点吸附关键帧，切点不在关键帧时提示
- **单段裁剪**：`ffmpeg -ss <start> -to <end> -i in -map 0 -c copy -avoid_negative_ts make_zero -movflags +faststart out`
- **合并**：先探测所有片段（编码、分辨率、像素格式、帧率、时间基、音频参数）
  - 参数一致 → concat demuxer + `-c copy` 无损拼接
  - 参数不一致 → 拒绝合并，列出差异字段并提示用户先统一参数（不做重编码）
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
│   ├─ ffmpeg/              # ffmpeg.exe + ffprobe.exe + shared 运行时 DLL（随包分发）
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
| **M0 技术验证（已完成）** | 窗口、libmpv 硬解播放 4K 原片、时间轴点击与拖拽 seek、按需代理档位与失败回退、绿色目录打包 |
| **M1（已完成）** | 应用骨架 + SQLite 建表 + 入库/FFprobe 自动回填 + 增删改查 + 系统默认播放器打开 |
| **M2（已完成）** | 多条件搜索筛选（演员/导演/类别/编号/时长等）+ 文件追踪与重定位 |
| **M3（已完成）** | `.mblib` 导出 / 导入重建媒体库 |
| **M4（已完成）** | 剪辑台：内嵌播放器 + 代理预览（720p 可选）+ 关键帧时间轴缩略图条 + 无损裁剪/合并（参数不一致拒绝合并并反馈差异）+ 系统播放器兜底 |
| **M5（Windows 部分已完成）** | 绿色目录打包（含 ffmpeg、libmpv、版本清单与打包校验）、大批量导入性能压测、单事务批量入库。macOS 构建暂缓 |

---

## 8. 环境与依赖（2026-12-15 实测）

| 组件 | 状态 | 详情 |
|---|---|---|
| 操作系统 | 可用 | Windows 10.0.19045，x64 |
| .NET SDK | 已安装 | 10.0.405，位于 `C:\Program Files\dotnet\sdk`；运行时 10.0.16 |
| FFmpeg 与 FFprobe | 随包 shared 构建 | `runtime/ffmpeg/` 为 FFmpeg 7.1 full_build-shared（GPLv3，含 `libx264`、AAC 与常用解封装/解码器）；开发机 PATH 另有 9.0.2-full build |
| libmpv | 随包 LGPL 构建 | `runtime/libmpv/win-x64/libmpv-2.dll`，client API 2.x，zhongfly LGPL 构建 2026-12-15（mpv `9880c3f7a5`），SHA-256 见 `runtime/libmpv/README.md` |
| NuGet 源 | 可用 | nuget.org 已启用，经本机代理访问正常；Avalonia 11 等包已还原 |
| 辅助脚本运行时 | 零额外依赖 | `scripts/` 与 `.agents/` 下的脚本均为 C# file-based app（`dotnet run <脚本>.cs`），只依赖 .NET SDK；不再需要 Python、Git Bash 或 PowerShell 脚本运行时 |

待办：

- 正式分发前保留 FFmpeg（GPLv3）与 libmpv（LGPL 构建）的许可与源码声明。
- Avalonia 模板未安装。项目使用手写工程文件，不需要模板。

---

## 9. 风险与后续验证

M0 已验证以下风险，结果见 `docs/m0-report.md`：

- libmpv `wid` 子窗口在 Avalonia `NativeControlHost` 中的创建、尺寸、焦点，以及 `supportedOS` 清单问题。
- 4K H.264 和 HEVC Main10 硬解播放、点击时间轴 seek、拖拽关键帧预览和松手精确 seek。
- 代理档位按需生成、切换时保持位置和暂停状态、失败回退原片。
- 绿色目录独立运行和 `CLIPVAULT_ROOT` 隔离数据根目录。

仍待处理：

- libmpv 版本固定与 LGPL 或 GPL 许可合规。libmpv 默认 GPLv2+，闭源分发需要 LGPL 构建。
- 混合 DPI 多屏和 125%、150% 缩放未验证。
- macOS 适配：VideoToolbox 硬解、`NSView` 嵌入、签名与公证（暂缓）。
- 正式分发前固定 libmpv 官方构建并确认 LGPL/GPL 合规；混合 DPI、跨机迁移与真实上千大文件 FFprobe 批量导入未实测。

---

## 10. 参考资料

- Avalonia：https://avaloniaui.net
- libmpv 手册：https://mpv.io/manual/master/
- libmpv Windows 构建：https://sourceforge.net/projects/mpv-player-windows/files/libmpv/
- FFmpeg：https://ffmpeg.org
- 其他评估方案：https://cpui.io/zh-cn/，https://gpui-kit.com，https://nsh.dev
