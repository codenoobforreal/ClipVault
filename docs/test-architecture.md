# 测试架构与分层

> 记录时间：2026-12-18。基线为重构前 `main` @ `212501e`（MSTest 4.5.2，全部 102 个用例混在一个工程套件里）。

## 1. 分层（MSTest 4.5.2 单框架）

| 层 | TestCategory | 位置 | 数量 | 依赖 | 默认运行 |
|---|---|---|---|---|---|
| Unit | `Unit` | `tests/ClipVault.Tests/Unit/` | 55 | 无文件/数据库/外部进程；纯逻辑与内存状态 | 是 |
| Integration | `Integration` | `tests/ClipVault.Tests/Integration/` | 42 | 本地临时文件、SQLite、假 `IMediaProcess` adapter、假播放器/宿主；不碰 runtime 与 testdata | 是 |
| 真实媒体集成 | `EndToEnd` | `tests/ClipVault.Tests/EndToEnd/` | 5 | runtime/ffmpeg、runtime/libmpv、testdata/clip_4k_h264.mp4；驱动 Core.Verification 无窗口流程，缺资源直接失败并提示修复命令，不跳过 | 否（显式 settings） |
| UI 真实窗口 | 无（应用自测） | `src/ClipVault.Win/SelfTest/`、`Validation/` | 9 个 `--selftest*` 场景 + 1 个 `--phase1-validate` 探针 | 真实 WinUI 3 窗口、libmpv 子 HWND、桌面会话 | `gate --full` 只跑 `default` / `eof` / `proxy-failure` 三个冒烟 |

说明：

- 测试工程只引用 `ClipVault.Core`，不引用 `ClipVault.Win`；不把 UI 测试放回 `ClipVault.Tests`。
- UI 层的真实窗口自测留在应用 exe 内，由外部 `control_clipvault.cs` 驱动；`winui-ui-testing`（`winapp ui`）在本环境未安装，不引入额外依赖。若未来要做进程内 WinUI 3 控件测试，MSTest 4.5 + MTP 2.5 官方支持 WinUI 3 测试主机，可直接承接。
- 快速套件（Unit + Integration）零跳过、零外部依赖：测试工程通过 `ClipVault.Tests.runsettings` 默认过滤 `TestCategory!=EndToEnd`。

## 2. 命令

| 目的 | 命令 |
|---|---|
| 默认快速套件（Unit + Integration，97 用例） | `dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug` |
| 仅真实媒体集成（EndToEnd，5 用例） | `dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug --settings tests/ClipVault.Tests/ClipVault.Tests.e2e.runsettings` |
| 快速门禁（含快速套件与 TRX 零跳过校验） | `dotnet run scripts/gate.cs -- --fast` |
| 全量门禁（裁剪分析、快速套件、EndToEnd、真实窗口冒烟、审计、锁文件、性能阈值） | `dotnet run scripts/gate.cs -- --full` |

`RunSettingsFilePath` 已写进 `ClipVault.Tests.csproj`，所以无 `--settings` 的 `dotnet test` 默认只跑快速套件；EndToEnd 必须用 `ClipVault.Tests.e2e.runsettings` 显式开启。命令行 `--filter` 会与默认过滤按 AND 组合，不能用来选出 EndToEnd。

## 3. 基线 vs 重构后（2026-12-18，本机实测）

| 指标 | 基线（main @ 212501e） | 重构后 |
|---|---|---|
| 用例总数 | 102（0 跳过） | 102（快速 97 + EndToEnd 5，0 跳过） |
| `dotnet test` 全量 | 持续时间 5 s；墙钟 6.7 s | — |
| `dotnet test` 默认快速套件 | 无（默认即全量） | 持续时间 0.37–0.48 s；墙钟约 1.8–2.0 s（相对基线墙钟约 -73%） |
| `gate --full` 原测试步骤 | 10.5 s（历史日志 `.artifacts/gate-full-phase2.log`） | 拆为快速步骤 1.8 s（相对基线 -83%）+ EndToEnd 步骤 5.7 s（均含 TRX 校验） |
| `gate --full` 总墙钟 | 132.9 s（历史日志） | 69.5 s（本次 full 实测） |
| 真实工具夹具并行度 | 固定 4 路（`ImportBenchmarkVerification`，fixture 约 1.96 s） | `min(realCount, max(4, ProcessorCount))`，fixture 耗时下降，EndToEnd 由 5 s+ 降至约 4 s |

门禁阈值（`scripts/gate.cs`，基于 TRX Counters 强制零跳过与耗时上限）：

- `MaxFastTestStepSeconds = 5.0`：相对基线测试步骤 10.5 s 降幅 ≥ 50%。
- `MaxEndToEndTestSeconds = 12.0`：防止真实媒体验证退化。
- 两个步骤都要求 `passed == total` 且失败/错误/未执行/不确定/超时/中止均为 0。

## 4. 隔离与并行（对应决策 7）

- MSTest `[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]`：按方法级并行，工作线程数使用 MSTest 默认（按可用核心数）；全部用例共享同一进程级临时根的不同子目录，无共享端口。
- 每次测试进程启动生成唯一 GUID 临时根 `%TEMP%/clipvault-tests-<guid>` 并设置 `CLIPVAULT_ROOT`，不复用跨运行目录；进程退出 `[AssemblyCleanup]` 清 SQLite 连接池并递归删除。若外部显式提供 `CLIPVAULT_ROOT`，只使用不删除该目录（诊断/复现用）。
- 单用例目录由 `TestPaths.NewDirectory` 生成带 GUID 的子目录；代理/缩略图测试使用带 GUID 的指纹并清理缓存文件，避免并行争用。
- EndToEnd 会话级夹具：`RealMediaEnvironment` 以 `Lazy<T>` 在会话内解析一次测试片路径与工具集，5 个用例复用，不重复创建；`ImportBenchmarkVerification` 的真实小视频夹具按 CPU 核数受控并行。生成夹具和目录均在测试根/数据目录内隔离。
- 若未来出现目录/文件争用，先按该步骤 TRX 中的失败用例定位；隔离失败的测试应改为独立 GUID 目录或 `TestPaths.TryDeleteDirectory` 清理，不引入全局串行开关。

## 5. 覆盖对照（旧 → 新，102 个用例全部保留）

| 旧文件（`tests/ClipVault.Tests/`） | 新位置 | 说明 |
|---|---|---|
| `AppConfigTests.cs` (5) | `Integration/Config/AppConfigTests.cs` | 文件 I/O，归 Integration |
| `FingerprintTests.cs` (4) | `Integration/Library/FingerprintTests.cs` | 文件采样 |
| `LibraryStoreParseTests.cs` (4) | `Unit/Library/LibraryStoreParseTests.cs` | 纯解析 |
| `EntryQueryTests.cs` (15) | `Unit/Library/EntryQueryTests.cs` | 纯逻辑 |
| `EditPlanTests.cs` (6) | `Unit/Editing/EditPlanTests.cs` | 纯逻辑 |
| `KeyframeSnapTests.cs` (9) | `Unit/Editing/KeyframeSnapTests.cs` | 纯逻辑 |
| `MediaProcessParseTests.cs` (5) | `Unit/Media/MediaProcessParseTests.cs` | 纯解析 |
| `MainViewModelTests.cs` (10) | `Unit/ViewModels/MainViewModelTests.cs` | 纯 ViewModel |
| `PlaceholderEntryTests.cs` | `Integration/Library/PlaceholderEntryTests.cs` + `Integration/Library/LibraryWorkspaceTests.cs` + `Unit/Library/PlaceholderTitleTests.cs` | 原 `TitleQuality*` 6 个参数化用例拆到 Unit；2 个工作台接缝用例拆到独立类 |
| `LibraryStoreCoreTests.cs` (4) | `Integration/Library/LibraryStoreCoreTests.cs` | 原方法保留 |
| `LibraryStoreMigrationTests.cs` (1) | `Integration/Library/LibraryStoreMigrationTests.cs` | 原方法保留 |
| `BackupServiceTests.cs` (3) | `Integration/Backup/BackupServiceTests.cs` | 原方法保留 |
| `PlaybackSourceMachineTests.cs` (7) | `Integration/Playback/PlaybackSourceMachineTests.cs` | 复用共享 Fake；补 `using ClipVault.Playback` |
| `MediaModuleTests.cs` (8) | `Integration/Media/` 7 个类 + `Integration/Playback/PlaybackSourceMachineProxyTests.cs` | 按被测模块拆分：`MediaAtomicFileTests`、`MediaProbeTests`(2)、`KeyframeServiceTests`、`ProxyServiceTests`、`ThumbnailServiceTests`、`EditServiceTests`、`PlaybackSourceMachineProxyTests`；共享 `InlineProgress`/Fake 播放器与宿主移到 `Support/FakePlaybackDoubles.cs` |
| `WindowlessVerificationTests.cs` (5) | `EndToEnd/RealMediaVerificationTests.cs` | 原方法名保留；缺少 runtime/testdata 时从 Inconclusive 改为带修复提示的失败，默认套件不运行 |
| `TestEnvironment.cs` | `Support/TestEnvironment.cs` + `Support/TestPaths.cs` + `Support/RealMediaEnvironment.cs` + `Support/SelfTestReportAssert.cs` | 进程级临时根；公共测试路径/库构造；会话级真实资源夹具；报告断言统一汇总 |

## 6. 约束

- 测试工程与主工程同严格档：`TreatWarningsAsErrors=true`、`AnalysisMode=Recommended`、同 TFM（规则 12）；`MSTest` 保持 4.5.2，锁文件入库（门禁“锁文件”步骤校验）。
- 测试项目不引用 `ClipVault.Win`；真实窗口验证只走应用 `--selftest*` 与 gate 冒烟。
- 防复发检查 `scripts/check-repeated-mistakes.cs`（pre-commit 自动跑）规则 33–35 强制本架构：`tests/` 下 XML 配置良构、活跃文档只引用存在的测试类与路径、测试工程保持 MSTest 单框架且每个 `[TestClass]` 带 `TestCategory`（程序集初始化类 `TestEnvironment` 豁免）。
- 调整分层时同步更新本文件、`AGENTS.md` 命令与 `.agents/skills/verify-clipvault/SKILL.md` 的测试层说明。
