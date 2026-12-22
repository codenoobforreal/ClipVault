# 开发指南

面向在本仓库里改代码、跑验证、打包发布的人（含 agent）。用户安装与使用说明见 [README](../README.md)。

## 仓库结构

```text
src/ClipVault.Core/   核心层：媒体库(SQLite/FTS5)、备份、剪辑规划、媒体进程、播放封装、配置、无窗口验证
src/ClipVault.Win/    Windows 壳：WinUI 3 窗口与视图、播放/剪辑控制器、真实窗口自测
tests/ClipVault.Tests/ MSTest 测试（Unit / Integration / EndToEnd 三层）
scripts/              工具脚本，全部是 C# file-based app（dotnet run <脚本>.cs -- …）
tools/ClipVault.Analyzers/  仓库级 Roslyn 分析器（CLV0001–CLV0010，编译期强制代码语义规则；不随应用分发)
build/ClipVault.Strict.props  三个 .NET 工程的公共属性（TFM、严格档、审计、锁文件）；显式 Import，避免被 file-based app 脚本继承
.agents/skills/       项目技能：verify-clipvault（验证与取证）、correct（防复发规则维护）
docs/                 需求与架构、开发文档、ADR、发布说明、agent 约定；索引见 docs/README.md
runtime/              本地放置的 FFmpeg 与 libmpv 二进制（不入库，见 runtime/libmpv/README.md）
testdata/             生成的测试片与临时自测产物（不入库）
licenses/             随包分发的 GPL-3.0 / LGPL-2.1 全文
.artifacts/           门禁/自测/验证证据与缓存（git 忽略，不随提交）
```

## 环境与运行时资产

- Windows 10 / Windows 11，x64；.NET SDK 版本由 `global.json` 固定（11.0.101，`rollForward: latestFeature`）。
- 辅助脚本只依赖 .NET SDK，不需要 Python、bash 或 PowerShell 脚本运行时。
- `runtime/ffmpeg/`：FFmpeg 7.1 full shared 构建（`ffmpeg.exe`、`ffprobe.exe` 与 `av*/sw*/postproc` 运行时 DLL）。
- `runtime/libmpv/win-x64/libmpv-2.dll`：libmpv 2.x。
- 获取方式：`dotnet run scripts/fetch-runtime.cs`（固定 URL + SHA-256 校验、镜像回退），或按 `runtime/libmpv/README.md` 手动放置。
- 测试素材：先用镜像下载 **Tears of Steel** 4K 母版（CC BY 3.0，约 6.3 GB 压缩包）到 `.artifacts/corpus/` 并解压到 `mov/`，再运行 `dotnet run scripts/make-testdata.cs` 从片头后 25 秒处截取 12 秒，本地派生 4K H.264 / 4K HEVC Main10 / 2K / 1080p 四个测试片到 `testdata/`（需要带 libx264/libx265 的 ffmpeg）。脚本不自动下载（体积太大）；下载命令、许可与派生契约见 [testdata/README.md](../testdata/README.md)。
- 开发运行时按 `config.json` → `runtime/` → `PATH` 的顺序查找工具；`pack` 额外支持 `FFMPEG_DIR` / `LIBMPV_DLL` 覆盖来源。

## 构建与运行

```powershell
dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug
# 产物：src/ClipVault.Win/bin/Debug/<目标框架>/win-x64/ClipVault.exe（目标框架以 csproj 为准）
```

- 不带参数启动进入媒体库；带一个视频路径则自动入库并进入播放页。
- 设置环境变量 `CLIPVAULT_ROOT=<目录>` 可把 `config.json`、`data/`、`proxies/` 等数据根目录指到隔离目录，工具仍从仓库 `runtime/` 解析。
- 直接在 `main` 上开发：改完跑 gate，全绿后提交；仓库不使用 linked worktree，也没有额外的运行时链接步骤（`runtime/`、`testdata/` 就在仓库根下）。

## 测试

```powershell
# 默认快速套件：Unit + Integration，零外部依赖、零跳过
dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug

# 真实工具层（需要 runtime 工具与 testdata 测试片）
dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug --settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings
```

分层判断：能换假 adapter 测的归 `Integration`，需要真实进程或测试片才归 `EndToEnd`；真实窗口由应用 `--selftest*` 覆盖，不进测试工程。边界详见 [test-architecture.md](test-architecture.md)。

## 门禁与验证

```powershell
dotnet run scripts/gate.cs -- --fast          # 规则 + 构建 + 格式 + 快速套件
dotnet run scripts/gate.cs -- --full          # 再加裁剪分析、EndToEnd、真实窗口冒烟、依赖审计、锁文件、性能阈值
dotnet run scripts/check-repeated-mistakes.cs # 只跑防复发规则（pre-commit 与 gate 规则步共用记录）
```

- gate、selftest 与规则检查按输入指纹复用此前 PASS（打印 `REUSE`），输入未变不要重跑；`--fresh` 强制重跑。记录在 `.artifacts/gate/stamps/`、`.artifacts/guard-rails/stamp.json` 等位置。
- 证据统一放 `.artifacts/`（git 忽略），汇报时给路径与 PASS/FAIL，不要只说“应该没问题”。

真实窗口与媒体链路的取证用项目验证技能：命令、证据格式与逐特性配方见 [.agents/skills/verify-clipvault/SKILL.md](../.agents/skills/verify-clipvault/SKILL.md)。

```powershell
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor
dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name my-run
```

## 打包与发布

```powershell
dotnet run scripts/pack.cs        # 生成绿色目录 dist/ClipVault（含 runtime、版本清单、许可文件）
dotnet run scripts/pack-zip.cs    # 生成 dist/ClipVault-v<tag>.zip（要求 HEAD tag、csproj <Version>、发布说明标题三者一致）
```

发布说明直接新建 `docs/releases/vX.Y.Z.md`（可复制上一版本文件做结构参考），标题必须是 `# vX.Y.Z`，正文写变更摘要与 gate 证据；`scripts/pack-zip.cs` 与规则检查会拒绝带 `PLACEHOLDER`/`TODO`/`TBD`/`FIXME` 的说明。版本分级、打 tag 与推送备份的完整流程见 [AGENTS.md](../AGENTS.md) 的「本地版本发布」。

## 脚本清单

| 脚本 | 用途 |
|---|---|
| `scripts/fetch-runtime.cs` | 下载/校验 FFmpeg 与 libmpv 到 `runtime/` |
| `scripts/make-testdata.cs` | 从 Tears of Steel 4K 母版派生 4K/2K/1080p 四个测试片到 `testdata/` |
| `scripts/gate.cs` | 静态门禁（`--fast` / `--full` / `--fresh`） |
| `scripts/check-repeated-mistakes.cs` | 防复发规则检查（pre-commit 钩子也调用它） |

代码语义类防复发规则不在这里扫描，而是由 `tools/ClipVault.Analyzers` 在编译期以 `CLV0001`–`CLV0010` 报错（`src/` 两个工程以 `OutputItemType="Analyzer"` 引用）。新增此类规则时改分析器 + 在 `docs/development.md`/`AGENTS.md` 记一行；只有编译器看不见的东西（XAML、文档、二进制、git 配置）才写进上面的脚本。
| `scripts/pack.cs` | 打包绿色目录 `dist/ClipVault` |
| `scripts/pack-zip.cs` | 生成用户发布 zip |

脚本参数用各脚本的 `--help`。仓库约定：辅助脚本一律 C# file-based app，不新增 `.py` / `.sh` / `.ps1`；提交消息用中文正文加 Conventional 前缀；直接在 `main` 开发，提交前 gate 全绿。
