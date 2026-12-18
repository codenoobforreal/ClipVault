# ClipVault

Windows 桌面端的本地视频媒体库与无损剪辑工具。技术栈是 .NET 11（STS）、WinUI 3（Windows App SDK 2.7 slim 引用 + Win2D，unpackaged + self-contained + NativeAOT）、libmpv、FFmpeg CLI 与 SQLite。绿色目录分发，免安装。已完成 M0–M5 与媒体进程 module；Windows 壳已迁移到 WinUI 3，核心层在 `src/ClipVault.Core`。macOS 构建暂缓。需求、架构与里程碑见 `docs/project-summary.md`。

## 项目文档

- 快速开始与命令：`README.md`
- 需求、架构与里程碑：`docs/project-summary.md`
- 历史里程碑报告在 `docs/`，只反映各自时间点；libmpv 放置见 `runtime/libmpv/README.md`。

## 常用命令

- 构建 Debug：`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`
- 静态门禁（改动后必跑）：`dotnet run scripts/gate.cs -- --fast`。合并进 `main` 或打包前跑 `-- --full`（含裁剪分析、default/eof/proxy-failure 真实窗口端到端冒烟与性能阈值，需要桌面会话、runtime 工具与 testdata 测试片；library/m2/m3/m4/m5 窗口壳流程发布前用验证脚本全量执行）。每个档位包含哪些步骤，见 `--help`。
- 单元测试（含无窗口流程）：`dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug`。覆盖纯逻辑单测，并直接驱动 `Verification/` 模块跑 M1–M3、媒体进程与批量压测的无窗口流程；缺测试素材或 ffmpeg 时流程用例跳过。窗口壳端到端行为由 `--selftest*` 覆盖。
- 生成测试片：`dotnet run scripts/make-testdata.cs`（产物视频不入库）。
- 工作树创建与资产链接：`dotnet run scripts/worktree-add.cs -- <分支名>`（创建 `../clipvault-dev/<分支名>` 并自动把主工作树的 `runtime/ffmpeg`、`runtime/libmpv/win-x64`、`testdata/*.mp4` 链接进新工作树）；已有工作树补链：`dotnet run scripts/link-assets.cs`（默认取 `git worktree list` 第一项为主工作树）。
- 验证：`dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor`。selftest 场景、代理档位、隔离根目录、绿色打包与 GUI 取证的命令见 `.agents/skills/verify-clipvault/SKILL.md`。
- 防复发检查：`dotnet run scripts/check-repeated-mistakes.cs`（`.githooks/pre-commit` 自动跑；改动前也可手动跑）。
- 绿色打包：`dotnet run scripts/pack.cs` → `dist/ClipVault/`（WinUI 3 slim + NativeAOT 发布，剔除 pdb、只留 zh-CN/en-us 语言资源、禁止 onnxruntime/DirectML 混入；产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 用户视角 zip 包：`dotnet run scripts/pack-zip.cs` → `dist/ClipVault-vX.Y.Z.zip`（随发布流程执行，须先打 tag；复用绿色目录压缩为单个 zip，版本取当前 HEAD 上的 tag，HEAD 无 tag 会报错，成功后清理旧包只留最新一个）。供体验者走完整"下载 → 解压 → 运行"链路，反馈问题时报 zip 文件名里的 tag 即可对上发布历史。
- 运行时二进制获取：`dotnet run scripts/fetch-runtime.cs`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。
- 进度报告：有人问「进行到哪里了」或「怎么停了」时，先给出进度证据，再给下一步。进度证据取自 `gate`/selftest 输出中的步骤 PASS/FAIL、检查数或 `.artifacts` 证据路径。然后列出已完成、未完成、下一步。不要只回一句「继续」。

## 本地开发工作流：工作树开发、合并前过门禁、远端只做备份

质量关口与发布全部在本地完成，GitHub 上没有任何自动化；远端只是存档，连不上不阻塞任何工作。

| 阶段 | 做法 |
|---|---|
| 开发 | `dotnet run scripts/worktree-add.cs -- <分支名>` 开工作树到 `../clipvault-dev/<分支名>` 并自动链接主工作树的 runtime 与 testdata 资产；主工作树保持在 `main`、始终干净 |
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
2. 写发布说明 `docs/releases/vX.Y.Z.md`：版本号、变更摘要、构建与校验方式。提交发布说明。
3. 打本地 tag：`git tag -a vX.Y.Z -m "vX.Y.Z"`。tag 必须先于打包，zip 名才能严格等于发布 tag。
4. `dotnet run scripts/pack.cs` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
5. `dotnet run scripts/pack-zip.cs` → `dist/ClipVault-vX.Y.Z.zip`（用户视角发布包；版本取当前 HEAD 上的 tag，HEAD 无 tag 会报错，只留最新一个）。
6. 备份推送：`git push origin main` 与 `git push origin vX.Y.Z`。
7. 清理冗余：`dist/` 下 zip 只保留最新一个；`.artifacts/verify-clipvault/` 只删体积实验副本（`size-experiments/`、`size-baseline/`、`portable-copy-m5/`、`size-final-copy/`、`size-final-ff71-copy/` 等），保留场景取证目录与截图/日志（小文件，bug 复盘与里程碑追溯用）。实验副本可达数 GB 且结论已固化在报告，不要一刀切删整个 `.artifacts/`。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`dotnet run scripts/check-repeated-mistakes.cs`（也由 `.githooks/pre-commit` 调用）强制全部规则；规则清单、原理与 `--ref <提交>` 验证法在脚本头部注释，每条错误自带文件、行号与改法。

无自动检查的约定：提交正文以中文为主（允许英文标识符、路径与代码片段）；force push、历史改写与清理工作树/分支需操作者批准，改写前先按「本地开发工作流」导出 bundle；删除 `.artifacts` 归档证据前先确认，只清理 `bin/`、`obj/`、发布产物等可重建目录。
