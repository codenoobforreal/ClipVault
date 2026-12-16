# ClipVault

Windows 桌面端的本地视频媒体库与无损剪辑工具，.NET 11（STS）+ Avalonia 12 + libmpv + FFmpeg CLI + SQLite，绿色目录分发、免安装。已完成 M0–M5 与媒体进程 module（macOS 构建暂缓）；需求、架构与里程碑见 `docs/project-summary.md`。

## 项目文档

- 项目说明与快速开始：`README.md`
- 需求、技术选型、架构与里程碑：`docs/project-summary.md`
- M0 验证结果与已知限制：`docs/m0-report.md`
- M1 媒体库实现与自测结果：`docs/m1-report.md`
- M2 搜索与重定位实现与自测结果：`docs/m2-report.md`
- M3 备份导出与导入重建实现与自测结果：`docs/m3-report.md`
- M4 剪辑台实现与自测结果：`docs/m4-report.md`
- M5 绿色打包与导入压测结果、已知限制：`docs/m5-report.md`
- 媒体进程 module 深化说明与自测结果：`docs/media-process-module.md`
- 片尾状态/重播修复说明：`docs/eof-replay-fix.md`
- libmpv 二进制放置说明：`runtime/libmpv/README.md`

`docs/` 下的里程碑报告是各自时间点的历史记录，里面出现的旧命令（当时用 bash/python 调用的打包与验证脚本）反映当时的做法；现行命令以上面的「常用命令」和 `README.md` 为准。

## 常用命令

所有辅助脚本都是 C# file-based app（`dotnet run <脚本>.cs -- <参数>`），只需 .NET SDK，不再需要 Python / Git Bash / PowerShell。

- 构建 Debug：`dotnet build src/ClipVault/ClipVault.csproj -c Debug`
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast` = 防复发规则 + 严格构建（`AnalysisMode=Recommended` + 警告即错误）+ 格式校验；提交或打包前跑 `dotnet run scripts/gate.cs -- --full`，再叠加裁剪分析（`IL2xxx`）、单元测试、依赖漏洞审计、锁文件检查与性能阈值（需桌面会话，会冷启动一次应用）。
- 单元测试：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`（MSTest，纯逻辑单测；端到端仍走 `--selftest` 场景）。
- 生成测试片：`dotnet run scripts/make-testdata.cs`（产物视频不入库）。
- 验证：`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor`。全部 selftest 场景、代理档位、隔离根目录、绿色打包与 GUI 取证命令见 `.agents/skills/verify-clipvault/SKILL.md`。
- 防复发检查：`dotnet run scripts/check-repeated-mistakes.cs`（无 CI/hook，改动前必跑）。
- 绿色打包：`dotnet run scripts/pack.cs` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 运行时二进制获取：`dotnet run scripts/fetch-runtime.cs`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。
- 进度报告：回答「进行到哪里了 / 怎么停了」时引用 `gate` 的步号（如 `(4/8) 裁剪分析 PASS`）或 selftest 的 `N/M` 与 `.artifacts` 证据路径，再列已完成 / 未完成 / 下一步；不要只写散文或只回「继续」。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`dotnet run scripts/check-repeated-mistakes.cs` 强制下表 15 条规则（`scripts/gate.cs -- --fast` 已包含它）；每条错误信息都给出文件/行号与改法，`--help` 有完整规则说明，`--ref <提交>` 可证明某条规则拦得住历史上的真实错误。**本仓库没有 CI 或 git hook，改动前必须主动跑它**，否则等于没有检查。

| 规则 | 强制方式 |
|---|---|
| 播放状态只有一个所有者：暂停/片尾/位置经 `MainViewModel.ApplyPlaybackState` 写入，`PlayPauseLabel` 只能由 `IsPaused`/`IsEnded` 派生 | 同一脚本；`--selftest-eof` 与默认 `--selftest` 验证行为 |
| FFmpeg/FFprobe 进程调用只能写在 `Media/MediaProcess.cs`；系统播放器 Shell 关联除外（`Library/SystemPlayer.cs`） | 同一脚本；`--selftest-media` 验证真实/fake adapter |
| Git 提交主题使用中文；Conventional Commits 前缀/scope 不变；历史提交同样要求 | 同一脚本，扫描 HEAD 最近 20 条 |
| 目标框架（TFM）与依赖包版本只能在 `ClipVault.csproj` / `global.json` 硬编码；脚本与 README/SKILL 动态推导或写占位符（`bin/Debug/<TargetFramework>`），`docs/` 历史报告豁免 | 同一脚本 |
| 色值只有一个来源：hex 字面量只允许出现在 `Theme/Tokens.axaml` | 同一脚本 |
| `App.axaml` 内禁用 `{StaticResource}`（`Application.Styles` 解析早于 `Application.Resources`，启动即崩） | 同一脚本；View/Window 内不受限 |
| `runtime/ffmpeg/` 的 FFmpeg shared 运行时必须成套替换，不许逐文件混装或残留旧系列 DLL | 同一脚本，PE 导入表比对；替换用 `scripts/fetch-runtime.cs` 后跑 `doctor --target dev` |
| 辅助脚本只能是 C# file-based app（`dotnet run <脚本>.cs`），不许新增 `.py`/`.sh`/`.ps1` | 同一脚本，扫描 `scripts/` 与 `.agents/`；只有 .NET SDK 是新机器上确定存在的工具链 |
| 不用 `#pragma warning disable` 压制警告；过时 API 要迁移 | 同一脚本；csproj `TreatWarningsAsErrors` 兜底 |
| 严格档不得降级：`AnalysisMode` 保持 `Recommended`/`All`、`TreatWarningsAsErrors=true`、`.editorconfig` 不许把诊断设成 `none`/`silent`/`suggestion`、csproj 不许用 `NoWarn` 关 CA/IDE | 同一脚本规则 11；`scripts/gate.cs` 用同一档构建 |
| 所有工程同一档：`tests/ClipVault.Tests` 的 TFM 必须与 `ClipVault.csproj` 一致，且同样 `TreatWarningsAsErrors=true`、`AnalysisMode=Recommended` | 同一脚本规则 12（扫描仓库内所有 csproj） |
| 文档/技能里引用的脚本必须真实存在（脚本改名后文档同步改） | 同一脚本规则 13，扫描 live surfaces 的脚本路径引用 |
| 不许留探针文件（`__*probe*`）；证明规则有效用 `--ref <提交>`，不往工作区注入临时文件 | 同一脚本规则 14 |
| 测量数字不写进文档与注释（会漂移）：检查项数、耗时、告警条数都取运行时输出 | 同一脚本规则 15（禁「N 项检查」）；其余靠 gate 每步打印的去重计数与性能实测值 |
| 编辑后行尾/缩进必须符合 `.editorconfig`（CRLF；脚本 .cs 为 LF） | `dotnet format --verify-no-changes`（gate --fast 第 3 步），失败信息给出 `dotnet format … whitespace` 修复命令 |
| 诊断数只认 gate 报的「去重后」口径：MSBuild 会把同一条诊断输出两次 | gate 每个步骤统一输出去重后的错误/警告计数 |
| 反馈走三通道单一入口：就地（`ReportEditFeedback`/`ReportExportFeedback`/`ReportProxyStatus`）、全局（`ReportStatus`）、阻断（`ReportBlockingNotice`）；同一消息不得写多处 | 编译器：`MainViewModel` 的 `StatusText`/`NoticeText`/`ProxyStatusText`/`EditMessage`/`ExportStatusText` setter 为 private（CS0272）；`--selftest-m4` 验证。`LibraryViewModel.StatusText` 是媒体库侧独立属性，不受此限 |

提交正文以中文为主，允许英文标识符、路径与代码片段；只有**主题**语言由规则 5 强制。正文语言与「先报进度再继续」属于判断类：判据要么误报要么形同虚设，且修复要改写历史，故不设自动检查，只保留上面两处约定。
