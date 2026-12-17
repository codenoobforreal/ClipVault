# ClipVault M2 报告：多条件搜索筛选与文件追踪重定位

> 日期：2026-12-15
> 结论：**M2 通过**。开发构建与绿色包的 M2 自测均 22/22，M1 回归 20/20，M0 回归 20/20。

## 1. 交付范围

### 多条件搜索筛选
- 查询模型 `EntryQuery`：关键词、编号、演员、导演、类别、时长区间（最小/最大秒）、分辨率档位（4K / 1080p+ / 720p+ / 低于 720p）、视频编码、音频编码（含无音频）、文件状态（在线/丢失）。
- 文本关键词：先走 `entries_fts`（FTS5）匹配，并对编号、标题、人员、类别做 LIKE 子串兜底，兼容中文短语子串与特殊字符转义（`%`、`_`、`\`）。
- 结构化条件：演员/导演/类别走关联表 EXISTS 子查询，时长/分辨率/编码/状态走索引列；所有条件 AND 组合。
- 分页：`Search(query, limit, offset)` 返回分页条目与匹配总数、在线数、丢失数；界面每页 200 条，「加载更多」逐页追加并保留选中项。
- 元数据保存后 FTS5 行同步更新，旧标题不再命中、新标题立即可搜。
- 媒体库界面新增筛选栏：关键词、编号、演员、导演、类别、时长≥/≤、分辨率、视频编码、音频编码、状态、搜索、重置；无结果时显示筛选空态提示，非法时长输入在状态栏给出错误且不执行查询。

### 文件追踪与重定位
- 应用启动时 `AppServices.Initialize` 调用 `LibraryStore.RefreshFileStatuses()`，路径不可访问的条目自动标记为丢失。
- 媒体库刷新与重定位前后同步检查原片路径，状态在「在线/丢失」间切换。
- `RelocationService`：
  - 目标为丢失条目（或界面选中丢失条目时仅该条目）。
  - 使用丢失条目记录的文件大小分桶，扫描文件先按大小预筛，只对大小命中的候选计算内容指纹并比对。
  - 支持历史媒体目录（所有条目原片路径所在目录去重，含已消失的原目录）与用户指定目录（递归扫描，跳过重解析点、忽略无权访问项）；缺失目录记录错误但不中断。
  - 命中后更新 `file_path`、`file_mtime_utc`、`file_status=online`、`updated_at`；同大小但内容不同的诱饵文件不会误配。
- 媒体库界面新增「重定位历史目录」与「重定位目录…」按钮：
  - 历史目录：扫描历史媒体目录重定位全部丢失条目。
  - 指定目录：选择目录；当前选中条目丢失时只重定位该条目，否则重定位全部丢失条目；完成后自动刷新列表、计数与选中项并显示旧路径→新路径。
- 空筛选时状态栏/计数显示「匹配 N 条 · 在线 A · 丢失 B」，可直接看出仍丢失条目数。

## 2. 代码结构（M2 新增/修改）

```text
src/ClipVault/
├─ Library/EntryQuery.cs             EntryQuery / SearchResult
├─ Library/RelocationService.cs      大小预筛 + 内容指纹比对 + 历史/指定目录扫描
├─ Library/LibraryStore.cs           Search、GetMissingEntries、CountMissing、
│                                    GetHistoricalDirectories、RelocateEntry
├─ ViewModels/LibraryViewModel.cs    筛选字段/选项、查询构造与校验、分页、空态提示
├─ Views/LibraryView.axaml(.cs)      筛选栏、加载更多、重定位按钮与目录选择器入口
├─ Views/MainWindow.SelfTest.M2.cs   --selftest-m2 22 项自测
├─ AppServices.cs                    启动时刷新文件状态
└─ Views/MainWindow.axaml.cs         --selftest-m2 参数路由
```

## 3. 自测结果

| 场景 | 命令 | 结果 |
|---|---|---|
| 开发构建 M2 搜索/重定位 | `ClipVault.exe --selftest-m2 testdata/clip_4k_h264.mp4` | 22/22，约 0.6 s |
| 验证脚本 M2 | `control_clipvault.py selftest --scenario m2 --name m2-search-reloc` | 22/22 |
| 绿色包 M2 | `--target dist --scenario m2` | 22/22 |
| M1 媒体库回归 | `--selftest-library` / `--target dist --scenario library` | 20/20（开发与绿色包） |
| M0 播放回归 | `--selftest` / `--target dist` | 20/20（开发与绿色包） |

M2 自测 22 项覆盖：测试数据入库与状态、关键词 FTS5 命中、中文标题子串与人员名关键词、演员/导演/类别/编号/时长区间/分辨率/视频音频编码/文件状态筛选、8 条件组合筛选、分页与在线/丢失统计、元数据更新后 FTS 同步、界面筛选栏（多条件应用/空结果提示/非法时长拒绝/重置）、界面分页加载更多、移动改名后标记丢失、历史目录重定位（改命中、同大小诱饵不误配、缺失目录容错）、指定目录拒绝同大小不同内容诱饵、界面定向重定位选中丢失条目、界面扫描指定目录重定位其余丢失条目、界面丢失状态筛选。

报告与证据：
- `testdata/m2-selftest.json`
- `testdata/m2-m1-regression.json`、`testdata/m2-m0-regression.json`
- `.artifacts/verify-clipvault/m2-search-reloc/`、`.artifacts/verify-clipvault/m2-dist/`
- `.artifacts/verify-clipvault/m1-library-dist-regression/`、`.artifacts/verify-clipvault/m0-dist-regression/`
- 界面截图：`.artifacts/verify-clipvault/m2/library-filters.png`

## 4. 已知限制

- **自动重定位范围**：只扫描历史媒体目录和用户手动选择的目录，不监听文件系统变化（未接入 `FileSystemWatcher`）；目录需可被当前用户读取。
- **内容指纹**：仍为文件大小 + 首尾各 1 MB 的 XxHash64；同大小且首尾 1 MB 相同但中间内容不同的文件无法区分（后续可选全量哈希）。
- **扫描性能**：递归枚举为单线程同步扫描，在后台任务执行并更新进度；超大目录树的耗时取决于文件数量，大小预筛避免了对全部文件计算指纹。
- **文本搜索**：FTS5 使用 unicode61 分词，中文子串命中依赖 LIKE 兜底；结果仍按更新时间倒序，未实现相关度排序与高亮。
- **界面入口**：原生文件/目录选择器对话框本身仍通过注入选择结果驱动真实处理器；筛选栏与重定位按钮走真实视图模型与界面方法路径。
- **分页**：界面默认每页 200 条，`Search` 支持任意 limit/offset；未实现页码跳转。
