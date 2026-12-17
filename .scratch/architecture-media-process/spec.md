# 架构深化：媒体进程 module

Status: done
来源：架构评审 Top recommendation（候选 02）。目标：把 6 个生产 module 各自复制的 FFmpeg/FFprobe 进程管道收进一个 deep module，提供真实进程与 fake runner 两个 adapter。

## 范围

- 新增 `Media/MediaProcess.cs`：`IMediaProcess.RunAsync`（唯一 seam 方法）、`SystemMediaProcess` 真实 adapter（启动、UTF-8 stdio、`-progress` 解析、取消杀进程树、统一退出码结果）、`MediaProcessResult.EnsureSuccess()`（400 字符 stderr 尾部）、`MediaTempFile.Beside/Commit/Dispose`（唯一 `.part-<guid>`、原子改名、未提交清理）、`MediaFiles`（可用阈值、删除）。
- 调用方迁移：`MediaProbe`、`ClipProbe`、`KeyframeService`、`ProxyService`、`ThumbnailService`、`EditService` 都走注入的 `IMediaProcess`；`KeyframeService.Parse` 纯化；`MainWindow.SelfTest.M4.cs` 夹具生成也走 `SystemMediaProcess`。
- 新增 `--selftest-media` 11 项自测（3 项真实 adapter + 8 项 fake adapter），验证脚本 `--scenario media`。
- 回归：M0 20/20、proxy-failure 6/6、M1 20/20、M2 22/22、M3 11/11、M4 17/17、M5 11/11（开发 + 绿色包）。

## 验证

- `docs/media-process-module.md`
- `testdata/media-process-selftest.json`、`testdata/media-process-selftest-dist.json`
- `testdata/media-reg-*.json`
- `.artifacts/verify-clipvault/final-media-dev/`、`final-media-dist/`
