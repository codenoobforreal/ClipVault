# 数据库字段审计与 schema v5 补缺（2026-12-20）

范围：`data/library.db`（SQLite）六类对象——条目、人员、名称实体、条目关系、活动、备份包；从用户视角逐项检查"录入 / 查找 / 播放 / 剪辑 / 迁移"链路缺什么字段，并给出本轮处理结论。原则：只加有明确界面或查询场景的字段；一次迁移成批补齐，全部可空或带默认值，零回填、不删旧列。

## 1. 本轮落地（schema 4 → 5）

| 对象 | 新增字段 / 表 | 用户场景 | 界面 / 查询用法 |
|---|---|---|---|
| `entries` | `watch_progress REAL NOT NULL DEFAULT 0` | 看到一半暂停、切回媒体库或关闭应用，下次想知道看到哪 | 暂停/切回媒体库/关闭时回写播放位置；详情页显示「观看进度 mm:ss / 总时长（xx%）」 |
| `entries` | `last_edited_at TEXT NOT NULL DEFAULT ''` | 记得这条剪过，但忘了什么时候、还要不要继续剪 | 从条目导出剪辑结果后写入；详情页显示「最近剪辑」 |
| `entries` | `audio_language TEXT NOT NULL DEFAULT ''` | 想知道原片音轨是什么语言，按语言找片 | FFprobe 读取 `tags.language` 自动回填（`und` 忽略）；详情页显示、编辑模式可手改 |
| `entries` | `subtitle_languages TEXT NOT NULL DEFAULT ''` | 确认有没有中文字幕 / 是多语字幕 | FFprobe 收集内封字幕流语言标签，逗号分隔保存；详情页显示、编辑模式可手改 |
| `entry_file_paths` | `(id, entry_id, path, first_seen_at, last_seen_at, is_current)`，`UNIQUE(entry_id, path)` | 原片被挪过/改名过，想知道它以前在哪，或确认重定位找的是同一文件 | 入库/关联/重新探测/重定位时记录当前位置、旧位置降为历史；详情页列示历史位置；随备份 v4 导出/导入 |

迁移实现：`EnsureColumn` 增量补列（缺列即 `ALTER TABLE ADD COLUMN`）+ `CREATE TABLE IF NOT EXISTS entry_file_paths`；`PRAGMA user_version=5`；旧库（v1/v2/v3/v4）升级后默认值即为空/0，不触碰既有数据；FTS 表随版本升级重建。备份包 `SupportedSchemaVersion=4`，新旧字段在 `manifest.json` / `library.json` 中向前兼容（旧包缺字段按默认值处理）。

## 2. 全量缺口表

### 2.1 条目（entries）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 观看进度 | 续播、判断哪些片看了一半 | 是 | 加 `watch_progress`，播放暂停/切库/关闭回写，详情页展示 |
| 音轨语言 / 字幕语言 | 按语言找片、确认字幕语种 | 是 | 加两列；FFprobe 自动回填 + 编辑可覆盖 |
| 文件位置历史 | 文件迁移后追溯旧路径 | 是 | 加 `entry_file_paths`，详情页列历史位置 |
| 最近剪辑时间 | 判断最近是否导出过、继续剪辑 | 是 | 加 `last_edited_at`；导出成功回写 |
| 标签（tag） | 轻量分组 | 否 | **不加**：`GLOSSARY.md` 明确类别的统一语言就是「标签」，类别已有别名/说明/slug/归并；再加标签会形成第二套分面，同义词归并与统计都要做两遍 |
| 观看历史流水（每次观看独立记录） | 回看观看记录、统计连续观看 | 否 | 当前只有 `last_watched_at` + `watch_count`；如要做「观看记录时间线/统计」再建 `entry_watch_events`，本轮无界面场景 |
| 分级 / 地区 / 时长分级等属性 | 家长控制、按地区筛 | 否 | 无明确录入与筛选场景，避免预埋空列 |
| 条目类型（正片/花絮/预告） | 区分成片与素材 | 否 | 无场景；如未来需要，优先并入类别体系而非新字段 |

### 2.2 人员（people / person_*）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 性别、国籍、身高、血型等 | 人物资料卡 | 否 | 无明确使用场景；只保留已确认的显示名/真名/艺名使用/社交账号/生日/出生地/简介/头像/图片 |
| 姓名变更历史 | 艺名停用后重拾 | 已有 | `person_name_usages`（含 `valid_from`/`valid_to`/`kind`）已覆盖，无需新增 |
| 多平台账号 | 同一人多个平台、迁移账号 | 已有 | `person_social_accounts` + `social_platforms` 已覆盖，含主账号与有效期 |
| 人员-条目合作次数/首次合作 | 人物页统计 | 否 | 可由 `entry_people` 聚合查询得出，不落冗余列 |

### 2.3 名称实体（categories / series / publishers）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 系列/出版商的别名与说明 | 系列同义名归并 | 部分已有 | 两者已有 `name`/`description`；别名、`slug`、`merged_into_id` 目前仅类别具备。无实际归并场景前不扩列，避免空字段 |
| 实体创建/更新时间 | 按最近编辑排序 | 否 | 仅类别有 `created_at`/`updated_at`；当前页面不排序实体，后续有列表页时再统一补 |
| 类别图标/颜色 | 分类视觉标识 | 否 | 无场景 |

### 2.4 条目关系（content_groups / entry_segment_matches / entry_people / entry_categories）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 片段映射置信度来源 | 自动匹配 vs 人工标注 | 已有字段 | `confidence` 字段已存在（默认 1），当前录入均为人工，暂不增加来源枚举 |
| 同内容组说明 | 组备注 | 否 | `content_groups` 仅有时间戳；组本身只表达等价关系，说明放条目备注即可 |
| 条目-人员合作角色细分 | 多角色（编剧/摄影） | 否 | 当前产品范围只有演员/导演两类角色，避免 CHECK 约束频繁迁移 |

### 2.5 活动（activities）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 操作详情 / 前后值 | 审计回滚 | 否 | `kind + entry_id + summary + created_at` 已覆盖主页最近活动；上限 10000 条自动裁旧。审计回滚属新能力，不靠加列解决 |
| 活动关联人员/类别 | 点击活动直接定位 | 否 | 目前活动通过 `entry_id` 跳转条目即可 |

### 2.6 备份（.mblib）

| 缺口 | 用户场景 | 是否本轮加 | 结论 |
|---|---|---|---|
| 新条目字段随包迁移 | 换机后观看进度/语言/最近剪辑不丢 | 是 | 备份 schema v3 → v4：`watchProgressSeconds`、`lastEditedAt`、`audioLanguage`、`subtitleLanguages`、`pathHistory` 随 `library.json` 导出/导入；旧 v1–v3 包缺字段走默认值 |
| 文件路径历史多值 | 原片移动历史还原 | 是 | 备份 v4 携带 `pathHistory`，新库导入时写入 `entry_file_paths` 历史行 |
| 剪辑工程侧车（.cvproj.json） | 项目随备份迁移 | 否 | 剪辑工程固定在原片同目录侧车或 `data/projects/`，不属于媒体库元数据；备份仍只含媒体库与图片资产 |

## 3. 迁移与兼容性检查清单

- schema 版本：`LibraryStore.SchemaVersion = 5`；`PRAGMA user_version` 在 `Initialize()` 事务末尾更新。
- 旧库：`CreateTablesSql` 建新表，`EnsureEntryColumns` 逐列补齐；`MigrateLegacySchema`（v1/v2）与 `MigrateRelationSchema`（v3/v4）保持幂等，重复执行 `Initialize()` 无副作用。
- 数据不回填：新增列默认 `''` / `0`，历史行不猜测语言、进度或剪辑时间。
- 备份兼容：`BackupManifest.SupportedSchemaVersion = 4`；导出 manifest 与 library 均标 4；读取 v1/v2/v3 包仍通过。
- 失败处理：`RecordWatchProgress` 对 NaN/Infinity/负值归零并按 `duration` 截断；不存在的条目抛「条目不存在或已被删除」；`TouchLastEdited` 同样校验；路径历史写入与条目更新同事务。
