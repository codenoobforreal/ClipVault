# M2 规格：多条件搜索筛选与文件追踪重定位

Status: done
来源：docs/project-summary.md 5.3/5.4 与里程碑 M2，术语见 GLOSSARY.md。

## 范围
- 搜索筛选：关键词（FTS5 + LIKE 子串兜底）、编号、演员、导演、类别、时长区间、分辨率、视频/音频编码、文件状态；AND 组合；分页与在线/丢失计数。
- 界面：筛选栏、搜索/重置、加载更多、空结果与非法时长提示。
- 文件追踪：启动与刷新时检查原片路径标记在线/丢失。
- 重定位：历史媒体目录与指定目录扫描；文件大小预筛 + 内容指纹比对；同大小诱饵不误配；选中丢失条目定向重定位或全部丢失条目；更新路径与状态；缺失目录容错。
- `--selftest-m2` 22 项自测，M1/M0 回归，绿色打包。

## 验证
- docs/m2-report.md
- testdata/m2-selftest.json、m2-m1-regression.json、m2-m0-regression.json
- .artifacts/verify-clipvault/m2-search-reloc、m2-dist、m2/library-filters.png
