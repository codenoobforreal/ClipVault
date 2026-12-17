# M3 规格：.mblib 备份导出与导入重建

Status: done
来源：docs/project-summary.md 5.8 与里程碑 M3，术语见 GLOSSARY.md。

## 范围
- 导出：`.mblib` 单文件 zip，含 `manifest.json`（格式/版本/应用版本/导出时间/计数）与 `library.json`（条目、人员、类别、原片引用、内容指纹、创建/更新时间）；不含视频文件；空库可导出；临时文件原子改名。
- 导入：清空重建（Replace）与合并（Merge，按非空编号或内容指纹去重，元数据并集，保留现有标题，填充空编号）；事务执行；坏包校验（缺文件、版本过高、坏 JSON、清单不一致）。
- 文件引用：导入按路径存在性判定在线/丢失；可选目录扫描按大小预筛 + 内容指纹自动重绑定；界面导入后缺失时提示选择目录。
- 界面：导出备份…、导入备份菜单（合并导入/清空重建媒体库…），重建前真实确认对话框。
- `--selftest-m3` 11 项自测；M2/M1/M0 回归；绿色打包。

## 验证
- docs/m3-report.md
- testdata/m3-selftest.json、m3-m2/m1/m0-regression.json
- .artifacts/verify-clipvault/m3-backup-restore、m3-dist、m3/library-backup-toolbar.png
