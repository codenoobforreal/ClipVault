# ClipVault M5 报告：Windows 绿色打包与大批量导入性能压测

> 日期：2026-12-16
> 结论：**M5 Windows 部分通过**。绿色目录 `dist/ClipVault/` 重新打包并校验（含 FFmpeg、libmpv、e_sqlite3、版本清单），拷贝到独立目录后可运行；M5 压测自测开发构建 11/11、绿色包 11/11、绿色包副本 11/11；M0–M4 回归在开发构建与绿色包上全部通过。**macOS 构建未实施**（按用户要求暂缓）。

## 1. 交付范围

### 1.1 绿色目录打包

`bash scripts/pack.sh` 重新生成自包含、免安装的 `dist/ClipVault/`：

| 内容 | 说明 |
|---|---|
| `ClipVault.exe` / `ClipVault.dll` + .NET 运行时 | `dotnet publish -c Release -r win-x64 --self-contained true` |
| `runtime/ffmpeg/ffmpeg.exe`、`ffprobe.exe` | FFmpeg 9.0.2-full_build（PATH 或 `FFMPEG_DIR`） |
| `runtime/libmpv/win-x64/libmpv-2.dll` | 默认取自 `runtime/libmpv/win-x64/libmpv-2.dll`（或 `LIBMPV_DLL`） |
| `e_sqlite3.dll` | Microsoft.Data.Sqlite 10.0.16 / SQLitePCLRaw 2.1.14 原生库 |
| `data/`、`proxies/`、`thumbs/`、`backups/` | 空可写目录；运行期生成日志、媒体库、缓存与导出 |
| `config.json` | `defaultQuality: "source"`，工具路径为 null（从捆绑目录解析） |
| `runtime/VERSIONS.txt` | **新增**：应用版本、构建配置、UTC 构建时间、.NET SDK、FFmpeg/FFprobe 版本与 SHA-256、libmpv SHA-256、SQLite 版本与 `e_sqlite3.dll` SHA-256 |

脚本新增打包后校验：必需文件（`ClipVault.exe`、`ClipVault.dll`、`e_sqlite3.dll`、`config.json`、`ffmpeg.exe`、`ffprobe.exe`、`libmpv-2.dll`、`runtime/VERSIONS.txt`）和四个可写目录缺一即失败退出。产物大小约 **652 MB**（主要为 FFmpeg 全量构建 ~220 MB + ffprobe ~220 MB + libmpv ~114 MB + .NET 自包含运行时）。

验证方式：
- `control_clipvault.py doctor --target dist`：12/12 通过，确认捆绑的 libmpv、ffmpeg、ffprobe 与 `dist/ClipVault` 数据根。
- 绿色包 M5 自测（`--target dist --scenario m5`）：报告记录的工具路径位于 `dist/ClipVault/runtime/ffmpeg/`。
- 把 `dist/ClipVault` 完整拷贝到 `.artifacts/verify-clipvault/portable-copy-m5/`，用独立 `CLIPVAULT_ROOT` 从副本运行 M5 自测：11/11，报告中的 ffmpeg/ffprobe 路径指向副本自身 `runtime/`，副本目录保持空 `data/`（可写根被隔离到外部目录）。

### 1.2 大批量导入性能优化

- `LibraryStore.IngestBatch(IReadOnlyList<IngestBatchItem>)`：**单连接、单事务**批量入库；逐条按路径或内容指纹复用已有条目（重复项更新技术参数），新条目插入并同步 FTS；提交后一次读回条目与关联。替代界面批量导入逐条开启事务与连接的方式。
- `LibraryView.IngestFilesAsync`：批量导入改为两阶段——先以最多 4 并发执行 FFprobe 探测 + 内容指纹计算，再调用 `IngestBatch` 单事务写入；错误信息、结果顺序与状态栏汇总格式（`新建 N 条，已存在 M 条`）保持兼容。单文件 `LibraryStore.Ingest` 与 `IngestBatch` 共用相同语义。

### 1.3 M5 压测自测（`--selftest-m5`）

`ClipVault.exe --selftest-m5 <video> --selftest-report <json>`（可选 `--selftest-m5-count N` 调整合成条目数，默认 1000；使用独立临时数据库与目录，结束后清理）。11 项检查：

1. 压测夹具准备：1000 个合成条目文件 + 20 个真实小视频（320×180 H.264，差异时长，指纹互不相同）。
2. 合成大批量入库（1000 条单事务批量写入）：耗时、吞吐、字段抽样与总数。
3. 重复批量入库去重（1000 条全部复用，不新增）。
4. 大库元数据写入与 FTS 同步（100 条编号/标题/演员/导演/类别，`Alpha`/`压测` 命中数）。
5. 大库搜索性能：关键词、中文、8 条件组合（期望 25 条）命中与耗时。
6. 大库分页与在线/丢失统计（limit/offset、HasMore、越界空页）。
7. 大库文件状态刷新与丢失标记（删除 1 个原片 → 1 条丢失）。
8. 大库 `.mblib` 备份导出与重建导入（1000 条，含 1 条缺失；归档大小/耗时、重建后元数据与 FTS）。
9. 真实视频界面批量入库（20 个视频走 `IngestFilesAsync`，并行探测 + 批量事务）。
10. 真实视频重复界面入库去重（全部已存在，界面列表不变）。
11. 压测数据最终一致性（批量库 / 重建库 / 界面库 / 归档）与进程工作集快照。

阈值设置偏宽松（合成批量 ≤20 s 且 ≥50 条/秒，搜索 ≤3 s，导出 ≤10 s，导入 ≤30 s，真实批量 ≤60 s），用于捕获性能回归而非精确微基准。

## 2. 实测结果

### 本机一次运行（Windows 10 x64，.NET 10.0.405）

| 指标 | 开发构建 | 绿色包 | 绿色包副本（独立根） |
|---|---|---|---|
| 自测总耗时 | 5385 ms | 5233 ms | 5369 ms |
| 夹具准备（1000 合成 + 20 真实） | 2193 ms | — | 2216 ms |
| 合成批量入库 1000 条 | 298 ms（3352 条/秒） | 285 ms（3506 条/秒） | 282 ms |
| 重复批量入库 1000 条（去重） | 224 ms | 229 ms | — |
| 元数据写入 100 条 + FTS | 135 ms | 139 ms | — |
| 搜索：Alpha / 压测 / 8 条件组合 | 1 / 2 / 2 ms | 2 / 2 / 2 ms | — |
| 分页 3 次查询 | 6 ms | 6 ms | — |
| 状态刷新 1000 条 | 20 ms | 21 ms | — |
| `.mblib` 导出 1000 条 | 36 ms，44,341 字节 | 36 ms，44,093 字节 | — |
| `.mblib` 重建导入 1000 条 | 284 ms | 304 ms | 291 ms |
| 真实视频 20 条界面批量入库 | 728 ms（27.4 条/秒） | 722 ms（27.7 条/秒） | 719 ms |
| 真实视频重复界面入库 | 792 ms | 704 ms | — |
| 进程工作集（压测后） | 190 MB | 183 MB | — |

绿色包中 FFmpeg/FFprobe 路径解析到 `runtime/ffmpeg/`，证明压测运行使用的是捆绑工具；绿色包副本报告中路径指向副本目录自身 `runtime/`。

### 回归结果

| 场景 | 开发构建 | 绿色包 |
|---|---|---|
| M5 压测自测 | 11/11 | 11/11 |
| M4 剪辑台 | 17/17 | 17/17 |
| M3 备份/导入 | 11/11 | 11/11 |
| M2 搜索/重定位 | 22/22 | 22/22 |
| M1 媒体库 | 20/20 | 20/20 |
| M0 播放链路 | 20/20 | 20/20 |

## 3. 代码与文件（M5 新增/修改）

```text
scripts/pack.sh                         版本清单 runtime/VERSIONS.txt + 打包后必需文件校验
src/ClipVault/Library/LibraryEntry.cs   新增 IngestBatchItem
src/ClipVault/Library/LibraryStore.cs   新增事务化 IngestBatch
src/ClipVault/Views/LibraryView.axaml.cs  批量导入改为并行探测/指纹 + IngestBatch
src/ClipVault/Views/MainWindow.SelfTest.M5.cs  --selftest-m5 11 项压测自测
src/ClipVault/Views/MainWindow.axaml.cs --selftest-m5 / --selftest-m5-count 路由
.agents/skills/verify-clipvault/scripts/control_clipvault.py  --scenario m5、--benchmark-count
dist/ClipVault/                        重新打包的绿色目录（652 MB，不入库）
```

证据：
- `testdata/m5-selftest.json`、`testdata/m5-selftest-dev.json`、`testdata/m5-selftest-dist.json`、`testdata/m5-selftest-portable.json`
- `testdata/m5-m0-regression.json`、`m5-m1-regression.json`、`m5-m2-regression.json`、`m5-m3-regression.json`、`m5-m4-regression.json`
- `.artifacts/verify-clipvault/m5-benchmark-dev/`、`m5-dist/`、`m5-reg-m0`..`m5-reg-m4/`、`m1-dist-regression` 等验证目录
- 绿色包副本：`.artifacts/verify-clipvault/portable-copy-m5/`（运行证据在 `.artifacts/verify-clipvault/roots/m5-portable-root/`）
- 版本清单：`dist/ClipVault/runtime/VERSIONS.txt`

## 4. 已知限制

- **macOS 未实施**：VideoToolbox 硬解、`NSView` 嵌入、`.app` 目录形态、签名与公证均未开始；`scripts/pack.sh` 仅支持 Windows x64。
- **压测数据构成**：1000 条合成条目使用伪技术参数与小文件，只压 SQLite 批量写入/FTS/搜索/备份链路；真实 FFprobe 链路只测了 20 个 320×180 小视频。上千个真实大文件的 FFprobe 耗时按单文件线性增长（每文件一次进程启动），预计是真实大批量导入的主要成本，尚未用大目录实测。
- **并行度**：界面批量导入固定 4 并发探测，未按 CPU/磁盘自适应；结果按输入顺序返回，单项探测失败仍保留技术参数为空入库的行为。
- **包体与许可**：绿色包约 652 MB；FFmpeg 为 full build，libmpv 来自开发副本，正式分发前仍需固定 libmpv 官方构建并确认 LGPL/GPL 合规。
- **发布流程**：`pack.sh` 会删除并重建 `dist/ClipVault`；在部分受限沙箱中直接执行该删除可能被策略拦截（本次在项目工作区执行成功）。未实现代码签名/安装器（绿色免安装目标不需要安装器）。
- **其他未验证项**：混合 DPI/缩放、Windows 7/8 兼容、拷贝到另一台机器的跨机运行（本次仅同机异目录验证）未覆盖。
