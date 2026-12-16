# libmpv：第三方二进制

推荐用 `powershell -ExecutionPolicy Bypass -File scripts/fetch-runtime.ps1` 获取本文件与 `runtime/ffmpeg/` 所需的全部二进制（固定 URL + SHA-256 校验，GitHub 走 gh-proxy 镜像回退，FFmpeg 成套安装）。以下为手工放置说明。

开发运行和 `--selftest` 需要 64 位 `libmpv-2.dll`，client API 为 2.x。该二进制不入库，放到下面的路径：

```text
runtime/libmpv/win-x64/libmpv-2.dll
```

- 应用从该路径加载。也可以在根目录 `config.json` 中用 `libmpvPath` 覆盖。
- 设置 `CLIPVAULT_ROOT` 后，工具仍从捆绑目录解析，`libmpvPath` 覆盖同样有效。
- 绿色打包脚本 `scripts/pack.sh` 会把该文件复制到 `dist/ClipVault/runtime/libmpv/win-x64/`。
- 官方 Windows 构建下载地址见 `docs/project-summary.md` §10。当前使用 `zhongfly/mpv-winbuild` 的 LGPL 构建 `mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z`（mpv commit `9880c3f7a5`），仅取其中的 `libmpv-2.dll`（102,971,904 字节）。
  - 下载：`https://github.com/zhongfly/mpv-winbuild/releases/download/2026-12-15-9880c3f7a5/mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z`（通过 gh-proxy 镜像加速）。
  - 压缩包 SHA-256：`a5036bf918ccc1f2d0c02d249ab7303ae8c79c0d5a2e36b16f2e1c87f7a50479`，与 GitHub Releases API 资产 digest 一致。
  - 该构建为 LGPL 变体，正式分发前仍需保留许可与源码声明。

`runtime/ffmpeg/` 同样不入库。开发期可以从 PATH 查找 `ffmpeg.exe` 和 `ffprobe.exe`；打包时 `scripts/pack.sh` 会把它们复制到 `dist/ClipVault/runtime/ffmpeg/`。
