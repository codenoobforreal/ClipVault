# M1 规格：应用骨架与媒体库

Status: done
来源：docs/project-summary.md 里程碑 M1，术语见 GLOSSARY.md。

## 范围
- 应用骨架：默认启动进入媒体库视图，保留 M0 播放器视图，工具栏互相切换；打开本地视频即触发入库。
- SQLite `data/library.db`：entries、people、categories、entry_people、entry_categories、entries_fts；WAL、外键级联、user_version=1。
- 入库：FFprobe 自动回填技术参数，内容指纹去重（同一原片改名后仍复用条目）。
- 元数据：编号、标题、演员、导演、类别录入与更新；非空编号唯一；删除条目级联清理但不删原片。
- 文件状态：在线/丢失；重新探测回填技术参数。
- 系统默认播放器打开原片（Shell 关联）。
- `--selftest-library` 20 项自测（含文件选择器入口、窗口拖放、删除确认对话框、真实外部播放器进程）；M0 `--selftest` 20 项回归；绿色打包。

## 验证
- docs/m1-report.md
- testdata/m1-selftest-library.json、m1-selftest-library-hevc10.json
- .artifacts/verify-clipvault/m1-library-h264、m1-library-dist、m0-dist-regression
