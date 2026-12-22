# ClipVault 第三方组件与许可声明

本文件随绿色目录分发（复制为 `dist/ClipVault/THIRD-PARTY-NOTICES.txt`），完整许可证文本在 `licenses/`（同时复制到分发目录 `licenses/`）。

## 随包分发的组件

| 组件 | 版本 / 构建 | 许可 | 来源与源码 |
|---|---|---|---|
| FFmpeg / FFprobe | 7.1-full_build-shared（GyanD/codexffmpeg 7.1 共享库完整构建；含 `ffmpeg.exe`、`ffprobe.exe` 与 `av*/sw*/postproc` 运行时 DLL） | GPLv3（构建启用 GPL 组件，如 libx264） | 二进制：https://github.com/GyanD/codexffmpeg/releases/tag/7.1 ；源码：https://ffmpeg.org/download.html（对应 tag `n7.1`，https://github.com/GyanD/codexffmpeg） |
| libmpv | zhongfly/mpv-winbuild LGPL 构建 `mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z`（mpv commit `9880c3f7a5`，仅取 `libmpv-2.dll`） | LGPLv2.1+ | 构建：https://github.com/zhongfly/mpv-winbuild/releases/tag/2026-12-15-9880c3f7a5 ；源码：https://github.com/mpv-player/mpv/tree/9880c3f7a5 |
| SQLite | `e_sqlite3.dll`（Microsoft.Data.Sqlite 11.0.1 / SQLitePCLRaw.bundle_e_sqlite3 3.0.5） | SQLite 公有领域；Microsoft.Data.Sqlite 与 SQLitePCLRaw 为 MIT | https://www.sqlite.org/copyright.html |
| .NET 运行时 | .NET 11（NativeAOT 静态链接进 `ClipVault.exe`） | MIT | https://github.com/dotnet/runtime |
| Windows App SDK / WinUI 3 / Win2D | `Microsoft.WindowsAppSDK.WinUI` 2.7.2、`Microsoft.Graphics.Win2D` 1.4.0 及随包运行时 DLL | Microsoft 软件许可条款 | https://github.com/microsoft/WindowsAppSDK ；https://github.com/microsoft/Win2D |

## 版本固定与合规说明

- FFmpeg 与 libmpv 的二进制版本与 SHA-256 固定记录在 `scripts/fetch-runtime.cs`、`runtime/libmpv/README.md` 以及分发目录的 `runtime/VERSIONS.txt`。
- FFmpeg 使用 GPLv3 构建、libmpv 使用 LGPLv2.1+ 构建；对应源码可按上表的 tag / commit 获取。
- 当前发布按 GPLv3 与 LGPLv2.1+ 义务随包附带许可证文本（`licenses/GPL-3.0.txt`、`licenses/LGPL-2.1.txt`）。若未来改为闭源分发，需重新评估 FFmpeg 构建（去除 GPL 组件或改用 LGPL 兼容构建）与 libmpv 的 LGPL 动态链接义务。

## 测试素材（不随包分发）

`testdata/` 下的测试视频由 `scripts/make-testdata.cs` 从 **Tears of Steel**（Mango Open Movie Project，Blender Foundation，2012）的 4K 母版派生。

- 作品与许可：Tears of Steel © Blender Foundation | mango.blender.org，按 [CC BY 3.0](https://creativecommons.org/licenses/by/3.0/) 授权
- 来源与派生参数见 `testdata/README.md`
- 这些文件被 `.gitignore` 忽略，**不进入仓库、不随绿色目录分发**，因此 CC BY 3.0 的署名义务只在本机测试场景下成立；若未来随包分发，需保留上述署名与许可链接。