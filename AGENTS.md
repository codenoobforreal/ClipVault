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

## 常用命令

- 构建 Debug：`dotnet build src/ClipVault/ClipVault.csproj -c Debug`
- 生成测试片：`bash scripts/make-testdata.sh`（产物视频不入库）。
- 验证：`python .agents/skills/verify-clipvault/scripts/control_clipvault.py doctor`。全部 selftest 场景、代理档位、隔离根目录、绿色打包与 GUI 取证命令见 `.agents/skills/verify-clipvault/SKILL.md`。
- 防复发检查：`python scripts/check-repeated-mistakes.py`（无 CI/hook，改动前必跑）。
- 绿色打包：`bash scripts/pack.sh` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 运行时二进制获取：`powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。

## Agent skills

按需读取，不要预先展开：

- 问题与规格：本地 markdown 工单，见 `docs/agents/issue-tracker.md`。
- 工单状态标签：`docs/agents/triage-labels.md`。
- 领域文档（`GLOSSARY.md`、`docs/adr/`）：`docs/agents/domain.md`。

## 防复发规则

`python scripts/check-repeated-mistakes.py` 强制下表规则；每条错误信息都给出文件/行号与改法，`--help` 有完整规则说明，`--ref <提交>` 可证明某条规则拦得住历史上的真实错误。**本仓库没有 CI 或 git hook，改动前必须主动跑它**，否则等于没有检查。

| 规则 | 强制方式 |
|---|---|
| 播放状态只有一个所有者：暂停/片尾/位置经 `MainViewModel.ApplyPlaybackState` 写入，`PlayPauseLabel` 只能由 `IsPaused`/`IsEnded` 派生 | 同一脚本；`--selftest-eof` 与默认 `--selftest` 验证行为 |
| FFmpeg/FFprobe 进程调用只能写在 `Media/MediaProcess.cs`；系统播放器 Shell 关联除外（`Library/SystemPlayer.cs`） | 同一脚本；`--selftest-media` 验证真实/fake adapter |
| Git 提交主题使用中文；Conventional Commits 前缀/scope 不变；历史提交同样要求 | 同一脚本，扫描 HEAD 最近 20 条 |
| 目标框架（TFM）与依赖包版本只能在 `ClipVault.csproj` / `global.json` 硬编码；脚本与 README/SKILL 动态推导或写占位符（`bin/Debug/<TargetFramework>`），`docs/` 历史报告豁免 | 同一脚本 |
| 色值只有一个来源：hex 字面量只允许出现在 `Theme/Tokens.axaml` | 同一脚本 |
| `App.axaml` 内禁用 `{StaticResource}`（`Application.Styles` 解析早于 `Application.Resources`，启动即崩） | 同一脚本；View/Window 内不受限 |
| `runtime/ffmpeg/` 的 FFmpeg shared 运行时必须成套替换，不许逐文件混装或残留旧系列 DLL | 同一脚本，PE 导入表比对；替换用 `scripts/fetch-runtime.ps1` 后跑 `doctor --target dev` |
| 不用 `#pragma warning disable` 压制警告；过时 API 要迁移 | 同一脚本；csproj `TreatWarningsAsErrors` 兜底 |
| 反馈走三通道单一入口：就地（`ReportEditFeedback`/`ReportExportFeedback`/`ReportProxyStatus`）、全局（`ReportStatus`）、阻断（`ReportBlockingNotice`）；同一消息不得写多处 | 编译器：`MainViewModel` 的 `StatusText`/`NoticeText`/`ProxyStatusText`/`EditMessage`/`ExportStatusText` setter 为 private（CS0272）；`--selftest-m4` 验证。`LibraryViewModel.StatusText` 是媒体库侧独立属性，不受此限 |
