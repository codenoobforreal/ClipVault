# ClipVault

Windows 桌面端的本地视频媒体库与无损剪辑工具。技术栈是 .NET 11（STS）、WinUI 3（Windows App SDK 2.7 slim 引用 + Win2D，unpackaged + self-contained + NativeAOT）、libmpv、FFmpeg CLI 与 SQLite。绿色目录分发，免安装。已完成 M0–M5 与媒体进程 module；Windows 壳已迁移到 WinUI 3，核心层在 `src/ClipVault.Core`。macOS 构建暂缓。需求、架构与里程碑见 `docs/project-summary.md`。

## 项目文档

- 快速开始与命令：`README.md`
- 需求、架构与里程碑：`docs/project-summary.md`
- 测试架构、分层、覆盖对照与基线：`docs/test-architecture.md`
- 历史里程碑报告在 `docs/`，只反映各自时间点；libmpv 放置见 `runtime/libmpv/README.md`。

## 常用命令

- 构建 Debug：`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast`（含快速套件 97 用例与 TRX 零跳过校验）；合并进 `main` 或打包前跑 `-- --full`（再叠加真实媒体集成、裁剪分析、真实窗口冒烟、审计与性能阈值；步骤见 `--help`）。
- 快速单元测试（默认：Unit + Integration，零外部依赖/零跳过）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`
- 真实媒体集成（EndToEnd：ffmpeg/libmpv/testdata，显式运行）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug --settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings`
- 测试片：`dotnet run scripts/make-testdata.cs`
- 工作树：`dotnet run scripts/worktree-add.cs -- <分支名>`；已有工作树补链：`dotnet run scripts/link-assets.cs`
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

`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑）强制全部规则；逐条说明与 `--ref` 验证法见脚本头部注释。规则对照表：

| # | 约束（防止的复发错误） | 强制者 |
|---|---|---|
| 1 | FFmpeg/FFprobe 进程管道只归 MediaProcess（SystemPlayer 例外） | 规则 1 @ check-repeated-mistakes / pre-commit |
| 2 | 播控状态单一所有者（MainViewModel.ApplyPlaybackState） | 规则 2 @ 同上 |
| 3 | 文档/脚本不硬编码 TFM 字面量 | 规则 3 @ 同上 |
| 4 | 脚本不硬编码 SQLite 版本号 | 规则 4 @ 同上 |
| 5 | 提交主题中文、Conventional 前缀保留 | 规则 5 @ 同上 + commit-msg hook |
| 6 | 颜色只在 Theme/Tokens.xaml，刷子用 ThemeResource | 规则 6 @ 同上 |
| 7 | App.xaml 只合并资源字典 | 规则 7 @ 同上 |
| 8 | FFmpeg 运行时 DLL 成套替换 | 规则 8 @ 同上 |
| 9 | src/ 禁用 #pragma warning disable | 规则 9 @ 同上 |
| 10 | 辅助脚本只允许 C# file-based app | 规则 10 @ 同上 |
| 11 | 不削弱严格构建门禁与分析器档位 | 规则 11 @ 同上 |
| 12 | 所有工程同 TFM/严格档/分析器档位 | 规则 12 @ 同上 |
| 13 | 文档引用的脚本路径必须存在 | 规则 13 @ 同上 |
| 14 | 不留临时/探针/负面测试文件 | 规则 14 @ 同上 |
| 15 | 不硬编码自测检查数 | 规则 15 @ 同上 |
| 16 | core.hooksPath 指向 .githooks | 规则 16 @ 同上 |
| 17 | .git/config 不放凭据 | 规则 17 @ 同上 |
| 18 | 仓库不放私钥/证书 | 规则 18 @ 同上 |
| 19 | 文本文件符合 .editorconfig 行尾/编码/末尾换行 | 规则 19 @ 同上 |
| 20 | 主工作树保持 main 且干净（开发走 worktree） | 规则 20 @ 同上 |
| 21 | 特性文档保持固定章节契约 | 规则 21 @ 同上 |
| 22 | zip 版本只取 HEAD tag | 规则 22 @ 同上 |
| 23 | 创建 worktree 只走 scripts/worktree-add.cs | 规则 23 @ 同上 |
| 24 | 裁剪分析构建隔离锁文件 | 规则 24 @ 同上 |
| 25 | 真实窗口自测固定等待注明原因 | 规则 25 @ 同上 |
| 26 | 发布说明不留占位符 | 规则 26 @ 同上 |
| 27 | 视频扩展名单一来源（VideoFormats） | 规则 27 @ 同上 |
| 28 | 交互控件带 AutomationId | 规则 28 @ 同上 |
| 29 | XAML 不写 FontSize 字面量 | 规则 29 @ 同上 |
| 30 | UI 线程不调同步媒体库 I/O | 规则 30 @ 同上 |
| 31 | WinUI 工程保留 WinUIAnalyzer 引用 | 规则 31 @ 同上 |
| 32 | AppWindow.Resize 按 DPI 缩放 | 规则 32 @ 同上 |
| 33 | tests/ 下 XML 配置（csproj/runsettings）必须良构，注释不含连续双连字符 | 规则 33 @ 同上 |
| 34 | 文档只引用存在的测试类名与 tests/ClipVault.Tests/... 路径 | 规则 34 @ 同上 |
| 35 | 测试保持 MSTest 4.5.2 单框架；默认快速过滤与 EndToEnd 过滤齐备；每个 TestClass 标注 TestCategory | 规则 35 @ 同上 |

无自动检查的约定：测试框架选型保持 MSTest 4.5.2 单框架（分层见 `docs/test-architecture.md`，规则 35 强制）；框架/工具能力与未来方向等选型结论以当期官方文档与发布说明为准，不凭旧版本印象断言。提交正文以中文为主（允许英文标识符、路径与代码片段）；force push、历史改写与清理工作树/分支需操作者批准，改写前先按「本地开发工作流」导出 bundle；删除 `.artifacts` 归档证据前先确认，只清理 `bin/`、`obj/`、发布产物等可重建目录；外部工具/大文件下载先直连或走 `scripts/fetch-runtime.cs`，慢或失败时把固定 URL 与目标目录交给操作者（CLI 解压到 `C:\code\<工具名>`，不加入 PATH），不要循环重试。
