# libmpv（第三方二进制，不随 git 提交）

开发运行需要 64 位 `libmpv-2.dll`（client API 2.x）。该二进制不入库，请按 `docs/project-summary.md` §8 获取后放到：

```
runtime/libmpv/win-x64/libmpv-2.dll
```

- 开发运行 / `--selftest` 会从该路径加载；也可在根目录 `config.json` 中用 `libmpvPath` 覆盖。
- 绿色打包脚本 `scripts/pack.sh` 会把该文件拷入 `dist/ClipVault/runtime/libmpv/win-x64/`。
- `runtime/ffmpeg/` 同理不入库（开发期可从 PATH 回退；打包时 `scripts/pack.sh` 会拷入 `dist/ClipVault/runtime/ffmpeg/`）。
