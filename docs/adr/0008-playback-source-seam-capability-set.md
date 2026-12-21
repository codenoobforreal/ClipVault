# 播放源 seam 扩展为能力集，MpvPlayer 降为 libmpv adapter

`IPlaybackSourcePlayer` 此前只有 7 个成员（路径/位置/暂停状态 + 加载/seek/暂停），只覆盖 `PlaybackSourceMachine` 的状态机需求。壳层 `MainWindow._player` 却直接以 `MpvPlayer?` 具体类型持有，播放器初始化、设置即时生效（缩放/硬解）、音量/静音实时写入、关键帧 seek、视频观测与自测诊断探针全部绕过接口直达 libmpv 封装，seam 没有穿透到壳层，壳层无法在不依赖 libmpv 的情况下编译与替换。

## 决定

1. `IPlaybackSourcePlayer` 扩为覆盖壳层实际使用的全部能力集，并继承 `IDisposable`：播放控制（`CurrentPath`/`Position`/`IsPaused`/`EofReached`/`LoadFile`/`SeekExact`/`SetPaused`）、实时写入口（`SetVolume`/`SetMute`）、即时生效参数（`SeekKeyframe`/`SetPreviewScaling`/`SetHardwareDecode`）、观测（`IsInitialized`/`Duration`/`VideoWidth`/`VideoHeight`/`VideoCodec`/`HwdecCurrent`/`ApiVersionText`/`GetRecentLogs`）、诊断探针（`GetPropertyString`，自测取证用）。
2. **音量/静音实时写入口按 ADR-0001 第 3 条在接口中显式保留**：`SetVolume`/`SetMute` 由播放器实时写入，防抖落盘留在界面调度层（`PersistVolumeSoon`），设置提交路径（`SettingsModule.Commit` 保留最新音量字段）与状态机均不绕过该写入口。
3. `MpvPlayer` 定位为 `IPlaybackSourcePlayer` 的生产 adapter：wid 原生子窗口嵌入、属性观测事件循环、日志尾部等 libmpv 细节留在 adapter 内部，不进入接口；10 个事件是 adapter 细节，仅在创建时由 `WirePlayerEvents` 订阅，不进接口。
4. `MainWindow._player` 改持 `IPlaybackSourcePlayer?`，经类型化 setter `SetPlayer(IPlaybackSourcePlayer)` 注入（赋值源为接口类型参数，满足分析器对具体类型的推断要求，无需任何警告豁免）；`OnClosed` 经 `IDisposable` 销毁。
5. `FakeSourcePlayer` 补全接口实现并记录音量/静音/参数调用，供状态机测试断言。

## 后果

- 壳层与状态机只依赖接口，播放器实现可替换；libmpv 细节（初始化、事件、属性观测）封在 adapter 内，接口不泄漏。
- 音量/静音实时写入口在接口上显式存在，ADR-0001 第 3 条的约束由接口签名固定，任何新 adapter 都必须提供。
- 自测诊断探针（`GetPropertyString`）经接口访问，自测不再依赖具体类型。
- 接口从 7 成员扩到 20 成员：这是刻意的——能力集即壳层真实使用面，`PlaybackSourceMachine` 仍只使用其中的状态机子集。
- 行为不变：快速套件 310/310 通过，`gate --fast` 全绿。

Considered Options:
- 只扩状态机所需成员、壳层继续用 `MpvPlayer?`：seam 未穿透，壳层仍与 libmpv 封装耦合，本批次目标未达成，放弃。
- 把 10 个事件也收进接口：每个实现（含测试替身）被迫携带全部事件，事件是 adapter 细节且仅在创建时订阅，放弃。
- 用 `#pragma warning disable CA1859` 豁免字段类型：项目规则禁止警告豁免（`check-repeated-mistakes` 规则 9/11），改走类型化 setter 注入，放弃豁免。
