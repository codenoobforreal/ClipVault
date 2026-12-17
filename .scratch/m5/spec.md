# M5 规格（Windows 部分）：绿色打包与大批量导入性能压测

Status: done（macOS 构建暂缓）
来源：docs/project-summary.md 里程碑 M5。macOS 构建按用户要求不做。

## 范围
- 绿色打包：`scripts/pack.sh` 产出 `dist/ClipVault/`（自包含 .NET、ffmpeg/ffprobe、libmpv、e_sqlite3、可写目录、config.json），新增 `runtime/VERSIONS.txt` 版本/哈希清单与打包后必需文件/目录校验；验证绿色包自测与整目录拷贝后独立运行。
- 批量导入优化：`LibraryStore.IngestBatch` 单连接单事务批量入库（路径/指纹去重、FTS 同步、一次读回）；`LibraryView.IngestFilesAsync` 4 并发 FFprobe + 指纹，再单事务写入。
- 压测自测 `--selftest-m5` 11 项：1000 条合成批量入库/重复去重、100 条元数据与 FTS、关键词/中文/8 条件组合搜索、分页统计、状态刷新、1000 条 `.mblib` 导出/重建导入、20 个真实小视频界面批量入库与重复去重、最终一致性。
- 验证脚本 `--scenario m5`（可选 `--benchmark-count`）；M0–M4 回归。

## 验证
- docs/m5-report.md
- testdata/m5-selftest*.json、m5-m0..m4-regression.json
- .artifacts/verify-clipvault/m5-benchmark-dev、m5-dist、portable-copy-m5
