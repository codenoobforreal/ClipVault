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
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast`。提交或打包前跑 `-- --full`。CI 用 `-- --ci`（无桌面会话，跳过性能阈值）。每个档位包含哪些步骤，见 `--help`。
- 单元测试：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`。这套是纯逻辑单测，端到端行为仍由 `--selftest` 覆盖。
- 生成测试片：`dotnet run scripts/make-testdata.cs`（产物视频不入库）。
- 验证：`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor`。selftest 场景、代理档位、隔离根目录、绿色打包与 GUI 取证的命令见 `.agents/skills/verify-clipvault/SKILL.md`。
- 防复发检查：`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑；改动前也可手动跑）。
- 取 GitHub App token：`dotnet run scripts/gh-app-token.cs -- --with-git push origin HEAD`（默认不打印 token；`--with-gh <gh 参数>` 代执行 gh）。本仓库 App ID 是 `6250601`，Installation ID 是 `193688530`（两者都不是秘密），私钥在 `~/.ssh/clipvault-agent.pem`、绝不入库；取 token 时用 `CLIPVAULT_GH_APP_ID` / `CLIPVAULT_GH_INSTALLATION_ID` 或 `--app-id` / `--installation-id` 传入。
- 绿色打包：`dotnet run scripts/pack.cs` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 运行时二进制获取：`dotnet run scripts/fetch-runtime.cs`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。
- 进度报告：有人问「进行到哪里了」或「怎么停了」时，先给出进度证据，再给下一步。进度证据取自 `gate` 的步号（如 `(4/8) 裁剪分析 PASS`）或 selftest 的 `N/M` 与 `.artifacts` 证据路径。然后列出已完成、未完成、下一步。不要只回一句「继续」。

## 协作闭环：agent 跑到「PR 就绪」，人类把握合并与发布

只有一条分界线：机器能自己完成的全部自动化，只有两个「批准」留给人。

| 阶段 | 谁 | 机制 |
|---|---|---|
| 分支、提交、本地门禁 | agent | hook + `gate --fast`，全程离线可用 |
| 推分支、开 PR、等检查、修红 | agent | PR 上跑 `gate --ci`；开 PR 后立刻启用 auto-merge（见下条命令）；同一 PR 连续 3 次修不好就停手写报告 |
| 审 diff、批准、合并 | **人类** | `main` 保护：Require PR + 1 approval + required check `gate` + 线性历史 + 禁 force/删除；`dismiss stale approvals` 开启 |
| 拉回 main、打 tag、触发构建 | agent | tag 由 App 经 API 创建（deploy key 建 tag 会把触发者记成仓库所有者，撞上 prevent_self_review）；`build` 自动跑 |
| 批准发布 | **人类** | `environment: release` 的 required reviewers，未批准就停在等待 |
| 回滚 | agent | revert PR，走同一条合并流程 |

- 凭据：agent 用 GitHub App installation token（1 小时、仅本仓库、权限固定）。取用只有一条命令，
  token 不进日志：`dotnet run scripts/gh-app-token.cs -- --with-git push origin HEAD`、
  `dotnet run scripts/gh-app-token.cs -- --with-gh pr create --fill`。
- 禁止把 token 写进 `.git/config`（规则 17），禁止把私钥放进仓库（规则 18）。
- agent 不批准自己的 PR、不合并、不在未获授权时打 tag。PR 模板里写明，`main` 保护是机制兜底。
- 单仓 deploy key 仍保留，但只当「只读/应急」用：它无权改 `.github/workflows/`，正常写入走 App。
- 改 `.github/workflows/` 只能走 API：deploy key 没有 workflow 权限，HTTPS git 不可用时也没法 `git push`，流程是「建分支 ref → PUT contents → 开 PR」。不要为了改 workflow 去放宽凭据。
- tag 一律由 App 经 API 创建：`gh api -X POST repos/<owner>/<repo>/git/refs -f ref=refs/tags/vX.Y.Z -f sha=<commit>`，用 `scripts/gh-app-token.cs -- --with-gh` 代执行。这样触发者是 bot，人类才能在 `prevent_self_review=true` 下批准发布。
- 开 PR 后立刻启用 auto-merge，人类只需点一次 Approve：`gh pr merge <n> --auto --squash` 实测会静默不生效（退出码 0、无输出），改用 GraphQL：`gh api graphql -f query='mutation($id:ID!){enablePullRequestAutoMerge(input:{pullRequestId:$id,mergeMethod:SQUASH}){pullRequest{autoMergeRequest{mergeMethod}}}}' -f id=<PR node_id>`。核对也走 GraphQL：`gh api graphql -f query='query($id:ID!){node(id:$id){... on PullRequest{autoMergeRequest{mergeMethod} reviewDecision mergeStateStatus}}}' -f id=<PR node_id>`，看到 `mergeMethod=SQUASH`、`reviewDecision=REVIEW_REQUIRED`、`mergeStateStatus=BLOCKED` 就是已武装、等人类批准。REST 的 `.auto_merge` 对 App token 恒为 `null`，不能作判据。
- Release 的 `publish` 不 checkout 仓库，`gh release create` 必须带 `-R <owner>/<repo>`，否则报 `fatal: not a git repository`。附件名固定为 `ClipVault-v<tag>-win-x64.zip`。
- 断网或 GitHub 不可用：hook 与 gate 全离线，`gate --full` 是唯一权威；PR 排队等网络恢复即可。
- 启用 hook（每台机器一次）：`git config core.hooksPath .githooks`；漏了规则 16 直接报错，不会静默。
- 性能阈值只在本地 `--full` 里跑：共享 runner 的冷启动与内存数字没有参考价值。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`dotnet run scripts/check-repeated-mistakes.cs` 强制下表规则。每条错误信息都给出文件、行号与改法。`--ref <提交>` 可以证明某条规则拦得住历史上的真实错误。CI 与 `.githooks/pre-commit` 跑的是同一条命令；hook 没启用时（新克隆的机器）改动前必须手动跑。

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
| `core.hooksPath` 必须指向 `.githooks`，否则 hook 静默失效 | 规则 16（GitHub Actions 内跳过） |
| `.git/config` 不放凭据（extraheader / token / URL 带 userinfo）；私钥不入库 | 规则 17–18；token 用 `scripts/gh-app-token.cs` 现取 |
| 编辑后行尾/缩进符合 `.editorconfig`（CRLF；脚本 .cs 为 LF） | `dotnet format --verify-no-changes`（gate 第 3 步），失败给修复命令 |
| 诊断数只认 gate 报的去重后数字。MSBuild 会把同一条诊断输出两次 | gate 每步统一输出去重计数 |
| 反馈走三通道单一入口：就地 / 全局 / 阻断，同一消息不得写多处 | 编译器 CS0272（`MainViewModel` 相关 setter 为 private）；`--selftest-m4`。`LibraryViewModel.StatusText` 不受此限 |
