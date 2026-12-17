# ClipVault

ClipVault 是 Windows 桌面端的本地视频媒体库和无损剪辑工具，离线运行，免安装。当前完成 M0 技术验证、M1 媒体库骨架、M2 多条件搜索筛选/文件追踪重定位、M3 `.mblib` 备份导出/导入重建、M4 剪辑台与 M5 Windows 端绿色打包/大批量导入压测：应用内播放 4K 原片、按需代理、SQLite 媒体库、FFprobe 自动回填、元数据增删改查、系统默认播放器打开、多条件筛选、丢失原片重定位、备份导出与导入重建、关键帧裁剪点、缩略图时间轴、无损裁剪、多段无损合并（参数不一致拒绝并反馈差异）、系统播放器兜底、含 FFmpeg/libmpv/SQLite 的绿色目录与事务化批量入库。FFmpeg/FFprobe 进程调用已收进统一的媒体进程 module（真实进程与 fake runner 双 adapter，见 [docs/media-process-module.md](docs/media-process-module.md)）；播放器片尾停在末帧时显示「重播 / 已播放完毕」并可从片尾用按钮或空格从头重播。剩余 macOS 构建见 [docs/project-summary.md](docs/project-summary.md)。

## 当前状态

| 模块 | 状态 |
|---|---|
| 应用内播放：libmpv 子窗口嵌入、D3D11VA 硬件解码 | 已完成（M0） |
| 时间轴点击与拖拽 seek：单击精确跳转并播放，拖拽关键帧预览 | 已完成（M0） |
| 画质档位：原始、1080p、720p、480p，代理按需生成，失败自动回退原片 | 已完成（M0） |
| 绿色目录打包：自包含运行时、FFmpeg 与 libmpv 随包分发 | 已完成（M0） |
| 媒体库骨架、SQLite 建表、FFprobe 自动回填、元数据录入与增删改查、系统播放器打开 | 已完成（M1） |
| 无原片占位条目：手工建条目、占位标题递增编号、乱码标题入库、后续关联原片与备份还原 | 已完成 |
| 多条件搜索筛选（关键词/演员/导演/类别/编号/时长/分辨率/编码/状态，分页）、文件追踪与重定位 | 已完成（M2） |
| `.mblib` 备份导出与导入重建（空库重建/覆盖重建/合并导入、指纹自动重绑定） | 已完成（M3） |
| 剪辑台：关键帧时间轴 + 缩略图条、无损裁剪、多段无损合并（参数不一致拒绝并反馈差异）、剪辑中代理预览、系统播放器兜底 | 已完成（M4） |
| 绿色目录打包（含 ffmpeg、libmpv、版本清单与打包校验） | 已完成（M5 Windows） |
| 大批量导入性能压测与单事务批量入库 | 已完成（M5 Windows） |
| 媒体进程 module：FFmpeg/FFprobe 统一进程 seam、进度解析、取消杀进程树与临时输出原子提交 | 已完成（架构深化） |
| 片尾结束态与重播：重播按钮、已播放完毕徽标、进度吸附总时长、空格/按钮重播回归 | 已完成（修复，见 docs/eof-replay-fix.md） |
| macOS 构建（VideoToolbox、NSView、签名公证） | 未开始（暂缓） |

## 环境要求

- Windows 10 或 Windows 11，x64。
- .NET 11 SDK（11.0.101+，STS），用于构建。
- FFmpeg 7.1 full shared 构建（GPLv3，含 `libx264`、AAC 与常用解封装/解码器，随包文件位于 `runtime/ffmpeg/`：`ffmpeg.exe`、`ffprobe.exe` 及 `av*/sw*/postproc` 运行时 DLL）。开发运行时依次从 `config.json`、`runtime/ffmpeg/`、`PATH` 查找；打包时优先复制仓库 `runtime/ffmpeg/` 或 `FFMPEG_DIR` 指定目录。
- libmpv 2.x 的 `libmpv-2.dll`，放在 `runtime/libmpv/win-x64/libmpv-2.dll`。该文件不入库，获取方式见 [runtime/libmpv/README.md](runtime/libmpv/README.md)。
- 4K 原片的应用内播放依赖 GPU 硬件解码。验证环境使用 AMD Radeon RX 6500 XT，解码后端为 D3D11VA。
- 辅助脚本零额外前置：`scripts/` 与 `.agents/` 下全部脚本都是 C# file-based app（`dotnet run <脚本>.cs -- <参数>`），只依赖上面的 .NET SDK，不需要 Python、Git Bash 或 PowerShell 脚本运行时。

## 快速开始

1. 放置 `libmpv-2.dll` 到 `runtime/libmpv/win-x64/libmpv-2.dll`；在 `runtime/ffmpeg/` 放置 FFmpeg 7.1 full shared（或确保 `PATH` 中有 `ffmpeg.exe` / `ffprobe.exe`）。推荐直接运行 `dotnet run scripts/fetch-runtime.cs`：固定 URL + SHA-256 校验、GitHub 走 gh-proxy 镜像回退、FFmpeg 成套安装。仓库已使用的二进制与 SHA-256 记录见 `runtime/libmpv/README.md` 和下文绿色目录说明。
2. 构建 Debug 版本。

   多工作树开发：`dotnet run scripts/worktree-add.cs -- <分支名>` 创建 `../clipvault-dev/<分支名>` 并自动链接主工作树的 `runtime/ffmpeg`、`runtime/libmpv/win-x64` 与 `testdata/*.mp4`；已有工作树用 `dotnet run scripts/link-assets.cs` 补链，不必复制二进制。

   ```bash
   dotnet build src/ClipVault/ClipVault.csproj -c Debug
   ```

3. 生成测试视频。脚本需要带 libx264 和 libx265 的 FFmpeg。`testdata/*.mp4` 不入库。

   ```bash
   dotnet run scripts/make-testdata.cs
   ```

   脚本生成两个 4K 测试片：`testdata/clip_4k_h264.mp4`（12 秒，H.264 High，AAC）和 `testdata/clip_4k_hevc10.mp4`（8 秒，HEVC Main10，无音频）。

4. 打开应用或直接打开一个视频。

   ```bash
   # 启动到媒体库
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe
   # 打开视频：自动入库并进入播放器
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe testdata/clip_4k_h264.mp4
   ```

   不带参数启动时进入**媒体库**视图：左侧条目列表，右侧录入编号、标题、演员、导演、类别并保存，可重新探测、在应用内播放、用系统默认播放器打开或删除条目（不删除原片）。筛选栏支持关键词（FTS5 + 子串兜底）、编号、演员、导演、类别、时长区间、分辨率、视频/音频编码、文件状态组合筛选，结果分页「加载更多」。原片移动或改名后，刷新/启动会标记为丢失；点击「重定位历史目录」扫描所有条目原片所在目录，或「重定位目录…」选择目录（选中丢失条目时只重定位该条目）按大小预筛 + 内容指纹比对找回原片。工具栏「导出备份…」把媒体库导出为单文件 `.mblib`（zip：`manifest.json` + `library.json`，不含视频）；「导入备份 ▾」支持合并导入（按编号/内容指纹去重并合并元数据）或清空重建媒体库，导入后新条目原片缺失时可选择目标目录自动扫描重绑定。点击「入库视频…」可多选视频入库；把视频拖入窗口或点击播放器的「打开视频」也会自动入库，已在媒体库中的原片（按路径或内容指纹识别）直接复用条目不重复创建。数据库为 `data/library.db`（SQLite，WAL，FTS5）。

   「新建条目」可在没有视频文件时只录入元数据：标题留空会写入「未知视频001」形式的占位标题，编号全库递增、至少三位、溢出扩位、删除后不回收，状态为待关联。原片标题乱码/无意义时也会先入库并写占位标题，原文件名单独保留，之后在详情页改成真实标题即可。拿到文件后用详情页「关联本地文件…」回填技术参数；占位条目随 `.mblib` 一并备份还原。筛选栏「条目标记」可只看无原片或标题待补全的条目。

   打开视频后窗口按原片播放。工具栏的 **打开视频** 按钮和 **画质档位** 下拉框控制打开与预览档位。视频区下方是时间轴，单击任意位置会精确跳转并开始播放，拖拽会按关键帧预览，松手后精确跳转。空格切换播放和暂停，← 和 → 分别后退或前进 5 秒。播放到片尾时停在最后一帧，按钮变为「重播」、徽标追加「已播放完毕」、进度显示总时长；点击「重播」或按空格从头重新播放。

   点击工具栏 **剪辑**（或媒体库条目详情的 **剪辑**）进入剪辑台：时间轴变为带缩略图条的关键帧时间轴，右侧面板用「起点 = 播放头（吸附）」「终点 = 播放头（吸附）」设置裁剪点并「添加片段」；片段按列表顺序导出，单段走无损裁剪，多段参数一致走无损合并；参数不一致时拒绝合并并反馈差异字段，提示先统一参数。剪辑中仍可切换 720p/1080p/480p 代理预览；「系统播放器打开原片」或应用内播放失败时使用系统默认播放器兜底。

5. 运行自测。每个场景的检查项数量由 helper 的 `EXPECTED_CHECKS` 在运行时断言并打印（`selftest: PASS checks=N/M`），本文不复述具体条数；M5 的合成条目数用 `--selftest-m5-count N` 调整（默认值见 `--help`）。媒体库相关自测使用独立临时数据库与目录，不污染正式媒体库；M4/M5 与媒体进程自测的导出/夹具写入临时目录并在结束时清理。

   ```bash
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-library testdata/clip_4k_h264.mp4 --selftest-report testdata/m1-selftest-library.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-m2 testdata/clip_4k_h264.mp4 --selftest-report testdata/m2-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-m3 testdata/clip_4k_h264.mp4 --selftest-report testdata/m3-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-m4 testdata/clip_4k_h264.mp4 --selftest-report testdata/m4-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-m5 testdata/clip_4k_h264.mp4 --selftest-report testdata/m5-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-media testdata/clip_4k_h264.mp4 --selftest-report testdata/media-process-selftest.json
   src/ClipVault/bin/Debug/<TargetFramework>/ClipVault.exe --selftest-eof testdata/clip_4k_h264.mp4 --selftest-report testdata/eof-playback-selftest.json
   ```

   | 参数 | 作用 |
   |---|---|
   | `--selftest <视频>` | 播放链路自测（加载、硬解、时间轴、快捷键、代理与回退） |
   | `--selftest-library <视频>` | 媒体库自测（建表、WAL/FTS5、入库回填、元数据增删改查、编号唯一、文件状态、界面绑定与播放器衔接、文件选择器入口、窗口拖放、删除确认对话框、入库模块（探测失败仍入库、指纹失败报错、重复入库复用）、系统默认播放器边界与真实外部播放器进程） |
   | `--selftest-m2 <视频>` | M2 自测（多条件搜索筛选、分页、界面筛选栏、文件追踪标记、历史/指定目录重定位、指纹防误配、界面重定位入口） |
   | `--selftest-m3 <视频>` | M3 自测（`.mblib` 导出结构与空库导出、重建/合并导入、去重与元数据并集、坏包校验、缺失标记、导入时目录自动重绑定、界面导出/导入/确认对话框） |
   | `--selftest-m4 <视频>` | M4 自测（剪辑台、关键帧吸附与校验、缩略图条缓存、片段增删、剪辑中 720p 代理预览、单段无损裁剪、参数一致无损合并、参数不一致拒绝合并并反馈差异、导出取消、剪辑规划导出前置校验、真实外部播放器进程、退出剪辑台、系统播放器自动兜底） |
   | `--selftest-m5 <视频>` | M5 压测自测（1000 条合成批量入库/去重、元数据与 FTS、搜索与分页、状态刷新、备份导出/重建导入、20 个真实小视频界面批量入库） |
   | `--selftest-m5-count <N>` | 调整 M5 压测合成条目数（默认 1000，允许 100–20000） |
   | `--selftest-media <视频>` | 媒体进程 module 真实 adapter 集成冒烟（ffmpeg 进度解析/非零退出/取消杀进程树与临时输出清理；fake adapter、探测/关键帧/代理/缩略图/剪辑命令与播放源状态机已下沉到常跑单测 `MediaModuleTests`） |
   | `--selftest-eof <视频>` | 片尾状态与重播自测（片尾停在末帧并显示「重播 / 已播放完毕」、进度 12.00/12.00、片尾按空格重播、片尾点击播放按钮重播、mpv 日志无错误） |
   | `--start-edit` | 与启动视频参数一起使用：打开视频并自动进入剪辑台（GUI 截图用） |
   | `--selftest-proxy-height <高度>` | 指定自测的代理档位，取值为 480、720 或 1080，默认 720 |
   | `--selftest-proxy-failure` | 运行失败回退检查：代理生成失败后回到原片并保持播放 |
   | `CLIPVAULT_ROOT=<目录>` | 把 `config.json`、`data/clipvault.log`、`data/library.db`、`proxies/`、`thumbs/` 等写到指定目录。工具仍从捆绑目录、配置覆盖或 PATH 查找 |

6. 打包绿色目录。产物是 `dist/ClipVault/`，整个目录复制即可运行。脚本优先从仓库 `runtime/ffmpeg/`（其次 `FFMPEG_DIR` 或 `PATH`）复制 `ffmpeg.exe`、`ffprobe.exe` 及 shared 构建的运行时 DLL，并从 `LIBMPV_DLL` 或 `runtime/libmpv/win-x64/libmpv-2.dll` 复制 libmpv；应用本身以自包含、裁剪、ReadyToRun、单文件压缩方式发布。打包后生成 `runtime/VERSIONS.txt`（应用/FFmpeg/libmpv/SQLite 版本与哈希）并校验必需文件与可写目录，产物约 295 MB。

   ```bash
   dotnet run scripts/pack.cs
   dist/ClipVault/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest-packaged.json
   ```

7. 生成用户视角 zip 包（随发布流程执行，供普通用户走完整"下载 → 解压 → 运行"链路）。先给发布提交打 tag，再运行 `scripts/pack-zip.cs`：它复用 `pack.cs` 的绿色目录，压缩为 `dist/ClipVault-v<tag>.zip`（如 `ClipVault-v0.1.3.zip`），zip 内顶层是 `ClipVault/` 目录，解压即用。版本取当前 HEAD 上的 tag，严格等于发布 tag；HEAD 没打 tag 会报错要求先打 tag。csproj 的 `<Version>` 已漂移，不作版本依据。仅当对应 zip 不存在或失效时才重新构建压缩，否则秒级跳过；每次成功后清理旧包，`dist/` 下始终只有一个 zip。反馈问题时报 zip 文件名里的 tag 即可对上发布历史与说明。

   ```bash
   git tag -a vX.Y.Z -m "vX.Y.Z"
   dotnet run scripts/pack-zip.cs
   # 产物：dist/ClipVault-vX.Y.Z.zip（唯一一个，随发布更新）
   ```

## 验证脚本

静态门禁只有一条命令：`dotnet run scripts/gate.cs -- --fast`。它跑防复发规则、严格构建（`AnalysisMode=Recommended`，警告即错误）和三个工程的 `dotnet format --verify-no-changes`。

提交或打包前改用 `-- --full`。它在上面基础上追加：裁剪分析（`EnableTrimAnalyzer`，对应打包的 `PublishTrimmed`）、测试（纯逻辑、无窗口流程与 Headless 界面）、真实窗口端到端冒烟（`--selftest` 的 default、eof、proxy-failure 三个高风险低成本场景）、依赖漏洞审计、`packages.lock.json` 锁文件检查、性能阈值（冷启动中位数与工作集）。端到端冒烟与性能阈值需要桌面会话、`runtime/` 工具和 `testdata/clip_4k_h264.mp4`（缺少测试片时先运行 `dotnet run scripts/make-testdata.cs`）。`library`、`m2`、`m3`、`m4`、`m5` 的窗口壳流程依赖外部播放器进程或耗时较长，留到发布前用验证脚本全量执行。

`.githooks/` 里有两个 hook：`pre-commit` 跑防复发规则（秒级，只做静态检查），`commit-msg` 校验中文提交主题。克隆后启用一次：`git config core.hooksPath .githooks`。质量关口全部在本地：合并进 `main` 前跑 `-- --fast`，提交或打包前跑 `-- --full`，绿了才合。远端只做 `main` 的备份推送（SSH deploy key），连不上就第二天再试；GitHub 上没有任何自动化，断网不影响开发、合并与发布。

测试分两层，均与主工程同一严格档：

- `tests/ClipVault.Tests/`（MSTest 4）：纯逻辑单测（ffmpeg 进度解析、关键帧吸附/剪辑规划、名称解析、内容指纹、config.json、搜索条件、主视图模型播控/反馈状态）、常跑媒体库/备份/媒体模块单测（合成文件 + fake adapter：入库 CRUD/FTS/编号唯一、重定位、占位条目、备份往返/坏包、探测/代理/缩略图/剪辑命令与播放源状态机）加上无窗口流程验证（直接驱动 `Verification/` 模块跑媒体库核心、搜索重定位、备份导入、媒体进程与批量压测，独立临时库与目录，不启动窗口和 libmpv）。缺少 `testdata/clip_4k_h264.mp4` 或 `runtime/ffmpeg` 时流程测试标记为跳过；M5 批量压测需设置 `CLIPVAULT_RUN_BENCHMARK=1` 才运行。
- `tests/ClipVault.HeadlessTests/`（xUnit v3 + `Avalonia.Headless.XUnit`）：在内存中加载真实 `App.axaml`、主窗口与媒体库视图，覆盖 XAML 编译绑定、播控按钮派生状态、Ctrl+L 快捷键、文本框双向输入与可见性绑定，不需要可见窗口、libmpv 或 GPU。

需要窗口壳、真实播放器与真实外部进程的端到端行为仍由下面的 `--selftest` 场景证明。视觉回归（截图像素基线）按需再引入；Appium 真窗口 UI 测试不引入，避免与 `--selftest` 重复并增加 Node/驱动依赖。

`.agents/skills/verify-clipvault/` 提供命令行的验证入口、窗口截图和特性地图。常用命令如下：

```bash
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name h264
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --video testdata/clip_4k_h264.mp4 --out .artifacts/verify-clipvault/demo/opened.png
```

证据写到 `.artifacts/verify-clipvault/`，该目录已被 git 忽略。完整命令表、证据格式和每个功能的操作步骤见 [.agents/skills/verify-clipvault/SKILL.md](.agents/skills/verify-clipvault/SKILL.md) 和 [.agents/skills/verify-clipvault/features/README.md](.agents/skills/verify-clipvault/features/README.md)。

## 绿色目录结构

打包后的目录如下。应用不写注册表，也不写 AppData。`proxies/`、`thumbs/`（缩略图条缓存）和 `backups/`（`.mblib` 导出目录）可随时清理。

```text
ClipVault/
├─ ClipVault.exe        # 单文件自包含应用（裁剪 + ReadyToRun + 压缩）
├─ e_sqlite3.dll
├─ libSkiaSharp.dll
├─ libHarfBuzzSharp.dll
├─ av_libglesv2.dll
├─ runtime/
│  ├─ VERSIONS.txt      # 打包版本与 SHA-256 清单
│  ├─ ffmpeg/           # ffmpeg.exe + ffprobe.exe + shared 运行时 DLL
│  └─ libmpv/win-x64/   # libmpv-2.dll
├─ data/
│  ├─ clipvault.log
│  └─ library.db        # SQLite 媒体库（WAL 伴随 -wal / -shm）
├─ proxies/             # 代理缓存（按需生成）
├─ thumbs/              # 时间轴缩略图条缓存（<内容指纹>_strip.jpg）
├─ backups/             # .mblib 导出目录
└─ config.json
```

`config.json` 的字段如下。路径字段为 `null` 时按捆绑目录和 `PATH` 查找工具。`defaultQuality` 可设为 `source`、`1080p`、`720p` 或 `480p`。

| 字段 | 含义 |
|---|---|
| `ffmpegPath` | 自定义 `ffmpeg.exe` 路径 |
| `ffprobePath` | 自定义 `ffprobe.exe` 路径 |
| `libmpvPath` | 自定义 `libmpv-2.dll` 路径 |
| `defaultQuality` | 启动时的预览档位 |

## 目录说明

| 路径 | 内容 |
|---|---|
| `src/ClipVault/` | Avalonia 12 应用源码 |
| `src/ClipVault/Backup/` | `.mblib` 备份模型、导出、校验与导入编排 |
| `src/ClipVault/Editing/` | 剪辑模型、关键帧吸附校验、片段探测、无损裁剪/合并导出 |
| `src/ClipVault/Library/` | SQLite 媒体库存储、条目模型、搜索、重定位与系统默认播放器 |
| `src/ClipVault/Media/` | 媒体进程 module（`MediaProcess.cs`，FFmpeg/FFprobe 统一 seam）、FFprobe 探测、关键帧列表、快速指纹、代理与缩略图条服务 |
| `src/ClipVault/Playback/` | libmpv P/Invoke 和播放器封装 |
| `src/ClipVault/Controls/` | 原生视频宿主和自绘时间轴 |
| `src/ClipVault/Views/` | 主窗口、媒体库视图、剪辑台与各里程碑 `--selftest*` 自测 |
| `src/ClipVault/Config/` | `config.json` 读写 |
| `scripts/` | 测试视频生成、绿色打包、取运行时、静态门禁与防复发规则脚本（均为 C# file-based app） |
| `tests/ClipVault.Tests/` | MSTest 纯逻辑单测与无窗口流程验证（严格档与主工程一致） |
| `tests/ClipVault.HeadlessTests/` | Avalonia Headless 界面测试（真实 XAML 编译绑定、输入模拟，不依赖窗口/libmpv/GPU） |
| `testdata/` | M0–M5 与媒体进程 module 自测/回归 JSON 记录；`*.mp4` 由脚本重建 |
| `docs/` | 项目方案与验证报告 |
| `docs/agents/` | agent 工作约定：问题跟踪、标签和领域文档 |
| `docs/releases/` | 版本发布说明（`vX.Y.Z.md`），随本地发布流程创建 |
| `.agents/skills/verify-clipvault/` | 项目验证技能与特性地图 |
| `runtime/libmpv/` | libmpv 放置说明 |

## 文档

- [docs/project-summary.md](docs/project-summary.md)：需求、技术选型、架构、关键设计与里程碑。
- [docs/m0-report.md](docs/m0-report.md)：M0 验证结果、已修复问题和已知限制。
- [docs/m1-report.md](docs/m1-report.md)：M1 媒体库实现、自测结果与已知限制。
- [docs/m2-report.md](docs/m2-report.md)：M2 搜索筛选与重定位实现、自测结果与已知限制。
- [docs/m3-report.md](docs/m3-report.md)：M3 `.mblib` 备份导出与导入重建实现、自测结果与已知限制。
- [docs/m4-report.md](docs/m4-report.md)：M4 剪辑台（无损裁剪/合并、缩略图条、代理预览、系统播放器兜底）实现、自测结果与已知限制。
- [docs/m5-report.md](docs/m5-report.md)：M5 Windows 绿色打包与大批量导入压测的结果、指标与已知限制（macOS 暂缓）。
- [docs/media-process-module.md](docs/media-process-module.md)：架构深化——媒体进程 module 的 interface、双 adapter、自测结果与已知限制。
- [AGENTS.md](AGENTS.md)：协作 agent 使用的命令和仓库约定。
- [.agents/skills/verify-clipvault/SKILL.md](.agents/skills/verify-clipvault/SKILL.md)：验证命令与证据规范。
- [runtime/libmpv/README.md](runtime/libmpv/README.md)：libmpv 二进制放置说明。

## 第三方组件与许可

本仓库不提交 FFmpeg 和 libmpv 二进制。FFmpeg 按所用构建的许可分发。libmpv 默认按 GPLv2+ 分发；对外分发前需要固定版本并确认许可，闭源分发需要使用 LGPL 构建。
