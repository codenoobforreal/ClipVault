# ClipVault M3 报告：.mblib 备份导出与导入重建

> 日期：2026-12-15
> 结论：**M3 通过**。开发构建与绿色包的 M3 自测均 11/11，M2 回归 22/22，M1 回归 20/20，M0 回归 20/20。

## 1. 交付范围

### 备份导出
- `BackupService.Export` 生成单文件 zip 归档 `.mblib`：
  - `manifest.json`：`format`（ClipVault.mblib）、`schemaVersion`（1）、`appVersion`、`exportedAt`、`entryCount`、`peopleCount`、`categoryCount`。
  - `library.json`：条目列表（编号、标题、时长/分辨率/帧率/视频编码/profile/像素格式/音频参数/码率/大小/容器等全部技术参数、原片路径、内容指纹、文件状态、文件修改时间、入库/更新时间、演员/导演/类别）、聚合的 `people`（name/role）与 `categories`。
- 不包含视频文件本身；导出时写 `.part` 临时文件后原子改名，UTF-8 无 BOM、中文可读、camelCase JSON。
- 空媒体库可导出（清单条目 0）。

### 导入重建 / 合并
- `BackupService.ReadArchive` 严格校验：zip 损坏、缺少 `manifest.json` / `library.json`、JSON 无法解析、schemaVersion 高于支持版本、manifest 条目数与 library 不一致，均给出明确 `InvalidDataException` 中文错误，且不会修改现有媒体库。
- **重建模式（Replace）**：事务内清空现有 `entries`、关联表、`people`、`categories`、`entries_fts` 后按备份重建；原片视频文件不删除；导入时按当前机器文件路径判定在线/丢失。
- **合并模式（Merge）**：按非空编号或内容指纹匹配现有条目；命中则合并元数据（演员/导演/类别取并集并保序、保留现有非空标题与编号、现有编号为空时用备份编号填充），不重复创建条目；未命中则新增。事务执行。
- 导入后的新条目自动判定原片状态：路径存在→在线并更新修改时间；不存在→丢失并保留原路径与指纹，不猜测绑定。
- 可选 `ImportOptions.RelocateDirectory`：导入后自动扫描目标目录，按文件大小预筛 + 内容指纹比对把缺失的新条目重新绑定到移动/改名后的原片（复用 M2 `RelocationService`）。
- `BackupImportSummary` 返回备份总数、新增、合并、清空旧条目数、缺失数、重绑定数与本批次条目 ID。

### 界面入口
- 工具栏新增「导出备份…」「导入备份 ▾」：
  - 导出：原生保存文件选择器（默认文件名 `ClipVault-yyyyMMdd-HHmmss.mblib`），成功后状态栏显示条目数与文件大小。
  - 导入菜单：「合并导入…」直接选择 `.mblib` 导入；「清空重建媒体库…」先弹出真实确认对话框（显示当前条目数、说明不删除原片），确认后选择备份包导入，取消则不做任何改动。
  - 导入完成后刷新列表并选中新条目；若新导入条目存在缺失原片，提示并打开目录选择器选择目标目录，自动扫描重绑定，状态栏汇总「新增/合并/清空/缺失/重绑定」结果。
- 自测用选择器接缝：`ExportPathOverride`、`ImportPathOverride`、`FolderPickerOverride` 驱动真实处理路径。

## 2. 代码结构（M3 新增/修改）

```text
src/ClipVault/
├─ Backup/BackupModels.cs        manifest/library/entry DTO、ImportOptions、ImportSummary
├─ Backup/BackupService.cs       导出、归档校验、导入编排、可选目录自动重绑定
├─ Library/LibraryStore.cs       新增事务化 ImportEntries（重建清空/合并去重/元数据并集/关联与 FTS 同步）
├─ Views/LibraryView.axaml(.cs)  导出/导入按钮与菜单、确认对话框、自动重绑定流程、选择器接缝
├─ Views/MainWindow.SelfTest.M3.cs  --selftest-m3 11 项自测
├─ Views/MainWindow.axaml.cs     --selftest-m3 参数路由
└─ .agents/skills/verify-clipvault/scripts/control_clipvault.py  新增 --scenario m3
```

## 3. 自测结果

| 场景 | 命令 | 结果 |
|---|---|---|
| 开发构建 M3 备份/导入 | `ClipVault.exe --selftest-m3 testdata/clip_4k_h264.mp4`，或验证脚本 `--scenario m3 --name m3-backup-restore` | 11/11，约 2.0 s |
| 绿色包 M3 | `--target dist --scenario m3 --name m3-dist` | 11/11 |
| M2 回归（开发） | `--selftest-m2` | 22/22 |
| M2 回归（绿色包） | `--target dist --scenario m2` | 22/22 |
| M1 回归（开发/绿色包） | `--selftest-library` / `--scenario library` | 20/20 |
| M0 回归（开发/绿色包） | `--selftest` / `--target dist` | 20/20 |

M3 自测 11 项覆盖：归档结构与空库导出（仅 manifest.json + library.json、无 mp4、清单计数）、重建导入空库并逐字段往返一致 + FTS、重建导入覆盖非空库并清理旧人员/类别/FTS、合并导入编号/指纹去重 + 元数据并集 + 保留现有标题 + 填充空编号 + 保留无关条目、坏包校验（缺 library.json / 版本过高 / JSON 损坏 / 清单不一致）、导入路径不可用标记丢失、导入时扫描目标目录自动重绑定、界面导出、界面合并导入（文件选择 + 缺失提示 + 目录扫描 + 列表刷新）、界面重建取消保留、界面重建确认清空并自动重绑定。

报告与证据：
- `testdata/m3-selftest.json`、`testdata/m3-m2-regression.json`、`testdata/m3-m1-regression.json`、`testdata/m3-m0-regression.json`
- `.artifacts/verify-clipvault/m3-backup-restore/`、`.artifacts/verify-clipvault/m3-dist/`
- `.artifacts/verify-clipvault/m2-dist-regression/`、`m1-dist-regression/`、`m0-dist-regression/`
- 界面截图：`.artifacts/verify-clipvault/m3/library-backup-toolbar.png`

## 4. 已知限制

- **归档内容**：不包含视频文件；跨机器还原后需要原片可用（原路径存在，或导入时/导入后用目录扫描按内容指纹重绑定）。
- **合并规则**：按非空编号或内容指纹匹配；编号与指纹都不同但实际同一视频会新建条目（需先清理重复条目或使用重建模式）。合并时技术参数与文件路径保留现有条目，不覆盖。
- **重建确认**：重建会清空当前媒体库条目与元数据（不可撤销），自测通过真实确认对话框验证取消/确认；用户误确认后需依赖其他备份恢复。
- **归档校验**：校验结构/版本/清单计数，未对超大规模或恶意 zip 做解压大小上限防护（桌面本地文件工具场景）。
- **原生对话框**：保存/打开文件选择器与目录选择器的原生窗口仍通过注入路径驱动真实处理器，未做 OS 级 UI 自动化。
