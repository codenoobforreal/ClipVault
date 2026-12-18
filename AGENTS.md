# ClipVault

Windows 桌面端的本地视频媒体库与无损剪辑工具。技术栈是 .NET 11（STS）、WinUI 3（Windows App SDK 2.7 slim 引用 + Win2D，unpackaged + self-contained + NativeAOT）、libmpv、FFmpeg CLI 与 SQLite。绿色目录分发，免安装。已完成 M0–M5 与媒体进程 module；Windows 壳已迁移到 WinUI 3，核心层在 `src/ClipVault.Core`。macOS 构建暂缓。需求、架构与里程碑见 `docs/project-summary.md`。

## 项目文档

- 快速开始与命令：`README.md`
- 需求、架构与里程碑：`docs/project-summary.md`
- 测试分层边界与选型约定：`docs/test-architecture.md`
- 历史里程碑报告在 `docs/`，只反映各自时间点；libmpv 放置见 `runtime/libmpv/README.md`。

## 常用命令

- 构建 Debug：`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast`（含快速套件与 TRX 零跳过校验）；合并进 `main` 或打包前跑 `-- --full`（再叠加真实媒体集成、裁剪分析、真实窗口冒烟、审计与性能阈值；步骤见 `--help`）。
- 快速单元测试（默认：Unit + Integration，零外部依赖/零跳过）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`
- 真实媒体集成（EndToEnd：ffmpeg/libmpv/testdata，显式运行）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug --settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings`
- 测试片：`dotnet run scripts/make-testdata.cs`
- 工作树：`dotnet run scripts/worktree-add.cs -- <分支名>`；已有工作树补链：`dotnet run scripts/link-assets.cs`；合并后清理（需操作者批准）：`dotnet run scripts/worktree-remove.cs -- <分支名>`（仅删已合并进 `main` 的工作树与分支，并解除 `runtime` 符号链接）
- 验证助手：`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor`（场景与取证见 `.agents/skills/verify-clipvault/SKILL.md`）。
- 防复发检查：`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑）。
- 打包：`dotnet run scripts/pack.cs` → `dist/ClipVault/`；用户 zip：`dotnet run scripts/pack-zip.cs`（先打 tag；`--verify` 跑 dist 自测）。
- 运行时二进制：`dotnet run scripts/fetch-runtime.cs`。
- 进度报告：先给证据（gate/selftest 的 PASS/FAIL、检查数或 `.artifacts` 路径），再列已完成、未完成、下一步。

## 本地开发工作流：工作树开发、合并前过门禁、远端只做备份

质量关口与发布全部在本地完成，GitHub 上没有任何自动化；远端只是存档，连不上不阻塞任何工作。

| 阶段 | 做法 |
|---|---|
| 开发 | `worktree-add.cs` 开工作树并自动链接主工作树资产；主工作树保持在 `main`、始终干净 |
| 提交 | `.githooks/` 自动拦：`pre-commit` 跑防复发规则，`commit-msg` 校验中文主题；新机器执行 `git config core.hooksPath .githooks` |
| 合并前 | 跑 gate（档位见常用命令），绿了才合 |
| 合并 | 本地直接合并进 `main`（无 PR、无审批、无远端 required check） |
| 备份 | `git push origin main`（SSH deploy key）；连不上就第二天再试，不回滚、不阻塞 |
| 发布 | 本地完成，见下节「本地版本发布」 |

- `main` 不设分支保护、不设 ruleset、不开 auto-merge：安全由本地门禁与 hook 承担，远端不拦推送。
- 远端只认 `main` 一个长期分支；特性分支合并后即可删除。
- 远端历史只进不改：`git push --force*` 仅在操作者明确批准后执行；未获批准的历史整理只停留在本地分支。
- 改写历史的固定顺序：先 `git bundle create ../clipvault-backups/<日期>-<tip>.bundle --all` 导出仓库外备份 → 本地改写 → `git diff` 新旧树为空 + gate 全绿 → 操作者批准 → `git push --force-with-lease`。

## 本地版本发布

发布在本地完成，不依赖 GitHub Release：

1. `dotnet run scripts/gate.cs -- --full` 全绿（唯一权威档位）。
2. 写发布说明 `docs/releases/vX.Y.Z.md`：版本号、变更摘要、构建与校验方式。提交发布说明。
3. 打本地 tag：`git tag -a vX.Y.Z -m "vX.Y.Z"`。
4. `dotnet run scripts/pack.cs` → `dist/ClipVault/`。
5. `dotnet run scripts/pack-zip.cs` → `dist/ClipVault-vX.Y.Z.zip`（可用 `--verify` 跑 dist 自测）。
6. 备份推送：`git push origin main` 与 `git push origin vX.Y.Z`。
7. 清理冗余：`dist/` 只留最新 zip；`.artifacts/verify-clipvault/` 只删体积实验副本，保留场景取证目录与截图/日志，不要一刀切删整个 `.artifacts/`。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑）强制全部规则；规则清单、强制方式与 `--ref` 验证法见脚本头部注释。

无自动检查的约定：框架与工具的能力/方向结论以当期官方文档和发布说明为准；提交正文以中文为主（允许英文标识符、路径与代码片段）；force push、历史改写与清理工作树/分支需操作者批准，改写前先按「本地开发工作流」导出 bundle；删除 `.artifacts` 归档证据前先确认，只清理 `bin/`、`obj/`、发布产物等可重建目录；外部工具/大文件下载先直连或走 `scripts/fetch-runtime.cs`，慢或失败时把固定 URL 与目标目录交给操作者（CLI 解压到 `C:\code\<工具名>`，不加入 PATH），不要循环重试。
