# libmpv：第三方二进制

开发运行和 `--selftest` 需要 64 位 `libmpv-2.dll`，client API 为 2.x。该二进制不入库，放到下面的路径：

```text
runtime/libmpv/win-x64/libmpv-2.dll
```

- 应用从该路径加载。也可以在根目录 `config.json` 中用 `libmpvPath` 覆盖。
- 设置 `CLIPVAULT_ROOT` 后，工具仍从捆绑目录解析，`libmpvPath` 覆盖同样有效。
- 绿色打包脚本 `scripts/pack.sh` 会把该文件复制到 `dist/ClipVault/runtime/libmpv/win-x64/`。
- 官方 Windows 构建下载地址见 `docs/project-summary.md` §10。当前使用 SubtitleEdit 附带的 v0.41.0-923 副本，正式分发前需要换成固定版本并确认许可。

`runtime/ffmpeg/` 同样不入库。开发期可以从 PATH 查找 `ffmpeg.exe` 和 `ffprobe.exe`；打包时 `scripts/pack.sh` 会把它们复制到 `dist/ClipVault/runtime/ffmpeg/`。
