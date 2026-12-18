# 测试分层边界

MSTest 4.5.2 单框架，层由 `TestCategory` 标记；命令、过滤与门禁见 `AGENTS.md`、csproj/runsettings 与 `scripts/gate.cs`，本文件只记判断边界。

| 层 | 放什么 | 边界 |
|---|---|---|
| `Unit` | 纯逻辑与内存状态：解析、规划、状态机、ViewModel | 不碰文件、SQLite、进程 |
| `Integration` | 本地临时文件、SQLite、假 `IMediaProcess`/假播放器、工作台 UI 接缝 | 不碰 runtime 与 testdata；默认运行、零跳过 |
| `EndToEnd` | 驱动 Core.Verification 无窗口流程，需要真实 ffmpeg/libmpv/testdata | 缺资源直接失败带修复提示，不跳过；默认过滤排除，显式用 e2e runsettings 运行；命令行 `--filter` 与默认过滤按 AND 组合，不能靠它选出该层 |
| UI 真实窗口 | 应用 `--selftest*` 与 `--phase1-validate`，由外部 helper 驱动 | 不进 `tests/ClipVault.Tests`（工程只引用 `ClipVault.Core`）；`gate --full` 只跑三个冒烟 |

判断边界：

- 能换假 adapter/替身测的归 Integration；需要真实进程或测试片才归 EndToEnd。
- 进程内 WinUI 3 控件测试只在需要大量控件组合并替换 libmpv/选择器时考虑；当前 UI 层留在应用自测。
- 隔离失败改独立 GUID 目录或显式清理，不引入全局串行开关。
- 改分层同步本表与 `AGENTS.md` 命令。
