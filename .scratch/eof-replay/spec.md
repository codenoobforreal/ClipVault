# 片尾停帧/重播状态修复规格

Status: done
触发：回归测试界面在视频结束后停在 00:11.99 / 00:12.00，按钮仍显示「播放」，看起来卡住。

## 根因
- mpv 设置 `keep-open=yes`、`keep-open-pause=yes`：播放到片尾停在末帧并自动暂停。
- `MpvPlayer` 观测 `eof-reached`，但 `MainWindow` 未订阅 `EofChanged`；界面无结束态，按钮只按暂停显示「播放」，进度停在 11.99/12.00。
- 重播仅依据点击时的 `EofReached` 属性，受 mpv `eof-reached` 与 `pause` 属性事件先后影响。
- 修复过程中发现：在 `SyncPausedUi(false)` 里清除结束态会与 eof 事件竞争，导致 `eof=True、pause=True` 但 `IsEnded=False、按钮=播放`；结束态只能由 eof=false、显式重播、seek/换源/换片清除。

## 修复
- `MainViewModel.IsEnded`；订阅 `EofChanged`：到片尾显示按钮「重播」、进度 12.00/12.00、徽标追加「已播放完毕」。
- `TogglePlayPause` 到片尾判定：`EofReached || IsEnded || position >= duration - 0.05` → seek 0 后恢复播放。
- 时间轴单击/拖拽/←→ seek 离开片尾时立即清除结束态并刷新按钮文案；换源/换片重置。
- 真实点击与空格重播均有测试；新增 `--selftest-eof` 6 项（开发构建与绿色包）。

## 验证
- docs/eof-replay-fix.md
- testdata/eof-playback-selftest.json、eof-playback-selftest-dist.json
- .artifacts/verify-clipvault/eof-selftest-dev、eof-selftest-dist、eof-fixed-ui.png
- M0/M1/M2/M3/M4/M5/media/proxy-failure 开发与绿色包回归全通过
