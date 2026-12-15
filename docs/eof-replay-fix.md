# 修复记录：回归测试界面停在片尾（片尾状态与重播）

> 日期：2026-12-16

## 1. 现象与复现

以 `testdata/clip_4k_h264.mp4`（12 秒）启动播放器并自然播放到结束，界面停在最后一帧，进度显示 `00:11.99 / 00:12.00`，播放按钮仍显示「播放」，状态徽标只显示 `原片 · 3840×2160 · H.264 · D3D11VA 硬解`，没有「已结束」提示，看起来像界面卡死。

复现命令：
```bash
python .agents/skills/verify-clipvault/scripts/control_clipvault.py launch --video testdata/clip_4k_h264.mp4 --root .artifacts/verify-clipvault/roots/eof-live
# 等待约 13 秒到片尾后截图
python .agents/skills/verify-clipvault/scripts/control_clipvault.py screenshot --out .artifacts/verify-clipvault/eof-before.png
```

实测播放器窗口并未失去响应：片尾点击「播放」或按空格可以重新播放。但界面没有任何“已播放完毕”的结束态，进度停在 11.99，重播判定只依赖点击瞬间的 `eof-reached` 属性值，存在事件先后竞争；用户看到的状态与“暂停”无法区分，容易判定为卡住。

## 2. 根因

1. `MpvPlayer` 为确定性嵌入播放设置了 `keep-open=yes` 与 `keep-open-pause=yes`：播放到片尾时停在最后一帧并自动暂停，这是预期底层行为。
2. `MpvPlayer` 观测了 `eof-reached` 并暴露 `EofChanged`，但 `MainWindow` 没有订阅它；界面仅由 `PausedChanged` 驱动，片尾只表现为普通暂停，按钮文案是「播放」，没有结束态。
3. mpv 的 `time-pos` 在片尾的最后一个值是 11.99，界面进度因此显示 `00:11.99 / 00:12.00`。
4. `TogglePlayPause` 原先只在 `_player.EofReached` 为真时执行 seek 0；`eof-reached` 与 `pause` 属性事件到达 UI 线程的先后顺序不固定，点击瞬间可能读到过期的结束标志。
5. 修复过程验证到另一个竞争：若在 `SyncPausedUi(false)` 中清除结束态，`eof-reached=true` 事件先于 `pause=true` 到达时，`IsEnded` 会被立刻清掉，实测表现为 `eof=True、pause=True` 但 `IsEnded=False、按钮=播放`（`--selftest-eof` 首轮失败正是此原因）。

## 3. 修复内容

- `MainViewModel.IsEnded` 结束态；`ResetForNewFile` 重置。
- `MainWindow` 订阅 `EofChanged`：
  - 到片尾：`IsEnded=true`，进度与时间显示吸附到完整时长（`00:12.00 / 00:12.00`），按钮显示「重播」，徽标追加「· 已播放完毕」。
  - `eof=false`：清除结束态。
- 结束态只能由 `eof=false`、显式重播、seek 离开片尾、换片/换源清除；`SyncPausedUi` 不再根据 `paused=false` 清除结束态，避开属性事件竞争。
- `TogglePlayPause` 重播判定：`EofReached || IsEnded || (position >= duration - 0.05)` → seek 0、清结束态、恢复播放并刷新文案。鼠标点击按钮与空格共用此路径。
- 时间轴单击/拖拽、←/→ 相对 seek 离开片尾时通过 `MarkSeekedAwayFromEnd` 立即清结束态并刷新按钮文案，不再等待 mpv 属性事件。
- 进度显示：`IsEnded && EofReached` 时忽略滞后的 11.99 `time-pos`，保持显示 12.00。
- 切换代理/切回原片时按目标位置是否为片尾恢复 `IsEnded`。

## 4. 验证

新增 `--selftest-eof <video> [--selftest-report <json>]`（验证脚本 `selftest --scenario eof`），6 项检查：

1. libmpv 初始化
2. 原片加载
3. 播放到片尾：停在末帧并显示「重播 / 已播放完毕」（进度 12.000/12.000）
4. 片尾按空格重播：回到开头并恢复播放（位置推进）
5. 片尾点击播放按钮重播（`TogglePlayPause`，与按钮同一处理器）：回到开头并恢复播放
6. mpv 运行日志无 error/fatal

实测结果：

| 场景 | 命令 | 结果 |
|---|---|---|
| 开发构建片尾自测 | `control_clipvault.py selftest --video testdata/clip_4k_h264.mp4 --name eof-selftest-dev --scenario eof` | 6/6，wall 4.0 s |
| 绿色包片尾自测 | 同上加 `--target dist` | 6/6，wall 4.1 s |
| 开发构建回归 | M0 20/20；proxy-failure 6/6；M1 20/20；M2 22/22；M3 11/11；M4 17/17；M5 11/11；media 11/11 | 全部通过 |
| 绿色包回归 | 同上 `--target dist` | 全部通过 |
| 界面验收 | `.artifacts/verify-clipvault/eof-fixed-ui.png` | 片尾显示「重播」、`00:12.00 / 00:12.00`、徽标「已播放完毕」 |

证据：
- 报告：`testdata/eof-playback-selftest.json`、`testdata/eof-playback-selftest-dist.json`
- 验证目录：`.artifacts/verify-clipvault/eof-selftest-dev/`、`eof-selftest-dist/`、`eof-reg-dev-*/`、`eof-reg-dist-*/`
- 界面截图：`.artifacts/verify-clipvault/eof-fixed-ui.png`
- 绿色包：`dist/ClipVault/` 已重新发布并更新 `runtime/VERSIONS.txt`

## 5. 行为说明

- 视频仍按 `keep-open` 设计停在片尾，不自动循环；现在片尾有明确的「重播」与「已播放完毕」状态，点击按钮或按空格会从头重播并恢复进度推进。
- 切换画质/代理到片尾时仍保持暂停在片尾；再点「重播」可重新从头播放。
- 原有 M0 自测（20 项）检查的是中段暂停/恢复、seek、代理切换，不受新增结束态影响；全部保持通过。
