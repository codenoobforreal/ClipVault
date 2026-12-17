# M4 规格：剪辑台（无损裁剪 / 多段合并）

Status: done
来源：docs/project-summary.md 5.5–5.7 与里程碑 M4，术语见 GLOSSARY.md。

## 范围
- 剪辑台界面：播放器工具栏/媒体库详情进入；内嵌 libmpv 播放器复用；画质档位下拉在剪辑中仍可切换代理预览（720p 等）。
- 关键帧时间轴：进入剪辑显示缩略图条（FFmpeg 预抽 10 帧拼图，缓存 thumbs/<指纹>_strip.jpg，优先代理）；片段区间叠加；关键帧刻度保留。
- 裁剪点：起点必须关键帧，终点关键帧或片尾；播放头吸附并提示偏移；手动输入非关键帧/非法区间拒绝并提示。
- 片段列表：多段添加/移除/清空，按顺序导出，列表与时间轴区间、计数同步。
- 导出：单段无损裁剪（-ss/-to -c copy）；多段参数一致 concat demuxer -c copy 无损合并；参数不一致自动 concat 滤镜重编码（x264/AAC）并明确标注；-progress 进度、可取消、临时文件清理、原子改名。
- 系统播放器兜底：剪辑台按钮真实启动外部播放器；libmpv 加载失败自动用系统默认播放器打开；缺失原片分支提示。
- `--selftest-m4` 17 项自测；M3/M2/M1/M0 回归；绿色打包。
- 截图：`.artifacts/verify-clipvault/m4/edit-desk.png`。

## 验证
- docs/m4-report.md
- testdata/m4-selftest.json、m4-m3/m2/m1/m0-regression.json
- .artifacts/verify-clipvault/m4-edit-desk、m4-dist、m4/edit-desk.png
