# ClipVault

Windows 桌面端本地视频媒体库与无损剪辑工具；.NET 11 STS、WinUI 3（Windows App SDK 2.7 slim + Win2D，unpackaged/self-contained/NativeAOT）、libmpv、FFmpeg CLI、SQLite；绿色目录、免安装。核心层 `src/ClipVault.Core`，Windows 壳 `src/ClipVault.Win`；macOS 暂缓。需求与架构见 `docs/project-summary.md`。

## 文档索引

- 用户安装与使用：`README.md`；开发、构建、测试/门禁、验证、打包与发布命令：`docs/development.md`；模块职责与接缝：`docs/architecture.md`；需求与选型：`docs/project-summary.md`；测试分层：`docs/test-architecture.md`；全量文档索引：`docs/README.md`。
- Agent 任务文档（按需）：`docs/agents/issue-tracker.md`、`docs/agents/triage-labels.md`、`docs/agents/domain.md`。
- 防复发规则分两层：**代码语义规则**（进程边界、UI 线程 I/O、视频扩展名、关键帧会话/默认值、自测 shell 边界与证据快照、设置对话框 clone、禁用 pragma）由 `tools/ClipVault.Analyzers` 的 CLV0001–CLV0010 在编译期强制，改坏即编译失败；**非 C# 面规则**（XAML 无障碍/字号、颜色 token、FFmpeg 成套、严格档、脚本引用、凭据与私钥、特性图契约、提交信息）在 `scripts/check-repeated-mistakes.cs` 头部注释里列全，pre-commit 自动运行。两处清单都是唯一来源，本文件不重复。

## 协作约定

- 进度报告：先给证据（gate/selftest 的 PASS/FAIL、检查数或 `.artifacts` 路径），再列已完成、未完成、下一步。
- 证据复用：跑 gate、自测或验证脚本前，先看是否已有同输入的 PASS（gate 记录在 `.artifacts/gate/stamps/`，selftest 在 `.artifacts/verify-clipvault/<name>/stamp.json`，规则检查在 `.artifacts/guard-rails/stamp.json`）。gate 各步骤、selftest 与规则检查（gate 规则步和 pre-commit hook 共用同一记录）会按输入指纹自动复用并打印 `REUSE`，输入未变时不要手工重跑；改动相关代码、配置、运行时或测试片后指纹自动失效，FAIL 从不复用。确需强制重跑用 `--fresh`（gate：`dotnet run scripts/gate.cs -- --fast --fresh`；规则检查：`dotnet run scripts/check-repeated-mistakes.cs -- --fresh`；selftest 追加 `--fresh`）。
- 等待长任务：gate / pack / selftest 等有界命令前台运行并给足超时（≤10 分钟）；后台启动后等待完成通知或进程自动结束，不用 shell `sleep N; tail` 轮询。
- 决策与对齐：需要操作者拍板的点，先给推荐 + 一句话理由再列备选；操作者回「按推荐」即按推荐实施，不再逐条确认。
- 质量关口与发布在本地完成，远端只作存档、连不上不阻塞；合并前 gate 全绿，本地直接合并进 `main`（无 PR/审批/远端 required check）；备份用 `git push origin main`，远端只认 `main` 一个长期分支。
- 直接在 `main` 上开发：改完先跑 gate，全绿后提交；仓库不再使用 linked worktree，也没有额外的运行时链接步骤。
- force push、历史改写、清理分支需操作者批准；改写前先导出仓库外 bundle：`git bundle create ../clipvault-backups/<日期>-<tip>.bundle --all`。
- 删除 `.artifacts` 归档证据前先确认；只清理 `bin/`、`obj/`、发布产物等可重建目录。
- 提交正文以中文为主（允许英文标识符、路径与代码片段）；框架与工具能力结论以当期官方文档和发布说明为准。
- 外部工具/大文件下载先直连或走 `scripts/fetch-runtime.cs`；慢或失败时把固定 URL 与目标目录交给操作者，CLI 解压到 `C:\code\<工具名>` 且不加入 PATH，不循环重试。

## 本地版本发布

版本号按 SemVer 分级递增（不是每次都加 `y`）：`z` 只用于 bug 修复、界面润色、文档/内部重构，且没有新增用户可见能力、没有不兼容的数据格式变化；`y` 用于新增用户可见功能、行为语义变化，以及 `0.x` 阶段的不兼容变更；`x` 只在 `1.0.0` 之后用于不兼容变更。`0.x` 阶段不主动升 `1.0.0`，只有宣布稳定并承诺配置文件、项目文件、`.mblib` 兼容策略时才升。版本号只增不减、不复用、不回退；已推送的 tag 不改名不重打（未推送且最终校验导致树变化时按 verify 规则删重建）。

发布前把 `src/ClipVault.Win/ClipVault.Win.csproj` 的 `<Version>` 同步为本次 `X.Y.Z`；`scripts/pack-zip.cs` 强制校验 HEAD tag 为合法 `vX.Y.Z`、严格大于历史最新版本、等于 csproj `<Version>`、等于 `docs/releases/vX.Y.Z.md` 标题，任一不符拒绝打包。

本地完成，不依赖 GitHub Release：gate `--full` 全绿 → 按 `docs/development.md` 的模板新建发布说明 `docs/releases/vX.Y.Z.md`（标题必须是 `# vX.Y.Z`），填写后提交 → 打 tag → `pack` → `pack-zip` → push main/tag → `dist/` 只留最新 zip，保留 `.artifacts` 取证。
