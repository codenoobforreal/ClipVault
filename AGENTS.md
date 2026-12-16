# ClipVault

Windows 桌面端的本地视频媒体库和无损剪辑工具，技术栈为 .NET 11（STS）、Avalonia 12、libmpv、FFmpeg CLI 和 SQLite。当前完成 M0 技术验证、M1 媒体库骨架、M2 多条件搜索筛选/文件追踪重定位、M3 `.mblib` 备份导出/导入重建、M4 剪辑台、M5 Windows 端绿色打包/大批量导入压测，以及架构深化首个模块：媒体进程 module（FFmpeg/FFprobe 统一进程 seam，macOS 构建暂缓）。应用以绿色目录分发，免安装。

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
- 绿色打包：`bash scripts/pack.sh` → `dist/ClipVault/`（产物含 `runtime/VERSIONS.txt` 与必需文件校验）。
- 运行时二进制获取：`powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1`（固定 URL + SHA-256、gh-proxy 镜像回退、FFmpeg 成套安装到 `runtime/ffmpeg/`）。

## Agent skills

### Issue tracker

问题与规格以本地 markdown 文件存放在 `.scratch/<feature>/`，不使用远程问题跟踪器。规则见 `docs/agents/issue-tracker.md`。

### Triage labels

本地工单使用五个状态标签：`needs-triage`、`needs-info`、`ready-for-agent`、`ready-for-human`、`wontfix`。它们作为工单文件的 `Status:` 值。含义见 `docs/agents/triage-labels.md`。

### Domain docs

单上下文布局：仓库根目录的 `GLOSSARY.md` 和 `docs/adr/`。它们只在术语或决策确定时创建。规则见 `docs/agents/domain.md`。

## 防复发规则

| 规则 | 强制方式 | 违反时的修复 |
|---|---|---|
| 播放状态只有一个所有者：暂停/片尾/位置经 `MainViewModel.ApplyPlaybackState` 写入，`PlayPauseLabel` 只能由 `IsPaused`/`IsEnded` 派生 | `python scripts/check-repeated-mistakes.py`（当前工作树）；`--ref <提交>` 可验证历史错误会被拦住；`--selftest-eof` 与默认 `--selftest` 验证行为 | 错误信息会指出文件/行号：改用 `MainWindow.ApplyPlaybackUi(paused, ended, position)`，不要直接给 `PlayPauseLabel` / `IsPaused` / `IsEnded` 赋值 |
| FFmpeg/FFprobe 进程调用只能写在 `Media/MediaProcess.cs`；系统播放器 Shell 关联除外（`Library/SystemPlayer.cs`） | 同一个 `python scripts/check-repeated-mistakes.py` 检查每个 `.cs`；`--ref 134c6f4^` 可证明它在旧的多份进程管道上失败；`--selftest-media` 验证真实/fake adapter | 错误信息会指出文件/行号：改用 `IMediaProcess.RunAsync`，不要在本地 `new ProcessStartInfo` 或 `Process.Start` |
| Git 提交主题使用中文；Conventional Commits 前缀/scope 不变，历史提交同样要求中文 | `python scripts/check-repeated-mistakes.py` 扫描 HEAD 最近 20 条主题（临时分支上的英文提交已证明被拦）；提交正文语言与改写历史守则仍是判断类 | 错误信息列出违规主题：`--amend`/rebase 重写为中文描述，不翻译 `feat:` / `fix(app):` 等前缀；改历史前先导出 bundle 备份，改写后检查所有 refs |
| 目标框架（TFM）与依赖包版本只能在 `ClipVault.csproj` / `global.json` 硬编码；脚本与 README/SKILL 一律动态推导或写占位符（`bin/Debug/<TargetFramework>`），`docs/` 历史报告豁免 | `python scripts/check-repeated-mistakes.py`（`--ref <升级前提交>` 可证明旧硬编码会被拦住，共 15 处） | 错误信息会指出文件/行号：`control_clipvault.py` 用 `csproj_tfm()`，`pack.sh` 用 sed 从 csproj/`obj/project.assets.json` 推导 |
| 过时 API 即编译错误：csproj 开启 `TreatWarningsAsErrors`，升级 Avalonia/.NET 时必须迁移而非压警告 | csproj 属性强制；历史证明：升级前代码 + Avalonia 12 包在 .NET 11 下直接 FAIL（CS0619） | 按错误信息迁移（如 `e.Data`→`e.DataTransfer`、`Watermark`→`PlaceholderText`），不要 `#pragma warning disable` |
| 反馈走三通道单一入口：就地（`ReportEditFeedback`/`ReportExportFeedback`/`ReportProxyStatus`）、全局（`ReportStatus`）、阻断（`ReportBlockingNotice`）；同一消息不得写多处 | 编译器强制：`MainViewModel` 的 `StatusText`/`NoticeText`/`ProxyStatusText`/`EditMessage`/`ExportStatusText` setter 为 private（CS0272，已证明直写无法编译）；`--selftest-m4` 验证导出反馈与瞬态清空 | 编译错误会指向属性：改调对应 `Report*` 方法；`LibraryViewModel.StatusText` 是媒体库侧独立属性，不受此限 |
| 色值只有一个来源：hex 字面量只允许出现在 `Theme/Tokens.axaml`，视图用 `{StaticResource 别名}`，C# 自绘控件用 `Application.Current.TryGetResource` | `python scripts/check-repeated-mistakes.py` 规则 6（`--ref <token化前提交>` 已证明会被拦，改造前树上 89 处） | 错误信息会指出文件/行号：在 `Theme/Tokens.axaml` 加 palette/alias 项再引用，不要在 XAML 或 C# 里写第二个色板 |
| `App.axaml` 内禁用 `{StaticResource}`：`Application.Styles` 解析早于 `Application.Resources`，构建通过但启动即 `KeyNotFoundException` | `python scripts/check-repeated-mistakes.py` 规则 7（工作树临时复现已证明被拦） | 改用 `{DynamicResource}`；View/Window 内不受限，只有 App.axaml 会在启动时崩 |
| `runtime/ffmpeg/` 的 FFmpeg shared 运行时必须成套替换：exe 与 av*/sw*/postproc DLL 来自同一构建，不许逐文件替换或残留旧系列 DLL（这些二进制不入库，混用状态 git 看不出但开发构建/打包直接坏） | `python scripts/check-repeated-mistakes.py` 规则 8：PE 导入表比对 exe 所需 DLL 与目录实有集合，缺 DLL 或残留多余 DLL 都 FAIL（本会话先删 62 系列 DLL 再装 60 系列的真实错误已证明被拦） | 按整套复制（exe + 全部 DLL）到 `runtime/ffmpeg/`，优先用 `scripts/fetch-runtime.ps1`（自动整套替换）；替换后跑 `doctor --target dev`；旧系列 DLL 一并删除 |
