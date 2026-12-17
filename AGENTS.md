# ClipVault

Windows 桌面端的本地视频媒体库与无损剪辑工具。技术栈是 .NET 11（STS）、Avalonia 12、libmpv、FFmpeg CLI 与 SQLite。绿色目录分发，免安装。已完成 M0–M5 与媒体进程 module。macOS 构建暂缓。需求、架构与里程碑见 `docs/project-summary.md`。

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

`docs/` 下的里程碑报告是各自时间点的历史记录。这些报告里的命令由 bash 或 python 调用，只反映当时的做法。现行命令以「常用命令」和 `README.md` 为准。

## 常用命令

- 构建 Debug：`dotnet build src/ClipVault/ClipVault.csproj -c Debug`
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast`。合并进 `main` 或打包前跑 `-- --full`（含 default/eof/proxy-failure 真实窗口端到端冒烟与性能阈值，需要桌面会话、runtime 工具与 testdata 测试片；library/m2/m3/m4/m5 窗口壳流程发布前用验证脚本全量执行）。每个档位包含哪些步骤，见 `--help`。
- 单元测试（含无窗口流程）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`。覆盖纯逻辑单测，并直接驱动 `Verification/` 模块跑 M1–M3、媒体进程与批量压测的无窗口流程；缺测试素材或 ffmpeg 时流程用例跳过。
- 界面测试（Headless）：`dotnet test tests/ClipVault.HeadlessTests/ClipVault.HeadlessTests.csproj -c Debug`。在内存中加载真实 XAML，覆盖编译绑定、播控派生状态、快捷键与文本输入，不需要窗口/libmpv/GPU。端到端窗口壳行为仍由 `--selftest*` 覆盖。
- 生成测试片：`dotnet run scripts/make-testdata.cs`（产物视频不入库）。
- 验证：`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor`。selftest 场景、代理档位、隔离根目录、绿色打包与 GUI 取证的命令见 `.agents/skills/verify-clipvault/SKILL.md`。
- 防复发检查：`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑；改动前也可手动跑）。
- 绿色打包：`dotnet run scripts/pack.cs` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 运行时二进制获取：`dotnet run scripts/fetch-runtime.cs`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。
- 进度报告：有人问「进行到哪里了」或「怎么停了」时，先给出进度证据，再给下一步。进度证据取自 `gate` 的步号（如 `(4/8) 裁剪分析 PASS`）或 selftest 的 `N/M` 与 `.artifacts` 证据路径。然后列出已完成、未完成、下一步。不要只回一句「继续」。

## 本地开发工作流：工作树开发、合并前过门禁、远端只做备份

质量关口与发布全部在本地完成，GitHub 上没有任何自动化；远端只是存档，连不上不阻塞任何工作。

| 阶段 | 做法 |
|---|---|
| 开发 | `git worktree add ../clipvault-dev/<分支名> -b <分支名>` 开工作树，主工作树保持在 `main`、始终干净 |
| 提交 | hook 自动拦：`.githooks/pre-commit` 跑防复发规则，`.githooks/commit-msg` 校验中文主题；新机器先 `git config core.hooksPath .githooks`（漏配由规则 16 报错，错误信息给出命令） |
| 合并前 | 在主工作树跑 `dotnet run scripts/gate.cs -- --fast`；合并进 `main` 前或打包前升级跑 `-- --full`，绿了才合 |
| 合并 | 本地直接合并进 `main`（无 PR、无审批、无远端 required check） |
| 备份 | `git push origin main`（SSH deploy key）；连不上就第二天再试，不回滚、不阻塞 |
| 发布 | 本地完成，见下节「本地版本发布」 |

- `main` 不设分支保护、不设 ruleset、不开 auto-merge：安全由本地门禁与 hook 承担，远端不拦推送。
- 远端只认 `main` 一个长期分支；特性分支合并后即可删除。
- 远端历史只进不改：`git push --force*` 仅在操作者明确批准后执行；未获批准的历史整理只停留在本地分支。
- 改写历史的固定顺序：先 `git bundle create ../clipvault-backups/<日期>-<tip>.bundle --all` 导出仓库外备份 → 本地改写 → `git diff` 新旧树为空 + gate 全绿 → 操作者批准 → `git push --force-with-lease`。
- 断网或 GitHub 不可用：开发、合并、发布照常，唯一推迟的是备份推送。

## 本地版本发布

发布在本地完成，不依赖 GitHub Release：

1. `dotnet run scripts/gate.cs -- --full` 全绿（唯一权威档位）。
2. `dotnet run scripts/pack.cs` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
3. 写发布说明 `docs/releases/vX.Y.Z.md`：版本号、变更摘要、构建与校验方式。
4. 提交发布说明，打本地 tag：`git tag -a vX.Y.Z -m "vX.Y.Z"`。
5. 备份推送：`git push origin main` 与 `git push origin vX.Y.Z`。
6. 清理冗余：删除 `dist/` 下旧版本产物与 `.artifacts/` 临时文件。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`dotnet run scripts/check-repeated-mistakes.cs` 强制下表规则。每条错误信息都给出文件、行号与改法。`--ref <提交>` 可以证明某条规则拦得住历史上的真实错误。`.githooks/pre-commit` 跑的是同一条命令；hook 没启用时（新克隆的机器）改动前必须手动跑。

| 约束 | 强制点 |
|---|---|
| 播放状态只有一个所有者：暂停/片尾/位置经 `MainViewModel.ApplyPlaybackState`，`PlayPauseLabel` 由 `IsPaused`/`IsEnded` 派生 | 规则 1–2；`--selftest` 与 `--selftest-eof` 验证行为 |
| FFmpeg/FFprobe 进程调用只在 `Media/MediaProcess.cs`，系统播放器 Shell 关联只在 `Library/SystemPlayer.cs` | 规则 1；`--selftest-media` 验证真实/fake adapter |
| Git 提交主题中文，Conventional Commits 前缀/scope 不翻译，历史提交同样要求 | 规则 5（扫 HEAD 最近 20 条）；`.githooks/commit-msg` 在提交时就拦 |
| TFM 与依赖包版本只在 `ClipVault.csproj` / `global.json` 硬编码，脚本与活文档动态推导或写占位符 | 规则 3–4（`docs/` 历史报告豁免） |
| 色值只有一个来源：hex 字面量只允许在 `Theme/Tokens.axaml` | 规则 6 |
| `App.axaml` 内禁用 `{StaticResource}`（Styles 早于 Resources 解析，启动即崩） | 规则 7（View/Window 不受限） |
| `runtime/ffmpeg/` 的 shared 运行时成套替换，不许混装或残留旧系列 DLL | 规则 8（PE 导入表比对）；替换后跑 `doctor --target dev` |
| 辅助脚本只能是 C# file-based app，不许新增 `.py`/`.sh`/`.ps1` | 规则 10（含 `.githooks/`：hook 是无扩展名的转发壳） |
| 不用 `#pragma warning disable` 压制警告，过时 API 要迁移 | 规则 9；csproj `TreatWarningsAsErrors` 兜底 |
| 严格档不得降级：`AnalysisMode` 保持 `Recommended`/`All`、`TreatWarningsAsErrors=true`、`.editorconfig` 不许把诊断设成 `none`/`silent`/`suggestion`、csproj 不许用 `NoWarn` 关 CA/IDE | 规则 11；gate 用同一档构建 |
| 所有工程同一档：`tests/ClipVault.Tests` 与 `ClipVault.csproj` 同 TFM、同 `TreatWarningsAsErrors`/`AnalysisMode` | 规则 12（扫全部 csproj） |
| 文档/技能里引用的脚本必须真实存在 | 规则 13 |
| 不许留探针文件（`__*probe*`）；证明规则有效用 `--ref`，不往工作区注入临时文件 | 规则 14 |
| 测量数字（检查项数、耗时、告警条数）不写进文档与注释，取运行时输出 | 规则 15；gate 每步打印去重计数与实测值 |
| `core.hooksPath` 必须指向 `.githooks`，否则 hook 静默失效 | 规则 16 |
| `main` 主工作树保持 `main` 且干净，所有开发在 linked worktree 进行 | 规则 20（`pre-commit` 与 gate 拦下主工作树的未提交改动与特性分支） |
| `.git/config` 不放凭据（extraheader / token / URL 带 userinfo）；私钥不入库 | 规则 17–18 |
| 编辑后行尾/缩进符合 `.editorconfig`（CRLF；脚本 .cs 为 LF） | 规则 19（src/tests/活文档/脚本/hook 的行尾、无 BOM 与末尾换行）；gate 第 3–5 步 `dotnet format --verify-no-changes`（缩进/风格） |
| 诊断数只认 gate 报的去重后数字。MSBuild 会把同一条诊断输出两次 | gate 每步统一输出去重计数 |
| 反馈走三通道单一入口：就地 / 全局 / 阻断，同一消息不得写多处 | 编译器 CS0272（`MainViewModel` 相关 setter 为 private）；`--selftest-m4`。`LibraryViewModel.StatusText` 不受此限 |
| 提交正文以中文为主，允许英文标识符、路径与代码片段 | 约定，无自动检查：正文混排英文标识符，语言判定不可靠 |
| force push 与历史改写需操作者批准，改写前先导出 bundle | 约定，无自动检查：批准是对话判断，bundle 在仓库外、仓库内脚本无法校验；见「本地开发工作流」 |
