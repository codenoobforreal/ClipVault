# ClipVault

ClipVault 是 Windows 桌面端的本地视频媒体库和无损剪辑工具，离线运行，免安装。Windows 界面使用 WinUI 3（Windows App SDK 2.7 slim 引用 + Win2D，unpackaged + NativeAOT），核心层与界面分离在 `src/ClipVault.Core`。当前完成 M0 技术验证、M1 媒体库骨架、M2 多条件搜索筛选/文件追踪重定位、M3 `.mblib` 备份导出/导入重建、M4 剪辑台与 M5 Windows 端绿色打包/大批量导入压测：应用内播放 4K 原片、按需代理、SQLite 媒体库、FFprobe 自动回填、元数据增删改查、系统默认播放器打开、多条件筛选、丢失原片重定位、备份导出与导入重建、关键帧裁剪点、缩略图时间轴、无损裁剪、多段无损合并（参数不一致拒绝并反馈差异）、系统播放器兜底、含 FFmpeg/libmpv/SQLite 的绿色目录与事务化批量入库。FFmpeg/FFprobe 进程调用已收进统一的媒体进程 module（真实进程与 fake runner 双 adapter，见 [docs/media-process-module.md](docs/media-process-module.md)）；播放器片尾停在末帧时显示「重播 / 已播放完毕」并可从片尾用按钮或空格从头重播。剩余 macOS 构建见 [docs/project-summary.md](docs/project-summary.md)。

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
| 字段跳转与导航：列表/详情/主页可点字段进入分页范围结果页、可点击面包屑路径、每页 25/50/100 可选、实体/人员页「查看全部作品」| 已完成（导航与字段补缺） |
| 数据库 schema v5：观看进度、最近剪辑、语言/字幕语言、历史文件位置表；备份 v4 携带新字段 | 已完成（字段审计补缺，见 docs/database-field-audit.md） |
| `.mblib` 备份导出与导入重建（空库重建/覆盖重建/合并导入、指纹自动重绑定） | 已完成（M3） |
| 剪辑台：关键帧时间轴 + 缩略图条、无损裁剪、多段无损合并（参数不一致拒绝并反馈差异）、剪辑中代理预览、系统播放器兜底 | 已完成（M4） |
| 绿色目录打包（含 ffmpeg、libmpv、版本清单与打包校验） | 已完成（M5 Windows） |
| 大批量导入性能压测与单事务批量入库 | 已完成（M5 Windows） |
| 媒体进程 module：FFmpeg/FFprobe 统一进程 seam、进度解析、取消杀进程树与临时输出原子提交 | 已完成（架构深化） |
| 片尾结束态与重播：重播按钮、已播放完毕徽标、进度吸附总时长、空格/按钮重播回归 | 已完成（修复，见 docs/eof-replay-fix.md） |
| macOS 构建（VideoToolbox、NSView、签名公证） | 未开始（暂缓） |

## 环境要求

- Windows 10 或 Windows 11，x64；WinUI 3 壳以 unpackaged + `WindowsAppSDKSelfContained` 发布，无需单独安装 Windows App Runtime；构建用 .NET 11 SDK（11.0.101+，STS）。辅助脚本零额外前置：`scripts/` 与 `.agents/` 下全部脚本都是 C# file-based app（`dotnet run <脚本>.cs -- <参数>`），只依赖上面的 .NET SDK，不需要 Python、Git Bash 或 PowerShell 脚本运行时。
- FFmpeg 7.1 full shared 构建（GPLv3，含 `libx264`、AAC 与常用解封装/解码器，随包文件位于 `runtime/ffmpeg/`：`ffmpeg.exe`、`ffprobe.exe` 及 `av*/sw*/postproc` 运行时 DLL）；开发运行时依次从 `config.json`、`runtime/ffmpeg/`、`PATH` 查找，打包时优先复制仓库 `runtime/ffmpeg/` 或 `FFMPEG_DIR` 指定目录。libmpv 2.x 的 `libmpv-2.dll` 放在 `runtime/libmpv/win-x64/libmpv-2.dll`（不入库，获取方式见 [runtime/libmpv/README.md](runtime/libmpv/README.md)）；4K 原片应用内播放依赖 GPU 硬件解码，验证环境使用 AMD Radeon RX 6500 XT，解码后端 D3D11VA。

## 快速开始

1. 放置 `libmpv-2.dll` 到 `runtime/libmpv/win-x64/libmpv-2.dll`；在 `runtime/ffmpeg/` 放置 FFmpeg 7.1 full shared（或确保 `PATH` 中有 `ffmpeg.exe` / `ffprobe.exe`）。推荐直接运行 `dotnet run scripts/fetch-runtime.cs`：固定 URL + SHA-256 校验、GitHub 走 gh-proxy 镜像回退、FFmpeg 成套安装。仓库已使用的二进制与 SHA-256 记录见 `runtime/libmpv/README.md` 和下文绿色目录说明。
2. 构建 Debug 版本：`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`。多工作树开发：`dotnet run scripts/worktree-add.cs -- <分支名>` 在主工作树内创建 `.artifacts/worktrees/<分支名>`（git 忽略、沙箱可写）并自动链接主工作树的 `runtime/ffmpeg`、`runtime/libmpv/win-x64` 与 `testdata/*.mp4`；已有工作树用 `dotnet run scripts/link-assets.cs` 补链，不必复制二进制；合并后清理用 `dotnet run scripts/worktree-remove.cs -- <分支名>`。
3. 生成测试视频：`dotnet run scripts/make-testdata.cs`。脚本需要带 libx264 和 libx265 的 FFmpeg；`testdata/*.mp4` 不入库，脚本生成两个 4K 测试片：`testdata/clip_4k_h264.mp4`（12 秒，H.264 High，AAC）和 `testdata/clip_4k_hevc10.mp4`（8 秒，HEVC Main10，无音频）。
4. 打开应用或直接打开一个视频：启动到媒体库 `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe`；打开视频（自动入库并进入播放器）`src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe testdata/clip_4k_h264.mp4`。

   不带参数启动时进入**媒体库**视图：默认显示**主页**（条目/在线/丢失/待关联计数、总时长与大小、人员/类别/系列/出版商统计、观看/评分概况、最近更新条目与全文搜索框）；顶部保留「主页 / 全部条目 / 返回」按钮与可点击的面包屑路径（最多 8 级，超出折叠为 …），并切换「查看 / 编辑」模式。查看模式下，列表行内编号/状态/评分/已看/字幕/演员/导演/类别/系列/出版商均为可点链接，点击进入对应范围的分页结果页（每页 25/50/100 条可选，带当前范围条、资料页入口与清除范围）；条目详情里的编号、评分、字幕、状态、技术参数（分辨率/视频编码/音频编码）、同内容组与片段映射端点同样可点。主页快速筛选链接（全部/在线/丢失/待关联/已看/已评分）直接进入对应范围结果页。人员与类别/系列/出版商详情页保留资料维护，并提供「查看全部作品」入口回到分页结果页。条目详情与编辑补充语言、字幕语言、观看进度、最近剪辑时间和历史文件位置；观看进度在暂停、切回媒体库或关闭时回写，导出剪辑结果时记录最近剪辑时间。演员、导演、类别、系列、出版商链接进入对应范围的分页结果页，范围条可再进入资料页查看模式下，列表/主页/分类页中的编号与条目项进入条目详情，演员、导演、类别、系列、出版商链接进入各自独立页面（演员与导演统一人员库，可维护头像/图片、真名/艺名/曾用名/生日/出生地/简介）；编辑模式下可维护扩展元数据（中文标题、5 颗星点击评分（半星=1 分，映射 0–10，再点相同星级清空）、系列、出版商、发行日期（可输入 20261219 或 2026-12-19，保存统一为 yyyy-MM-dd）、磁力链接、字幕策略（FFprobe 自动探测内封与同名字幕，可手动覆盖为有/无）、是否看过、备注与最多 50 张预览图；入库即收藏，不再有收藏字段），可重新探测、在应用内播放、用系统默认播放器打开或删除条目（不删除原片）。筛选栏支持关键词（FTS5 + 子串兜底）、编号、演员、导演、类别、时长区间、分辨率、视频/音频编码、文件状态组合筛选，结果分页「加载更多」。原片移动或改名后，刷新/启动会标记为丢失；点击「重定位历史目录」扫描所有条目原片所在目录，或「重定位目录…」选择目录（选中丢失条目时只重定位该条目）按大小预筛 + 内容指纹比对找回原片。工具栏「导出备份…」把媒体库导出为单文件 `.mblib`（schema v2 zip：`manifest.json` + `library.json` + 可选 `assets/`，含元数据、编号、内容指纹、原片路径、条目预览图与人员头像/图片，不含原片视频，也不含代理/缩略图/关键帧等本地缓存，旧版 v1 包仍可导入；导入时校验并拒绝夹带缓存或重复编号的归档）；「导入备份 ▾」支持合并导入（按编号/内容指纹去重并合并元数据）或清空重建媒体库，导入后新条目原片缺失时可选择目标目录自动扫描重绑定。点击「入库视频…」可多选视频入库；把视频拖入窗口或点击播放器的「打开视频」也会自动入库，已在媒体库中的原片（按路径或内容指纹识别）直接复用条目不重复创建。数据库为 `data/library.db`（SQLite，WAL，FTS5）。「新建条目」可在没有视频文件时只录入元数据：标题留空会写入「未知视频001」形式的占位标题，编号全库递增、至少三位、溢出扩位、删除后不回收，状态为待关联；原片标题乱码/无意义时也会先入库并写占位标题，原文件名单独保留，之后在详情页改成真实标题即可；拿到文件后用详情页「关联本地文件…」回填技术参数，占位条目随 `.mblib` 一并备份还原；筛选栏「条目标记」可只看无原片或标题待补全的条目。

   打开视频后窗口按原片播放。应用以媒体库为根：顶栏只保留「设置」与阻断提示，不放页面切换按钮；媒体库操作栏提供「入库视频… / 打开视频… / 播放选中 / 剪辑选中」等入口，详情页保留「在应用内播放 / 剪辑 / 编辑元数据」。播放页控制条提供「返回媒体库」（暂停并保存进度）与「剪辑当前视频」，剪辑台「退出」回到进入前的来源页；画质档位只在播放页与剪辑台的播放条显示。媒体库操作栏的 **打开视频…**（`Ctrl+O`）选择单个视频入库并进入播放页，**播放选中** 按当前选中条目播放（切换条目后加载新条目，同一条目已加载则回播放页继续播放）；播放条的 **画质档位** 下拉框控制预览档位。视频区下方是时间轴，单击任意位置会精确跳转并开始播放，拖拽会按关键帧预览，松手后精确跳转。鼠标移入视频区域显示普通箭头（播放时由 mpv 自动隐藏，暂停时保留），不再出现系统忙碌转圈。空格切换播放和暂停，← 和 → 按快进步长（默认 5 秒）后退或前进；播放控制条右侧是监听音量（静音按钮 / `M`、滑块 / `↑` `↓` 步进 5%，只影响播放与剪辑预览、不改变导出音轨，写入 `config.json`）。工具栏「设置」可调整默认画质、快进步长、关键帧窗口与线程、缓存条数与保留天数、剪辑台缩略图/声波显示开关及工具路径。播放到片尾时停在最后一帧，按钮变为「重播」、徽标追加「已播放完毕」、进度显示总时长；点击「重播」或按空格从头重新播放。播放界面不显示关键帧刻度；代理在后台静默生成并缓存（200 个 / 7 天 LRU，不影响播放）。

   媒体库操作栏的 **剪辑选中**、条目详情的 **剪辑**、播放页播放条的 **剪辑当前视频**（或 `Ctrl+E`）进入剪辑台；从播放页进入时退出回播放页，其余退出回媒体库。进入后才启动关键帧渐进解析、缩略图条渐进生成与声波图解码（打开视频阶段不生成缩略图/声波；缩略图逐帧按输入侧快速定位抽取、后台低优先级且可取消，抽完一帧显示一帧，全部完成后拼成整片条缓存；声波由 FFmpeg 解码 PCM 计算峰值并缓存，无音轨显示「无音频」；时间轴放大后按可视区间重抽高分辨率区间条并缓存（最多 50 个视图，LRU 淘汰；等待期间不拉伸未缩放缩略图））。时间轴工具行有「缩略图」「声波」开关（设置窗口也可调整，立即写入 `config.json`；关闭后不加载、不占带区，已有缓存保留）。进入时默认生成并选中「整片」片段；在播放头按 `I` / `O`：选中片段时只调整该片段起止（起点必须早于终点，非法改点被拒绝并保留原值）；按 `Esc` 或「取消选中」取消选中后，`I` 设新片段待定起点、`O` 完成添加（允许与已有片段重叠，提交后回到未选中，可继续新建）。界面「设为起点 / 设为终点」按钮同样只调整选中片段；另有「新片段（从播放头）」按钮。所有片段变更（新增、调整起止、删除、分割、拖拽/按开始时间重排、清空）进入最多 100 步的撤销/重做栈：`Ctrl+Z` 撤销、`Ctrl+Y` 重做，面板按钮显示即将撤销/重做的操作与可用状态，撤销恢复原生成/排列序号、选中态与待定起点。剪辑台暂停时点/拖进度条只 seek 不自动播放；`Esc` 取消选中/待定起点，`Delete` 删除选中片段；`S` 或「在光标处分割片段」把光标所在片段在关键帧处一分为二（前半段保留原生成序号与选中态，后半段取新生成序号紧随其后，后续片段排列序号顺延；播放头不在片段内部、与边界重合或关键帧未就绪/未对齐时拒绝并提示）。片段列表左侧圆形数字是排列序号（导出顺序，随拖拽/重排变化），卡片标题「第 x 个片段」是生成序号（创建时分配、单调递增、不复用，撤销恢复原序号）；片段按生成序号在 10 色固定调色板中取色（与直接重叠片段撞色时顺延到下一个未占用颜色，10 色占满时复用最早重叠片段的颜色），时间轴色块、卡片左侧色条与波形带片段边界同色；片段只画在底部加宽的进度+片段轨道内（16px；有重叠时自动分上下两条 8px 子带），不覆盖缩略图带与声波带；播放头为贯穿三条带的竖线，不再使用圆形旋钮；点击片段色块选中片段，选中片段高亮描边并显示两端手柄。拖拽卡片右侧手柄可调整顺序（显示插入指示线、列表内自动滚动），「按开始时间重排」按原片开始时间升序一次性重排（相同开始时间按生成序号）。时间轴支持 `Ctrl+滚轮` 缩放、`Shift+滚轮` 平移、下方工具行滑块 / 适应按钮与视口条拖动。片段按当前排列顺序导出，单段走无损裁剪，多段参数一致走无损合并；导出选项里的「合并后的视频自动入库」（默认开启）会在合并导出成功后自动把新文件入库并继承来源标题（追加「（合并）」）/演员/导演/类别/系列/出版商/备注，单段裁剪不自动入库；参数不一致时拒绝合并并反馈差异字段，提示先统一参数。剪辑中仍可切换 720p/1080p/480p 代理预览；「系统播放器打开原片」或应用内播放失败时使用系统默认播放器兜底。

5. 运行自测。M5 的合成条目数用 `--selftest-m5-count N` 调整（默认值见 `--help`）。媒体库相关自测使用独立临时数据库与目录，不污染正式媒体库；M4/M5 与媒体进程自测的导出/夹具写入临时目录并在结束时清理。命令（每条均可独立执行）：
   - `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest.json`
   - `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-library testdata/clip_4k_h264.mp4 --selftest-report testdata/m1-selftest-library.json`；`src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-m2 testdata/clip_4k_h264.mp4 --selftest-report testdata/m2-selftest.json`
   - `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-m3 testdata/clip_4k_h264.mp4 --selftest-report testdata/m3-selftest.json`；`src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-m4 testdata/clip_4k_h264.mp4 --selftest-report testdata/m4-selftest.json`
   - `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-m5 testdata/clip_4k_h264.mp4 --selftest-report testdata/m5-selftest.json`；`src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-media testdata/clip_4k_h264.mp4 --selftest-report testdata/media-process-selftest.json`
   - `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe --selftest-eof testdata/clip_4k_h264.mp4 --selftest-report testdata/eof-playback-selftest.json`

   | 参数 | 作用 |
   |---|---|
   | `--selftest <视频>` | 播放链路自测（加载、硬解、时间轴、快捷键、代理与回退） |
   | `--selftest-library <视频>` | 媒体库自测（建表、WAL/FTS5、入库回填、元数据增删改查、编号唯一、文件状态、界面绑定与播放器衔接、文件选择器入口、窗口拖放、删除确认对话框、入库模块（探测失败仍入库、指纹失败报错、重复入库复用）、系统默认播放器边界与真实外部播放器进程） |
   | `--selftest-m2 <视频>` | M2 自测（多条件搜索筛选、分页、界面筛选栏、文件追踪标记、历史/指定目录重定位、指纹防误配、界面重定位入口） |
   | `--selftest-m3 <视频>` | M3 自测（`.mblib` 导出结构与空库导出、重建/合并导入、去重与元数据并集、坏包校验、缺失标记、导入时目录自动重绑定、界面导出/导入/确认对话框） |
   | `--selftest-m4 <视频>` | M4 自测（剪辑台、默认整片片段已选中、打开阶段不启动缩略图与进入后渐进缩略图条、I/O 起止点调整与新建/重叠/非法拒绝、Esc/删除与一级撤销、生成/排列序号分离、拖拽与按开始时间重排、光标处分割、时间轴缩放与区间缩略图条、监听音量、剪辑中 720p 代理预览、单段无损裁剪、参数一致无损合并、参数不一致拒绝合并并反馈差异、导出取消、剪辑规划导出前置校验、系统播放器按钮路径（测试注入）、退出剪辑台、系统播放器自动兜底） |
   | `--selftest-m5 <视频>` | M5 压测自测（1000 条合成批量入库/去重、元数据与 FTS、搜索与分页、状态刷新、备份导出/重建导入、20 个真实小视频界面批量入库） |
   | `--selftest-m5-count <N>` | 调整 M5 压测合成条目数（默认 1000，允许 100–20000） |
   | `--selftest-media <视频>` | 媒体进程 module 真实 adapter 集成冒烟（ffmpeg 进度解析/非零退出/取消杀进程树与临时输出清理；fake adapter、探测/关键帧/代理/缩略图/剪辑命令与播放源状态机已下沉到默认快速套件 `tests/ClipVault.Tests/Integration/Media/*` 与 `Integration/Playback/*`） |
   | `--selftest-eof <视频>` | 片尾状态与重播自测（片尾停在末帧并显示「重播 / 已播放完毕」、进度 12.00/12.00、片尾按空格重播、片尾点击播放按钮重播、mpv 日志无错误） |
   | `--start-edit` | 与启动视频参数一起使用：打开视频并自动进入剪辑台（GUI 截图用） |
   | `--selftest-proxy-height <高度>` | 指定自测的代理档位，取值为 480、720 或 1080，默认 720 |
   | `--selftest-proxy-failure` | 运行失败回退检查：代理生成失败后回到原片并保持播放 |
   | `CLIPVAULT_ROOT=<目录>` | 把 `config.json`、`data/clipvault.log`、`data/library.db`、`proxies/`、`thumbs/` 等写到指定目录。工具仍从捆绑目录、配置覆盖或 PATH 查找 |

6. 打包绿色目录。产物是 `dist/ClipVault/`，整个目录复制即可运行。脚本优先从仓库 `runtime/ffmpeg/`（其次 `FFMPEG_DIR` 或 `PATH`）复制 `ffmpeg.exe`、`ffprobe.exe` 及 shared 构建的运行时 DLL，并从 `LIBMPV_DLL` 或 `runtime/libmpv/win-x64/libmpv-2.dll` 复制 libmpv；应用本身以 WinUI 3 slim + NativeAOT 方式自包含发布（剔除 pdb、语言资源只保留 zh-CN / en-us，并拒绝 onnxruntime/DirectML 混入）。打包后生成 `runtime/VERSIONS.txt`（应用/FFmpeg/libmpv/SQLite 版本与哈希）并校验必需文件与可写目录，整目录约 318 MB（应用本体约 69 MB，FFmpeg + libmpv 约 250 MB）。命令：`dotnet run scripts/pack.cs`；随后可执行 `dist/ClipVault/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest-packaged.json`。

7. 生成用户视角 zip 包（随发布流程执行，供普通用户走完整"下载 → 解压 → 运行"链路）。版本号按 `X.Y.Z` 分级：`z` 只用于修复/润色/内部重构，`y` 用于新功能或 `0.x` 阶段的不兼容变更，`x` 仅在 `1.0.0` 后用于不兼容变更（规则见 `AGENTS.md`「本地版本发布」）。发布前把 `src/ClipVault.Win/ClipVault.Win.csproj` 的 `<Version>` 同步为本次 `X.Y.Z`。发布说明用 `scripts/release-note.cs` 创建/修行尾（参数见脚本 `--help`），标题为 `# vX.Y.Z`，填写后随版本号提交。先给发布提交打 tag，再运行 `scripts/pack-zip.cs`：它复用 `pack.cs` 的绿色目录，压缩为 `dist/ClipVault-v<tag>.zip`，zip 内顶层是 `ClipVault/` 目录，解压即用。当前 HEAD 的 tag 必须为合法 `vX.Y.Z`、严格大于历史最新版本、等于 csproj `<Version>` 与发布说明标题，任一不符即报错拒绝打包。仅当对应 zip 不存在或失效时才重新构建压缩，否则秒级跳过；每次成功后清理旧包，`dist/` 下始终只有一个 zip。反馈问题时报 zip 文件名里的 tag 即可对上发布历史与说明。命令：`git tag -a vX.Y.Z -m "vX.Y.Z"`，然后 `dotnet run scripts/pack-zip.cs`（产物：`dist/ClipVault-vX.Y.Z.zip`，唯一一个，随发布更新）。

## 验证

静态门禁与开发工作流（`--fast`/`--full`、hook、工作树、发布）以 [AGENTS.md](AGENTS.md) 为准；验证助手、证据格式与逐特性操作步骤见 [.agents/skills/verify-clipvault/SKILL.md](.agents/skills/verify-clipvault/SKILL.md)。

## 绿色目录结构

打包后的目录如下。应用不写注册表，也不写 AppData。`proxies/`、`thumbs/`（缩略图条缓存）和 `backups/`（`.mblib` 导出目录）可随时清理。

```text
ClipVault/
├─ ClipVault.exe        # NativeAOT 自包含应用（WinUI 3）
├─ ClipVault.pri        # XAML 资源索引
├─ e_sqlite3.dll
├─ Microsoft.ui.xaml.dll / Microsoft.WindowsAppRuntime.dll / Microsoft.Graphics.Canvas.dll 等 Windows App SDK 自包含运行时
├─ en-us/ zh-CN/        # WinUI 本地化资源（其余语言目录已裁剪）
├─ runtime/
│  ├─ VERSIONS.txt      # 打包版本与 SHA-256 清单
│  ├─ ffmpeg/           # ffmpeg.exe + ffprobe.exe + shared 运行时 DLL
│  └─ libmpv/win-x64/   # libmpv-2.dll
├─ data/
│  ├─ clipvault.log
│  └─ library.db        # SQLite 媒体库（WAL 伴随 -wal / -shm）
├─ proxies/             # 代理缓存（按需生成）
├─ thumbs/              # 时间轴缓存（缩略图条 <内容指纹>_strip.jpg、放大视口区间条 <内容指纹>_view_*.jpg、声波峰值 <内容指纹>_wave.bin）
├─ backups/             # .mblib 导出目录
├─ licenses/            # GPL-3.0.txt / LGPL-2.1.txt
├─ THIRD-PARTY-NOTICES.txt
└─ config.json
```

`config.json` 的字段、默认值与合法范围以 `src/ClipVault.Core/Config/AppConfig.cs` 为唯一来源（也可通过工具栏「设置」修改）；路径字段为 `null` 时按捆绑目录和 `PATH` 查找工具。

## 目录说明

| 路径 | 内容 |
|---|---|
| `src/ClipVault.Win/` | WinUI 3 应用壳（主窗口/媒体库视图/剪辑台、原生 mpv 宿主、Win2D 时间轴、各里程碑 `--selftest*` 自测与 `--phase1-validate` 小验证） |
| `src/ClipVault.Core/` | 核心层（与 UI 无关，供壳与测试工程引用） |
| `src/ClipVault.Core/Backup/` | `.mblib` 备份模型、导出、校验与导入编排 |
| `src/ClipVault.Core/Editing/` | 剪辑模型、关键帧吸附校验、片段探测、无损裁剪/合并导出 |
| `src/ClipVault.Core/Library/` | SQLite 媒体库存储、条目模型、搜索、重定位与系统默认播放器 |
| `src/ClipVault.Core/Media/` | 媒体进程 module（`MediaProcess.cs`，FFmpeg/FFprobe 统一 seam）、FFprobe 探测、关键帧列表、快速指纹、代理与缩略图条服务 |
| `src/ClipVault.Core/Playback/` | libmpv P/Invoke 和播放器封装 |
| `src/ClipVault.Core/Config/` | `config.json` 读写 |
| `src/ClipVault.Core/Verification/` | 无窗口流程自测与验证模块 |
| `src/ClipVault.Core/ViewModels/` | 视图模型与工作台编排（无界面框架依赖） |
| `scripts/` | 测试视频生成、绿色打包、取运行时、静态门禁与防复发规则脚本（均为 C# file-based app） |
| `tests/ClipVault.Tests/` | MSTest 分层测试：默认快速套件 + 显式 EndToEnd（分层边界见 `docs/test-architecture.md`；严格档与主工程一致） |
| `testdata/` | M0–M5 与媒体进程 module 自测/回归 JSON 记录；`*.mp4` 由脚本重建 |
| `docs/` | 项目方案与验证报告 |
| `docs/agents/` | agent 工作约定：问题跟踪、标签和领域文档 |
| `docs/releases/` | 版本发布说明（`vX.Y.Z.md`），随本地发布流程创建 |
| `.agents/skills/verify-clipvault/` | 项目验证技能与特性地图 |
| `runtime/libmpv/` | libmpv 放置说明 |

## 文档

- [docs/project-summary.md](docs/project-summary.md)：需求、技术选型、架构与里程碑；[AGENTS.md](AGENTS.md)：agent 命令、门禁与仓库约定；[.agents/skills/verify-clipvault/SKILL.md](.agents/skills/verify-clipvault/SKILL.md)：验证命令、证据规范与特性地图；`docs/` 下另有各里程碑报告、设计说明与 `docs/releases/` 发布说明。

## 第三方组件与许可

本仓库不提交 FFmpeg 和 libmpv 二进制。当前固定使用 FFmpeg 7.1-full_build-shared（GPLv3）与 zhongfly/mpv-winbuild 的 libmpv LGPL 构建（mpv commit `9880c3f7a5`）；版本与 SHA-256 记录在 `scripts/fetch-runtime.cs`、`runtime/libmpv/README.md` 与分发目录的 `runtime/VERSIONS.txt`。绿色目录随包附带 `THIRD-PARTY-NOTICES.txt` 与 `licenses/` 下的 GPL-3.0 / LGPL-2.1 全文，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。若未来闭源分发，需重新评估 FFmpeg 构建并遵守 libmpv 的 LGPL 动态链接义务。
