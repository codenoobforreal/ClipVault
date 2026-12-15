# ClipVault

Windows 桌面端的本地视频媒体库和无损剪辑工具，技术栈为 .NET 10、Avalonia 11、libmpv、FFmpeg CLI 和 SQLite。当前完成 M0 技术验证、M1 媒体库骨架、M2 多条件搜索筛选/文件追踪重定位、M3 `.mblib` 备份导出/导入重建、M4 剪辑台、M5 Windows 端绿色打包/大批量导入压测，以及架构深化首个模块：媒体进程 module（FFmpeg/FFprobe 统一进程 seam，macOS 构建暂缓）。应用以绿色目录分发，免安装。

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
- 生成测试片：`bash scripts/make-testdata.sh`。产物为 `testdata/clip_4k_h264.mp4` 和 `testdata/clip_4k_hevc10.mp4`，视频文件不入库。
- 运行应用：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe testdata/clip_4k_h264.mp4`
- 默认自测：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest-h264.json`
  - `--selftest-proxy-height 480|720|1080` 指定代理档位，默认 720。
  - `--selftest-proxy-failure` 运行 6 项代理失败回退检查。
  - `CLIPVAULT_ROOT=<目录>` 隔离可写数据目录，工具仍从捆绑目录、配置覆盖或 PATH 查找。
- 媒体库自测（23 项，使用独立临时数据库）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-library testdata/clip_4k_h264.mp4 --selftest-report testdata/m1-selftest-library.json`
- 媒体库数据库位于数据根目录的 `data/library.db`（SQLite，WAL，FTS5）。
- M2 搜索/重定位自测（22 项，使用独立临时数据库与目录）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-m2 testdata/clip_4k_h264.mp4 --selftest-report testdata/m2-selftest.json`
- M3 备份/导入自测（11 项，使用独立临时数据库与目录）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-m3 testdata/clip_4k_h264.mp4 --selftest-report testdata/m3-selftest.json`
- M4 剪辑台自测（18 项，使用独立临时数据库/目录并生成小夹具）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-m4 testdata/clip_4k_h264.mp4 --selftest-report testdata/m4-selftest.json`
- M5 压测自测（11 项，默认 1000 合成 + 20 真实小视频，独立临时库）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-m5 testdata/clip_4k_h264.mp4 --selftest-report testdata/m5-selftest.json`
- 媒体进程 module 自测（15 项，3 真实 + 8 fake adapter + 1 统一探测解析 + 3 播放源状态机假 player / 假 proxy，独立临时目录）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-media testdata/clip_4k_h264.mp4 --selftest-report testdata/media-process-selftest.json`
- 片尾状态与重播自测（6 项）：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest-eof testdata/clip_4k_h264.mp4 --selftest-report testdata/eof-playback-selftest.json`
- 绿色打包产物包含 `runtime/VERSIONS.txt` 版本与哈希清单，`scripts/pack.sh` 在打包后校验必需文件与目录。
- 绿色打包：`bash scripts/pack.sh`，产物为 `dist/ClipVault/`。
- 验证技能：`.agents/skills/verify-clipvault/`。常用入口为 `python .agents/skills/verify-clipvault/scripts/control_clipvault.py doctor`，完整命令见 `.agents/skills/verify-clipvault/SKILL.md`。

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
| Git 提交主题与正文使用中文；Conventional Commits 前缀/scope 不变，历史提交同样要求中文 | 项目级 `.agents/skills/correct/SKILL.md` 的规则 + 人工复核 `git log --all`；提交语言 lint 在 backlog | 用中文重写描述，不翻译 `feat:` / `fix(app):` 等前缀；改写历史前导出 bundle 备份，改写后检查所有 refs |
