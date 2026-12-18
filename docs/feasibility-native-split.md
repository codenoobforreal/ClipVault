# 可行性报告与选型记录：平台拆分与 Windows UI 选型

> 记录时间：2026-12-18（当日多轮增补，已整合重排为当前结构）
> 状态导读：**已定案并开工**——语言维持 C#、mac 原生化推迟、FFmpeg 裁剪推迟、**Windows UI 选定 WinUI 3（1.0 前完成窗口壳迁移，详见 §11）**。Spike A–E 全部已执行，结果见 §7.4；**Phase 0（抽 `ClipVault.Core`）已完成，Phase 1 待启动**。

---

## 0. 决策与状态总览

| 事项 | 状态 | 详见 |
|---|---|---|
| 语言能力边界（C# vs C/C++） | **已定案：维持 C#** | §3 |
| macOS 原生化 | **已定案：推迟至 Windows 1.0 之后** | §9 |
| FFmpeg/libmpv 构建裁剪 | **已定案：推迟至功能基本成型** | §9 |
| Windows UI 选型 | **已定案：WinUI 3**（无交付压力、不留任 Avalonia；1.0 前完成窗口壳迁移，Avalonia 仅作迁移期参照，Phase 2 删除） | §4.5、§11、§7.4 |
| 双原生拆分总体可行性 | 可行；WinUI 3 迁移方案见 §11，mac 路线存档于 §5、§6 | §5、§6、§11 |
| 迁移进度 | **Phase 0 已完成**（`src/ClipVault.Core` 已抽出，`gate --full` 全绿）；**Phase 1 进行中**（`src/ClipVault.Win` 骨架已建，§11.3 六项小验证完成） | §11.2、§11.3 |

---

## 1. 背景与目标

原定位是 Avalonia 跨 Windows/macOS 双平台的本地视频媒体库 + 无损剪辑工具。讨论起点是：

- 去掉 Avalonia，两个平台各自采用性能更好的原生方案；
- 语言不限定为 C#；
- 仍在一个仓库内，分成 win 小项目与 mac 小项目。

讨论过程中的演进：mac 原生化推迟 → 追问 C# 性能/体积边界 → Windows UI 选型深入调研（官方方向对齐优先）→ 待 spike 验证后定案。

---

## 2. 现状盘点（实测数据）

### 2.1 代码构成（src/ClipVault，net11.0 + Avalonia 12.2.2）

| 层 | 模块 | 行数 | Avalonia 依赖 |
|---|---|---|---|
| 核心层 | Library（库/搜索/追踪） | 2138 | **无** |
| 核心层 | Verification（无窗口自测流程） | 1915 | **无** |
| 核心层 | Playback（MpvNative/MpvPlayer/播放源状态机） | 1023 | **无** |
| 核心层 | Media（FFprobe/代理/关键帧） | 994 | **无** |
| 核心层 | Editing（裁剪/合并引擎） | 756 | **无** |
| 核心层 | Backup（.mblib 导出导入） | 487 | **无** |
| 核心层 | Config | 74 | **无** |
| UI 层 | ViewModels | 1613 | **无**（纯 POCO，可直接复用） |
| UI 层 | Views（axaml + code-behind + SelfTest 分部类） | ~1827 | 全部依赖 |
| UI 层 | Controls（MpvNativeHost、TimelineControl） | 400 | 全部依赖 |
| UI 层 | App/Program/Theme | 少量 | 依赖 |

**关键发现：**

1. **Avalonia 耦合面只有 14 个文件**。核心层 + ViewModels 约 9000 行 C# 与 UI 框架零耦合——这是"换壳成本可控"和"迁移路径始终保留"的根基。
2. `Verification/FakeLibraryWorkspaceUi.cs` 已实现 `ILibraryWorkspaceUi` 抽象——无窗口测试体系（M1–M3、媒体进程、批量压测）是平台无关资产，任何 UI 迁移都继续可用。
3. `MpvNativeHost` 是唯一的原生子窗口嵌入点（`NativeControlHost` + `wid`），Windows 侧就是创建 STATIC 子 HWND——这条路径在任何 Windows UI 框架里都有对应物。
4. macOS 侧 M0–M5 均未构建（仅 Windows 完成），拆分没有 mac 沉没成本。

### 2.2 会报废的资产（若换 UI 框架）

> 状态：2026-12-18 Phase 2 已落地（见 §11.2）——Avalonia 工程与 `HeadlessTests` 已删除，窗口壳自测已在 WinUI 壳重建。

- `tests/ClipVault.HeadlessTests`：内存加载真实 XAML，绑定/播控派生状态/快捷键测试。换 UI 框架即报废，需在新框架上重建等效测试。
- `Views/MainWindow.SelfTest.*`（5 个分部文件）：窗口壳端到端自测，绑定在 Avalonia 事件与控件上。
- `Theme/Tokens.axaml`、三个对话框 + LibraryView 的 XAML：需翻译成目标框架的 XAML/代码。

### 2.3 基础设施影响（若换 UI 框架）

> 状态：2026-12-18 Phase 2 已落地（见 §11.2）——`gate.cs`/`pack.cs`/`pack-zip.cs`/`control_clipvault.cs` 与各路径辅助脚本已切到 WinUI 产物；mac 侧条目仍待 Phase 3。

| 资产 | 影响 |
|---|---|
| `scripts/gate.cs` | 单项目假设，需拆出 per-platform 档位（gate-win / gate-mac） |
| `scripts/pack.cs` / `pack-zip.cs` | 需按平台改造（mac 侧 .app 目录形态与签名另议） |
| `scripts/worktree-add.cs` / `link-assets.cs` | 链接 `runtime/libmpv/win-x64`，mac 需补 dylib 链接逻辑 |
| `.githooks/*`、`check-repeated-mistakes.cs` | 不受影响 |
| `docs/` 里程碑报告与 `AGENTS.md` | 需随拆分更新定位描述 |

---

## 3. 性能与包体积：语言能力边界（已定案：维持 C#）

### 3.1 性能热点归属：C# 不是瓶颈

| 热点 | 执行者 |
|---|---|
| 4K 硬解播放 | libmpv（C） |
| 代理转码/关键帧/缩略图 | FFmpeg CLI（C 子进程） |
| SQLite/FTS5 | C 库绑定 |
| 指纹 xxHash | System.IO.Hashing（内置 SIMD intrinsic） |
| FFprobe JSON 解析 | System.Text.Json source-gen |

托管层只承担编排与 UI。C# 相对 C/C++ 的真实差距在：启动时间（100–300ms 量级，R2R 已缓解，NativeAOT 可进一步）、常驻内存（几十 MB 基线）、GC（UI 场景靠对象池规避）。**只有未来出现托管代码内的纯计算热点时才需要碰 C/C++，且届时优先用 C# 硬件 intrinsic / NativeAOT DLL / 小型 C++ P/Invoke，而不是整体重写。**

### 3.2 包体积实测构成（dist/ClipVault，v0.1.3）

| 组成 | 体积 | 占比 |
|---|---|---|
| FFmpeg（full_build-shared） | 152MB（avcodec-61.dll 单文件 86MB） | ~52% |
| libmpv（win-x64） | 99MB | ~34% |
| **应用本体**（self-contained trimmed R2R single-file 压缩） | **26MB** | ~9% |
| 其余（Skia/HarfBuzz/e_sqlite3 等伴生 DLL） | ~18MB | ~6% |

结论：**包体积优化的真战场是 FFmpeg 构建裁剪**（full_build-shared 换成只含本应用实际解封装/解码器 + libx264 的定制 minimal 构建，预估可到 30–50MB），libmpv 同理可精简。换语言能把应用本体 26MB 压到约 5MB，但只占包体 8%，收益次序靠后。

### 3.3 换 UI 框架能买到什么（含硬约束）

换原生 UI 真正能改善的是：**启动时间、常驻内存、超大列表滚动流畅度、窗口/弹窗管理细节**。这些收益是真实的，但不应期待"换框架让播放和转码变快"——那些本来就是最优路径。

硬约束：此前技术选型（`docs/project-summary.md` §3.1）已淘汰 Web 前端（WebView 依赖破坏绿色版）与 CPU 软渲染路线（4K 硬解不现实），这些结论在任何新方案下依然成立——**仍必须走 libmpv `wid` 原生子窗口嵌入**。

### 3.4 WPF 性能与官方支持

- 对本应用足够强（DataGrid 虚拟化、OnRender 自绘、HwndHost 嵌 mpv），渲染层与 Avalonia/Skia 同级；
- **弱点：不支持 PublishTrimmed/NativeAOT**（BAML/反射依赖），pack.cs 现有的裁剪链会被破坏，应用本体将从 26MB 回到 60–90MB 量级；
- 官方支持：2024-12 起开源（MIT，dotnet/wpf），随 .NET 发布并跟随 .NET 生命周期；定位为**维护模式**（与 WinForms 同待遇）——持续获得运行时/JIT 性能改进，但新功能投入极少；不会死，也不会有大力度演进。

### 3.5 小结

1. 性能层面维持 C#，换语言收益不可观测；
2. 1.0 前值得做的体积优化是 FFmpeg/libmpv 构建裁剪（预期砍掉 150MB+ 量级），而非换语言——该事项已推迟至功能基本成型（§9）；
3. 语言选型定案：**维持 C#**。

---

## 4. Windows UI 选型（已定案：WinUI 3）

### 4.1 候选方案对比与淘汰项

| 方案 | 结论 | 理由 |
|---|---|---|
| Avalonia 12（留任） | **不选**（定案不留任） | 现役、零迁移成本；裁剪链已达成 26MB；libmpv 嵌入 M0 已验证；但第三方框架，不在微软官方叙事里 |
| WPF（C#） | 不选 | HwndHost 嵌 mpv 经典路径（与现 MpvNativeHost 同构）；DataGrid 最成熟；ViewModels 1613 行原样复用；**不支持 IL 裁剪/AOT**，体积退步；官方维护模式 |
| WinUI 3（C#） | **选定** | **唯一与微软官方方向对齐**；Spike A–D 已验证可行（§7.4）；代价为 slim 引用 + AOT 打包链与弹层独立顶层 Window（§11） |
| WinForms | 不选 | 自绘时间轴用 GDI+ 能力弱、DPI 处理差 |
| C++/Win32 或 Qt | 不选 | 成本远超收益；Qt 非原生观感；C++ 开发效率低 |
| Rust（egui/Slint）等 | 不选 | 选型历史已评估淘汰；libmpv 集成无成熟公开方案 |

Windows 语言维持 C#：核心层与 ViewModels 共约 9000 行零成本平移，是确定性最高的部分。

### 4.2 微软官方方向（2026-12 实查）

- 官方文档明文：**新桌面应用首选 WinUI 3 + Windows App SDK**；WPF/WinForms 定位为"现有应用继续用，不必重写，可渐进接入 App SDK"；UWP/WinUI 2 未正式弃用但只提供迁移路径。
- Windows App SDK 发布节奏极快：2026 年内从 2.0.1 稳定版连发到 2.7.2（12 月 8 日），约每 2 个月一个稳定版 + 每月实验版。重点投入方向是 Windows AI（本地 LanguageModel、Video Super Resolution、ONNX/Windows ML）、App Content Index（语义索引）、System Composition Engine、输入。**对桌面 UI 基建本身（表格、控件）的投入明显少于 AI 方向。**
- 新动向：`Microsoft.UI.Reactor`（0.1.0-preview.18）——微软官方出的纯 C# 声明式 UI 壳，渲染到真实 WinUI 3 控件，主打 NativeAOT（预告 50ms 冷启动 vs JIT 250ms）。这是"微软未来桌面开发体验"的方向信号，但 0.1 预览版，**不可作为 1.0 依赖**，值得跟踪。
- 结论：**与官方方向对齐的唯一路径是 WinUI 3**；Avalonia/WPF 都不在官方叙事里。

### 4.3 WinUI 3 与本项目硬需求逐项核对

| 硬需求 | WinUI 3 现状（2026-12） | 评估 |
|---|---|---|
| libmpv `wid` 嵌入 | **Spike A 已验证（PASS）**：STATIC 子 HWND + `wid`，4K H.264/HEVC10 d3d11va 硬解、seek 5ms/0ms；airspace 用独立顶层 Window 兜底验证通过 | **绿** |
| 万条目表格（媒体库主界面） | **Spike B 已验证（PASS）**：一方 TableView 在稳定版 2.7.2 中不存在（仅 experimental 通道）；可行路线①第三方 WinUI.TableView（绑定 613ms、滚动 35.1ms/步、实现 23/10000）；路线②ItemsRepeater 自建（绑定 87ms、滚动 29.4ms/步、实现 39/10000）——两条都通过 10k 压测 | **绿（走三/二方，不赌一方）** |
| 绿色目录分发 | **Spike C 已实测**：unpackaged + self-contained 可行，但体积大：完整元包 JIT 283MB / AOT 145MB；瘦身包（仅 `Microsoft.WindowsAppSDK.WinUI`，已确认含 AppWindow）JIT 218MB / **AOT 82MB（含 19MB pdb，约 63MB）**——对照 Avalonia 应用约 44MB | **黄（体积代价，见 §7.4）** |
| NativeAOT | **Spike D 已验证**：slim+AOT 可构建可运行；最小应用启动 **91–125ms**（JIT 112–156ms），快约 20–40% | **绿（但启动差距不大）** |
| 成熟度 | 发布快是双刃剑：2.6.4–2.7.0 修复了大量渲染/DPI/崩溃类 bug（多显卡渲染损坏、fractional scale、XAML shutdown crash 等），说明活跃 bug 仍不少 | 黄 |

### 4.4 三方案总评分（2026-12 实查口径）

| 判据 | Avalonia 12 | WPF | WinUI 3 |
|---|---|---|---|
| 官方方向对齐 | ✗（第三方） | ✗（维护模式） | **✓ 唯一对齐** |
| libmpv 嵌入确定性 | ✓ M0 已验证 | ✓ 同构路径 | ✓ **Spike A 已验证**（4K H.264/HEVC10 d3d11va、seek 5ms；弹层需独立顶层窗口） |
| 表格控件 | ✓ 成熟 | ✓ 最成熟 | ✓ **Spike B 两条路线（三方 TableView / ItemsRepeater 自建）均过 10k 压测** |
| 绿色分发 | ✓ 现役 | ✓ | ✓ 可行，但 slim+AOT 仍约 **63MB**（Avalonia 应用约 44MB） |
| 裁剪/AOT | ✓ 26MB 已达成 | ✗ | ✓ **Spike D 已验证**（slim+AOT 启动 91–125ms） |
| 迁移成本 | 0 | ~2200 行 | ~2200 行 + spike |

### 4.5 决策结果（2026-12-18）

决策条件：无交付压力；明确不考虑 Avalonia 留任。

- Spike A–D 已全部执行（结果见 §7.4）：**A 绿**（mpv 嵌入 + 4K 硬解 + airspace 兜底）、**B 绿**（表格两条路线均过 10k 压测）、**C 黄**（slim+AOT 应用目录约 63MB，可由打包纪律化解）、**D 绿**（AOT 启动 91–125ms）。
- **定案：选定 WinUI 3，在 1.0 之前完成 Windows 窗口壳迁移**。理由：与微软官方方向对齐（WinUI 3 + Windows App SDK 是官方新桌面应用首选）、mac 已确定走 Swift 原生（Avalonia 跨平台价值归零）、无交付压力下越早迁移沉没成本越低。
- Avalonia 壳在迁移期间保留为行为参照（oracle），Phase 2 删除——不属于"留任"。
- 详细技术方案、迁移顺序与出口标准见 **§11**。

完整 spike 清单见 §7。

---

## 5. macOS 原生路线（已推迟，方案存档）

### 5.1 选项与推论

| 方案 | 结论 | 理由 |
|---|---|---|
| **Swift + AppKit/SwiftUI** | **唯一真原生路线** | NSView 嵌 mpv `wid` 一等公民；VideoToolbox 硬解；系统控件/IME/无障碍全免费；AppKit 适合复杂自绘时间轴与 DataGrid 类需求（SwiftUI 的 NSTableView 包装亦可） |
| C# + .NET macOS | **走不通** | .NET 在 mac 上没有 AppKit 的现代绑定（Xamarin.Mac 停滞，MAUI 只覆盖 Mac Catalyst——iPad 内核套壳，非原生 AppKit）。去掉 Avalonia 后 C# 在 mac 上没有可用原生 UI 框架 |
| 继续 Avalonia（仅 mac 保留） | 与目标矛盾，可作为过渡 | 见 §5.3 折中路线 |

**推论：macOS 原生化 ⇒ 语言换 Swift ⇒ 核心层在 Swift 重写一份**（约 7000 行逻辑等效实现：SQLite schema、FTS5 查询、FFprobe 解析、指纹、无损裁剪/合并规则、.mblib 格式）。这是双原生方案最大的成本项，没有绕开的干净办法。前置条件：**mac 硬件**（构建、XCTest、签名公证绕不开，是当前工作流唯一硬缺口）。

### 5.2 漂移控制：契约测试

以**契约测试**锁定 C# 与 Swift 两份实现的行为一致——同一份 `.mblib` 包、同一个 ffprobe JSON、同一批关键帧/合并决策用例作为 golden 文件，两实现跑同一组用例输出必须一致。DB/.mblib 文件格式本身是天然契约。

### 5.3 可选折中路线（存档）

- **路线 K**：Windows 换原生壳，macOS 暂时继续 Avalonia（同一 Core 两壳）。牺牲 mac 的"去 Avalonia"目标，保留全部双端能力，mac 硬件到位后再评估。
- **路线 M**：维持现状不动。若"性能更好"的实际诉求集中在列表滚动/启动速度，先在 Avalonia 12 上做虚拟化与启动优化验证，确认收益不够再启动拆分。

---

## 6. 拆分架构与迁移路径（已定案，Phase 0 已完成，Phase 1–2 待启动）

### 6.1 目录结构

```
clipvault/
├─ src/
│  ├─ ClipVault.Core/        # C# 核心层（Library/Media/Editing/Backup/Playback/Config/Verification 平移）
│  ├─ ClipVault.Win/         # Windows 壳（已定案：WinUI 3 + slim 引用 + AOT）；复用 Core + ViewModels
│  └─ ClipVault.Mac/         # Swift Package：AppKit/SwiftUI 壳 + Swift 版核心层（NSView 嵌 mpv）
├─ tests/
│  ├─ ClipVault.Tests/       # 保留，指向 Core（无窗口流程 + 契约 golden 用例）
│  └─ ClipVault.MacTests/    # Swift 侧 XCTest，跑同一组 golden 契约用例
├─ contracts/                # .mblib 样例、ffprobe JSON 样例、关键帧/合并决策用例（两实现共享）
├─ scripts/                  # gate/pack 拆分为 per-platform 档位
└─ runtime/                  # win-x64 现状保留；mac 增加 libmpv.dylib（arm64/x86_64 universal）
```

架构分层不变（界面层 → 核心层 → FFmpeg/libmpv/SQLite），变化只在：核心层从"一份跨平台实现"变成"C# 一份（Win 用）+ Swift 一份（Mac 用）"，以契约对齐。

### 6.2 四期迁移路径

**Phase 0：抽核心（已完成，2026-12-18）**
- 新建 `ClipVault.Core.csproj`，把七个核心模块 + ViewModels 平移进去；主工程只留 Avalonia UI 引用它。
- 跑 `dotnet test` + `gate --fast` 确认零行为变化（另跑 `gate --full` 全绿，见 §11.2）。

**Phase 1：Windows WinUI 3 壳**
- 新建 `ClipVault.Win`（WinUI 3），复用 Core + ViewModels；重写 ~1800 行 XAML 等效物与 Win32 子 HWND 版 MpvNativeHost、自绘时间轴。
- 移植 MainWindow.SelfTest 各场景；`gate.cs` 增加 WinUI 档位；pack 改造为 slim+AOT。详见 §11。

**Phase 2：移除 Avalonia**
- 删除 Avalonia 包、旧 Views/Controls、HeadlessTests；AGENTS.md 与文档更新定位。

**Phase 3：macOS 子项目**
- 前置 mac 硬件；建 `contracts/` golden 用例 → Swift 核心层逐模块重写并过契约测试 → AppKit 壳 + NSView/mpv → Swift gate 档位。
- mac 未就绪前可只做"契约用例沉淀 + Swift 侧骨架"，不阻塞其他 Phase。

### 6.3 工作量画像（不含时间估计）

| 期 | 内容 | 规模参考 |
|---|---|---|
| Phase 0 | csproj 拆分 + 平移 | 新建 1 工程，移动 ~15 个目录，零逻辑改动 |
| Phase 1 | Windows 壳 | 重写 ~1800 行 XAML 等效物 + 400 行控件等效物 + SelfTest 场景移植 + 脚本改造 |
| Phase 2 | 清理 | 删除 Avalonia 包与 HeadlessTests，文档更新 |
| Phase 3 | mac | Swift 重写 ~7000 行核心等效实现 + AppKit 壳 + XCTest + 硬件/签名链路（体量约是 Phase 0–2 总和的数倍） |

---

## 7. Spike 验证清单

### 7.1 选型 spike（WinUI 3 侧，A–D）

| # | Spike | 要验证什么 | 判定标准 | 性质 |
|---|---|---|---|---|
| **A** | **mpv 嵌入**（命脉，优先） | WinUI 3 窗口 + STATIC 子 HWND + mpv `wid`：4K H.264/HEVC 硬解、点击 seek、拖拽 scrub；airspace——弹层（确认框/手动录入对话框）改独立 AppWindow 后不被视频盖住 | 等效复现 M0 全部场景；弹层方案可行 | **门槛项** |
| **B** | **表格压测**（三路线并列） | ①一方 experimental TableView ②第三方 WinUI.TableView ③ItemsRepeater 自建，跑万条目虚拟化滚动 + 多条件筛选刷新 + 长时间滚动（ItemsRepeater 有 RecyclePool 泄漏史） | 对照 M5 压测基线，滚动流畅、内存无持续增长 | **门槛项** |
| **C** | **绿色分发实测** | unpackaged + self-contained 打包出绿色目录：Windows App SDK 运行时随包体积、Win10 1809+ 老机器启动正常 | 目录拷贝即用；体积增量可接受（26MB 基线对照） | 成本核算项 |
| **D** | **AOT 实测** | `PublishAot=true` 下 WinUI 3 应用构建、运行、启动时间（社区已跑通，官方支持需自测）；顺带给 Reactor 预告的 50ms 冷启动一个对照数 | 构建通过、无 AOT 崩溃、启动时间显著优于 JIT | 成本核算项 |

**决策逻辑**：A、B 是门槛——任一红 → Avalonia 留任即有实锤，C/D 不必再投入；A、B 全绿 → C/D 决定迁移总代价。四个 spike 相互独立，A/B 可并行，C/D 依赖先建起 WinUI 3 工程骨架。

### 7.2 1.0 前通用验证（E–H，任一 UI 框架都要做）

| # | 验证项 | 说明 |
|---|---|---|
| E | **性能基线实测**（Avalonia 现役） | 启动时间、常驻内存、万条目滚动帧率，给重开条件（>2s / >300MB / 持续掉帧）一个实测对照数 |
| F | 混合 DPI 多屏 + 125%/150% 缩放 | 待真机：`docs/project-summary.md` §9 遗留，当前仅单屏 96DPI 验证 `PerMonitorV2` 生效 |
| G | 真实上千大文件 FFprobe 批量导入实测 | 待真机/真实素材：M5 压测是合成数据 + 20 个真实小片，真实盘符/大文件与跨机迁移未跑过 |
| H | libmpv 版本固定 + LGPL/GPL 许可合规确认 | **已完成（2026-12-18）**：libmpv 固定 zhongfly LGPL 构建（mpv commit `9880c3f7a5`）、FFmpeg 固定 7.1-full_build-shared（GPLv3）；`THIRD-PARTY-NOTICES.md` 与 `licenses/GPL-3.0.txt`、`licenses/LGPL-2.1.txt` 由 `pack.cs` 随绿色目录分发 |

### 7.3 建议执行顺序

**E → A∥B → (C∥D)**。E 先跑，spike 结果才有同一把尺子；spike 可排为独立小里程碑（M6），不阻塞 1.0 主线。

### 7.4 验证结果（2026-12-18 实测）

#### Spike E：Avalonia 基线（已完成）

| 指标 | 实测 | 对照重开条件(gate 阈值) | 结论 |
|---|---|---|---|
| 冷启动 ready（dist 包，n=5 中位数） | **521 ms**（首轮 1510 ms 含冷缓存） | >2000 ms 才触发 | 未触发 |
| 空库工作集 / 私有内存 | **195 MiB / 178 MiB** | >300 MiB 才触发 | 未触发 |
| 满库 10k 滚动后内存（Debug 构建口径） | 322 MiB / 274 MiB（非 dist，仅参考） | — | — |
| 10k 首页绑定 + 分页拉满（49 页） | 1.94 s，平均 39.5 ms/页，最大 51 ms/页 | — | 顺滑 |
| 10k 整库滚动（1202 步） | 平均 **3.8 ms/步**，峰值 30.4 ms/步（≈60fps 预算 16.7ms 内多数步骤达标） | 持续掉帧才触发 | 未触发 |
| 虚拟化 | 滚完整库仅实现 **10 个 ListBoxItem** / 10000 条 | — | 生效 |
| 10k 查询面（M5 压测） | 搜索 20 ms、分页 64 ms、状态刷新 207 ms、导出 141 ms、重建导入 2.35 s | — | 全部富余 |
| **真实发现**：10k 重复入批去重 | 原 **46.2 s**（阈值 20 s，FAIL）→ 修复后 **1.1 s**（见 §11.2 修复记录） | 首次写入同量 10.7 s → 1.8 s | 根因：`file_path` 缺索引 + 去重 OR 查询退化为全表扫描；修复后 10k M5 11/11 PASS |

证据：`.artifacts/verify-clipvault/bench/bench-dist-20261218-112342.json`、`.artifacts/verify-clipvault/spike-e-10k/report.json`、`.artifacts/scrollperf-10k*.json`；滚动场景插桩已归档到 `.artifacts/archive/spike-winui3/`（原 `spike-winui3` 工作树清理）。

#### Spike A：WinUI 3 + mpv 嵌入（已完成，**PASS**）

环境：Windows App SDK 2.7.2，unpackaged + self-contained，.NET 11，mpv client API 2.x。

| 验证项 | 结果 |
|---|---|
| 4K H.264 加载/硬解/播放/seek | `hwdec-current=d3d11va`，3840×2160@30，加载 415 ms，播放推进 1.00 s/1 s，`seek 11s absolute+exact` 5 ms 到位 |
| 4K HEVC Main10 | `d3d11va`，3840×2160@30，加载 343 ms，seek 7s 0 ms 到位 |
| mpv 嵌入方式 | `mpv_create` + `wid=STATIC 子 HWND` + `mpv_initialize` 17 ms，rc 全 0 |
| **airspace 实锤** | 同窗口内 `ContentDialog` 被视频子 HWND **完全盖住**（截图 `spike-airspace-20261218-121031.png`） |
| **兜底方案验证** | 弹层改独立顶层 `Window`（AppWindow 定位到视频中央）→ **完整显示在视频之上**（截图 `spike-airspace-popup-20261218-121032.png`）→ 可行，Avalonia 版同款做法 |
| 定位实现 | `TransformToVisual` 在 WinUI 3 抛 0x8000FFFF，改用 Win32 客户区 + 工具栏 ActualHeight×DPI 算矩形，稳定（1264×713 @ y=48） |
| 坑记录 | WinUI 3 必须在 `Application.Start` 回调里设置 `DispatcherQueueSynchronizationContext`，否则 `await` 续体落线程池，触碰 XAML 抛 0x8001010E |

证据：`spikes/winui3-mpv/`（工作树 `spike-winui3`），报告 `.artifacts/spike-a-h264.json`、`.artifacts/spike-a-hevc10.json`，截图 `spikes/.artifacts/spike-airspace-*.png`。

**Spike A 判定：绿**——mpv 嵌入、硬解、seek 全部达标；airspace 需弹层独立顶层窗口（已验证可行）。

#### Spike B：WinUI 3 表格 10k 压测（已完成，**PASS**）

环境：WinAppSDK 2.7.2；路线② `WinUI.TableView` 1.5.2（MIT，第三方）；路线③ ItemsRepeater + StackLayout 自建列布局。数据 10000 行 × 8 列（同 M5 合成口径）。

| 指标 | 路线① 一方 TableView | 路线② 三方 WinUI.TableView | 路线③ ItemsRepeater 自建 | Avalonia 对照 |
|---|---|---|---|---|
| 可用性 | **稳定版 2.7.2 无此控件**（仅 experimental 通道），不可用于 1.0 | ✓ 可用 | ✓ 一方积木 | ✓ 现役 |
| 首次绑定 | — | 613 ms | **87 ms** | 首页 200 条（异步分页模型） |
| 整库滚动（步长=视口） | — | 545 步，平均 **35.1 ms/步**，峰值 131.8 ms | 533 步，平均 **29.4 ms/步**，峰值 112.4 ms | 1202 步，平均 3.6 ms/步（调度口径，非帧同步） |
| 虚拟化（滚完整库实例化行数） | — | **23** / 10000 | **39** / 10000 | 10 / 10000 |
| 筛选刷新 10k→7.5k / 还原 | — | 82 ms / 94 ms | 56 ms / 57 ms | — |
| 滚动后工作集 | — | 198.6 MiB | 194.5 MiB | 272.9 MiB（Release，含 10k 库与界面临时夹具） |

口径说明：WinUI 侧用 `CompositionTarget.Rendering` 帧同步计时（每步天然含 ≤1 帧 ~16.7ms 等待），Avalonia 侧为 dispatcher 调度计时，两者绝对值不可直接比；结论看「是否滚到底、有无卡死、虚拟化是否生效」——两条 WinUI 路线均滚到底（533/545 步）无卡死，平均 <2 帧/步、峰值 ≤8 帧。路线③绑定快 7 倍、虚化实现 39 行、交互层（选择/表头/键盘/UIA）需自建；路线②现成但绑定 613ms、滚动略慢。**两条都可用**。

证据：`.artifacts/spike-b-repeater.json`、`.artifacts/spike-b-community.json`，代码 `spikes/winui3-table/`。

#### Spike C：WinUI 3 绿色分发体积（已完成）

最小 WinUI 3 应用（空窗口）unpackaged + self-contained 发布实测：

| 发布形态 | 目录体积 | 文件数 | 主要占用 |
|---|---|---|---|
| 完整元包 JIT（`Microsoft.WindowsAppSDK` 2.7.2，R2R） | **283 MB** | 440 | Windows.SDK.NET 53MB、onnxruntime 23MB、DirectML 18MB、CoreLib 18MB… |
| 瘦身包 JIT（仅 `Microsoft.WindowsAppSDK.WinUI` 2.7.2） | **218 MB** | — | 同上但剔掉 AI/ML（约省 65MB） |
| 完整元包 AOT | **145 MB**（含 20MB pdb，约 125MB） | 206 | onnxruntime/DirectML 仍在 |
| 瘦身包 AOT | **82 MB**（含 19MB pdb，约 **63MB**） | 150 | Microsoft.ui.xaml 15MB、Controls 7.2MB、exe 4.5MB… |
| 对照：Avalonia 应用目录（ClipVault） | 26MB exe + ~18MB 伴生 ≈ **44 MB** | — | 已裁剪 |

- 瘦身包编译期已验证 `AppWindow`（Resize/Move）可用，Windowing API 不缺失。
- 结论：绿色分发**可行**；即使最优形态（slim+AOT ≈63MB）仍比 Avalonia 应用大 ~20MB，最差形态（完整 JIT 283MB）大 ~240MB。选型必须走 slim 引用 + AOT，体积才可控。

证据：`spikes/winui3-minimal/out-{jit,aot}`、`spikes/winui3-minimal-slim/out-{slim,slim-aot}`（工作树 `spike-winui3`）。

#### Spike D：WinUI 3 NativeAOT（已完成，**PASS**）

| 形态 | 启动到根元素 Loaded（3 次） |
|---|---|
| 完整元包 JIT（R2R） | 112.1 / 119.8 / 120.9 ms |
| 完整元包 AOT | 87.5 / 91.0 / 95.4 ms |
| 瘦身包 JIT | 156.0 ms |
| 瘦身包 AOT | 124.6 / 91.2 / 94.2 ms |

- AOT 构建可通过（仅有 JSON 反射警告，改用 source-gen/手写即可）；slim+AOT 运行正常。
- 相对 JIT 启动快约 20–25%（~120ms → ~90ms），绝对收益有限但确定；最大收益是体积（82MB vs 218MB）。
- 备注：`System.Text.Json` 反射序列化在 AOT 下默认禁用，项目核心层若有反射 JSON 需改 source-gen（README 已提及 core 已用 source-gen 方向，迁移时核对）。

证据：`.artifacts/spike-c-jit-*.json`、`.artifacts/spike-d-aot-*.json`、`.artifacts/spike-d-slim-aot-*.json`。

#### Spike E 补充：Avalonia Release 口径复测

Release 构建 `--selftest-scrollperf`（10k）7/7 PASS：滚动平均 3.6 ms/步、峰值 26.4 ms/步、实现 10 容器；滚动后工作集 272.9 MiB、私有 222.3 MiB（仍低于 §12 重开条件 300MiB；Debug 口径 322MiB 不再引用）。证据：`.artifacts/scrollperf-10k-release.json`（工作树内）。

**Spike 总判定**：A 绿、B 绿、C 黄（体积代价需 slim+AOT 化解）、D 绿。迁移 WinUI 3 技术上成立，前提：接受 slim+AOT 打包链（约 63MB 应用目录）与弹层统一独立顶层 Window 的约束。**决策者已定案不留任 Avalonia（见 §4.5、§11）。**

---

## 8. 风险清单

| # | 风险 | 等级 | 缓解 |
|---|---|---|---|
| 1 | 无 mac 硬件，mac 子项目无法构建/验证 | 高 | Phase 3 前置硬件；之前仅沉淀契约用例与骨架 |
| 2 | C#/Swift 双核心行为漂移（合并规则、指纹、schema 细节） | 高 | golden 契约测试 + .mblib schema 版本化；DB/.mblib 文件格式本身是天然契约 |
| 3 | 新框架自绘时间轴与 mpv 嵌入的 DPI/多屏问题 | 中 | M0 已验证 wid 路径（Avalonia）；迁移前先过 Spike A |
| 4 | SelfTest/Headless 测试体系报废导致回归网变薄 | 中 | Verification 无窗口流程（1915 行）原样保留；窗口壳测试按新框架重建 |
| 5 | gate/pack 脚本改造期间门禁真空 | 中 | 每期结束跑 `--full` 再进入下一期；脚本与工程同步提交 |
| 6 | libmpv mac 构建（dylib、universal、LGPL 合规） | 中 | fetch-runtime 脚本扩展；沿用现有 LGPL 构建策略；与 §7.2-H 合并处理 |
| 7 | 双语言仓库的技能/工具链割裂（Xcode + dotnet） | 低 | scripts 仍是 file-based C#；mac 侧用 SwiftPM，工作树脚本补链接 |
| 8 | WinUI 3 airspace（mpv 子 HWND 盖住弹层） | 低 | 已定案：弹层全部走独立顶层 Window（Spike A 已验证可行） |
| 9 | 一方 TableView 长期停留 experimental，WinUI.TableView 第三方维护风险 | 低 | Spike B 的路线③（ItemsRepeater 自建）不依赖两者 |

---

## 9. 决策记录（2026-12-18）

1. **mac 原生化推迟**：Windows 1.0 之后再说。Phase 3 前置条件不变（mac 硬件）。
2. **FFmpeg/libmpv 构建裁剪推迟**：等功能基本成型再做（未来还会增加 FFmpeg 相关功能，编解码器清单可能变化，过早裁剪会反复返工）。
3. **语言定案：维持 C#**（论证见 §3）。
4. **Windows UI 选型定案：WinUI 3**（2026-12-18，条件：无交付压力、不考虑 Avalonia 留任）。Spike A–D 已全部执行并支撑该决定（§7.4）；技术方案与迁移路径见 §11。Avalonia 壳在迁移期仅作行为参照，Phase 2 删除。

---

## 10. 结论

1. **拆分本身可行性高**：核心层与 ViewModels 已零耦合 Avalonia，Windows 侧是"换壳"，风险集中、路径清晰；方案存档于 §5–§6，随时可按冻结状态重启。
2. **语言维持 C#**：性能热点已全是原生进程/原生库，换语言收益不可观测；包体积真战场是 FFmpeg/libmpv 构建裁剪（已推迟至功能基本成型）。
3. **Windows UI 定案：WinUI 3，1.0 之前完成窗口壳迁移**——Spike A–D 全部通过或可化解（A 绿：mpv 嵌入与 airspace 兜底；B 绿：表格两条路线均过 10k；C 黄：slim+AOT 约 63MB 由打包纪律化解；D 绿：AOT 启动 91–125ms）。Avalonia 壳仅作迁移期参照，Phase 2 删除。详细方案见 §11。
4. **macOS 原生只有 Swift + AppKit 一个真实选项**，代价是核心层双实现 + 契约测试 + mac 硬件前置；已推迟至 Windows 1.0 之后。
5. 当前状态：Phase 0–2 已完成（见 §11.2）；Windows 1.0 收尾只剩需真机/人工验证的 F（混合 DPI 多屏）与 G（真实上千大文件批导/跨机迁移）；Phase 3（mac 原生化）待 mac 硬件后启动。

---

## 11. WinUI 3 迁移方案（已定案，2026-12-18）

> 状态：**方案已定案；Phase 0、Phase 1、Phase 2 均已完成（2026-12-18）；Windows 壳已是 WinUI 3，Avalonia 壳与 HeadlessTests 已删除**。

### 11.1 技术决策（锁死）

| 项 | 决定 | 依据 |
|---|---|---|
| 框架/版本 | WinUI 3，Windows App SDK 2.7.x 稳定线，跟随稳定版升级 | Spike A/B/C/D 均在 2.7.2 验证 |
| 包引用 | **只引 `Microsoft.WindowsAppSDK.WinUI`（slim）**，不引完整元包（`Microsoft.WindowsAppSDK` 会带入 onnxruntime/DirectML 等 AI 组件，实测多 ~65MB）；已编译验证 slim 含 `AppWindow` 等 Windowing API | Spike C：完整包 JIT 283MB vs slim JIT 218MB |
| 发布形态 | unpackaged + `WindowsAppSDKSelfContained` + `PublishAot=true`；dist 剔除 pdb | slim+AOT 82MB（≈63MB 无 pdb），启动 91–125ms |
| 语言/架构 | C# .NET 11；核心层(~7400 行)与 ViewModels(1613 行)零改动复用，只重写视图层 | §2 实测零耦合 |
| mpv 嵌入 | 沿用 `MpvNative/MpvPlayer/PlaybackSourceMachine`；新 `MpvNativeHost`：`CreateWindowExW`("STATIC") 子 HWND（`hInstance=GetModuleHandleW(null)`）+ `wid`；定位用 Win32 客户区 + 工具栏 `ActualHeight`×DPI，**不用 `TransformToVisual(null)`**（WinUI 3 抛 0x8000FFFF） | Spike A：4K H.264/HEVC10 d3d11a 硬解，加载 415/343ms，seek 5ms/0ms |
| `Program.cs` 模板 | `Application.Start` 回调内必须设置 `DispatcherQueueSynchronizationContext` | 否则 `await` 续体落线程池，触碰 XAML 抛 0x8001010E |
| 弹层 | **所有对话框/模态窗口一律独立顶层 `Window`**（AppWindow 定位）；不用覆在视频上的同窗口 `ContentDialog` | Spike A 实锤：视频子 HWND 盖住 ContentDialog；独立顶层 Window 截图验证可见 |
| 媒体库列表 | **ItemsRepeater + StackLayout + 自建行/表头**；沿用 200 条分页 + 「加载更多」；不做 inline 编辑（现交互为列表选中 + 侧栏编辑） | Spike B：绑定 87ms、滚动 29.4ms/步、实现 39/10000；不引第三方依赖、不赌一方 experimental TableView |
| 时间轴自绘 | Phase 1 首项验证 Win2D `CanvasControl`，不可行则 XAML Canvas + Shapes；缩略图缓存复用现有 FFmpeg 抽帧逻辑 | Avalonia `TimelineControl` 400 行的等效重写 |
| 测试 | Verification 无窗口流程（1915 行）原样保留；`ClipVault.HeadlessTests`（Avalonia XAML 内存加载）删除，纯 ViewModel 单测迁入 `ClipVault.Tests`；窗口壳自测改写成 WinUI 进程内驱动 | 换框架必然报废的只有窗口壳测试 |
| 门禁/打包 | `gate.cs` 增加 WinUI 档位；`pack.cs` 改为 slim+AOT 发布并校验；`--full` 全绿才进入下一阶段 | 沿用现有门禁纪律 |

### 11.2 迁移顺序与出口标准

**Phase 0：抽 `ClipVault.Core`（已完成，2026-12-18）**
- 新建 `ClipVault.Core.csproj`，核心 7 模块 + ViewModels + `AppPaths/AppServices/DiagLog` 平移；Avalonia 壳只留视图层并引用 Core。
- 出口：`dotnet test` + `gate --fast` 零行为变化。
- 完成证据（工作树 `winui3-phase0-core`）：`ClipVault.Tests` 101 通过 / 0 跳过（原默认跳过的 `BulkImportAndBackupPasses` 已改为常驻回归，千条压测 11/11 PASS 约 3s），`HeadlessTests` 8 通过；`gate --fast` PASS；`gate --full` 15/15 PASS（含裁剪分析、3 个端到端冒烟、依赖审计、性能阈值）；`pack.cs` 绿色目录 294.7 MB 校验通过（锁文件按工程拆分，裁剪分析改用 `RestoreRecursive=false` 独立锁副本后 `--no-restore` 构建）。
- 遗留：10k 重复入库去重 46.2s 属纯 DB 侧 bug，未在 Phase 0 一并修（已于 2026-12-18 修复，见 §11.2 重复入库去重性能修复）。

**Phase 1：WinUI 3 壳逐块对齐（已启动；Avalonia 版留在旁边作行为参照 oracle）**
- 顺序：应用外壳/路径配置 → 媒体库页（列表+筛选+侧栏编辑+独立窗口对话框）→ 播放器页（mpv host + 自绘时间轴 + 播控快捷键）→ 剪辑台（时间轴缩略图、代理切档、裁剪合并视图）→ 备份/导入。
- 出口：M0、M1–M4 场景在 WinUI 壳上的自测全通过；`--full` 在 WinUI 产物上全绿；应用目录 ≤ ~70MB（slim+AOT）。（2026-12-18 已全部达成，见下「Phase 1 出口核验」。）
- 进展（2026-12-18）：`src/ClipVault.Win` 工程骨架已建（slim WinUI 3 + Core 引用 + mpv 子 HWND 壳）；§11.3 六项小验证已完成（5 项通过 + 混合 DPI 受单屏环境限制），详见 §11.3 执行结果。
- **第 1 块（应用外壳/路径配置）已完成**：`Theme/Tokens.xaml` 调色板（与 Avalonia 版对齐，十六进制色值仅存于 token 文件）；主窗口工具栏（打开视频 / 媒体库 / 剪辑 / 画质档位 / 通知）、播放器与媒体库视图切换、状态栏、`MainViewModel` 状态同步、`AppServices/AppConfig` 路径配置接入、拖放打开、Ctrl+O/Ctrl+L/Ctrl+S 与播放器 Space/←/→ 快捷键；小验证壳拆成独立 `Phase1ValidationWindow`（生产壳不再带探针控件，回归 18/18 PASS）。冒烟：带测试片上启动生产壳，日志确认 `win mpv initialized`、`shell open ingest created`、`win shell ready`。
- **第 2 块（媒体库页）已完成**：`Views/LibraryView`（ItemsRepeater + StackLayout 列表、点击选中高亮、加载更多分页；关键词 + 展开式多条件筛选；侧栏元数据编辑与技术参数详情；活动进度条状态栏）；`ILibraryWorkspaceUi` 适配器接 WinUI picker（`FileOpenPicker`/`FileSavePicker`/`FolderPicker` + `InitializeWithWindow`）；`ManualEntryDialog` / `ConfirmDialog` 走独立顶层 `Window`（不经根窗口弹层，避开子 HWND airspace）；工具栏「导入备份 ▾」MenuFlyout 显式 `ShouldConstrainToRootBounds=false`；筛选/编辑文本框双向同步走 TextChanged + VM 通知（避免 x:Bind TwoWay 写回光标跳动）；系统播放器打开复用 Core `SystemPlayer.Open`（防复发规则 9）。冒烟：带测试片启动自动入库 → Ctrl+L 切媒体库，截图确认计数「匹配 1 · 在线 1」、列表选中高亮、详情编辑区与技术参数齐全；空库空态提示正常。`gate --fast` 7/7 PASS、`check-repeated-mistakes` PASS。
- **第 3 块（播放器页）已完成**：新建 `Controls/TimelineCanvas`（Win2D CanvasControl 自绘播放时间轴：轨道/进度/关键帧刻度/滑块/悬停态，单击=精确 seek 并播放、拖拽=70ms 节流关键帧预览 seek、松手=精确 seek；色值取 `Theme/Tokens.xaml`），替换 `TimelineHost` 占位；`PlaybackSourceMachine` 接入（`PlaybackSourceHost` 适配器：画质档位切换、代理按需生成/进度/失败回退原片、换源恢复位置/暂停/片尾、`SetSelectedQualitySilently`、代理加载失败回退原片）；`OpenFileAsync` 对齐 Avalonia（`BeginOpen` 序号防竞态、`SetOpenedMedia`、`LoadOriginal`、后台 `KeyframeService.GetKeyframesAsync` 回填）；`FileLoadFailed` 接状态机与系统播放器兜底；播控/进度全部改读 `_source.Duration`；画质下拉展开时播控快捷键让位。**修复子窗口定位 bug**：`RepositionChild` 底部预留漏算状态栏高度，mpv 子 HWND 向下盖住时间轴上半区（且点时间轴会点到视频子窗口），补齐 `StatusBarHost.ActualHeight` 后对齐。冒烟：① 播放中 00:09.53/00:12.00，时间轴显示进度、关键帧刻度与滑块；② 点击时间轴中段 seek 到 00:07.10 并继续播放；③ 空格暂停（按钮变「播放」）；④ 隔离根 `defaultQuality=720p` 启动自动生成代理（日志 `proxy ready ... (720p, 1915 ms)`），界面显示「代理 720p」「720p 代理已就绪」、徽标切为「720p 代理 · 1280×720 · H.264 · D3D11VA 硬解 · 已播放完毕」、按钮「重播」。证据：`.artifacts/player-smoke-root/`、`.artifacts/proxy-smoke-root/`。`gate --fast` 7/7 PASS、`check-repeated-mistakes` PASS。
- **第 4 块（剪辑台与备份/导入、窗口壳自测移植）已完成**：
  - 剪辑台：`MainWindow.xaml` 视频行拆为「视频列 + 右侧 `EditPanel`（360 宽）」列布局，mpv 子 HWND 宽度随面板显示/隐藏收窄；新增 `MainWindow.Edit.cs`（`EditWorkspace` / `EditWorkspaceUi` 适配器、裁剪点输入与吸附按钮、片段列表/移除/清空、导出/取消/进度、系统播放器打开原片、`EnterEditModeAsync`/`ExitEditMode`、`OpenEntryInEditorAsync`、`--start-edit`、Ctrl+E / Ctrl+Shift+E、`IDisposable` 释放缩略图取消源）；`TimelineCanvas` 扩展缩略图条（Win2D `CanvasBitmap.LoadAsync(..., 96f)`、`ClearStrip`、`HasThumbnailStrip`/像素尺寸）与 `Segments` 区间叠加，编辑态高度 68 / 播放态 40；`Theme/Tokens.xaml` 补 `Timeline.Playhead`/`Timeline.StripKeyframe`/`Timeline.SegmentFill`；媒体库条目「剪辑」入口接 `OpenEntryInEditorAsync`，打开新文件或切媒体库时自动退出剪辑台。
  - 备份/导入：沿用第 2 块 `LibraryView` 的导出/合并导入/清空重建入口与 WinUI picker/ConfirmDialog；本次由 `--selftest-m3` 在 WinUI 壳跑通 `BackupVerification` 11 项（含界面导出、合并导入缺失重绑定、清空重建取消/确认）。
  - 窗口壳自测移植：WinUI 壳支持与 Avalonia 版相同的 `--selftest*` 参数与报告格式（`SelfTest/MainWindow.SelfTest.cs` 分派与公共辅助、`.Player.cs`（M0/代理失败/片尾）、`.Library.cs`（M1）、`.M4.cs`），并加 `ConfirmDialog.OpenedHook`、`PlayerFilePickerOverride`、`EditExportPathOverride`、`SystemOpenLauncherOverride`、`LastSystemPlayerProcess`、`HandleDroppedPathsAsync` 自测接缝。WinUI 无法进程内构造 `KeyRoutedEventArgs`/`DragEventArgs`：快捷键调用与 `KeyboardAccelerator` 回调相同的处理器（快捷键绑定本身已由 §11.3 v2 真实 SendInput 覆盖），拖放校验 `AllowDrop` + 同一落点处理器。结果（报告写入 `.artifacts/st-all/<场景>/report.json`）：**M0 20/20、eof 6/6、proxy-failure 6/6、library(M1) 23/23、m2 22/22、m3 11/11、m4 18/18（另连跑 3 次）、m5 11/11、media 3/3 全部 PASS**，检查项数与 `control_clipvault.cs` 的 `ExpectedChecks` 一致，进程退出码均为 0。
  - **修复自测退出卡死（用户反馈界面“未响应”）**：M4 在终止外部系统播放器进程后关闭窗口，UI 线程同步 `MpvPlayer.Dispose()` 内 `mpv_terminate_destroy` 可能长期不返回；`OnClosed` 改为后台线程执行销毁并限时等待（1500ms；正常约 40ms，超时记 `mpv dispose timed out` 后继续关闭，由进程退出回收），`ShutdownSelfTest` 改走 `Close()` 正常关闭路径（不用 `Application.Exit()`）。修复后全部场景均正常退出，`gate --fast` 7/7 PASS、`check-repeated-mistakes` PASS。
  - 人工待确认项（沿用 §11.3）：真实 Explorer 拖放、输入法组合过程、picker 对话框交互、混合 DPI 多屏。
- **Phase 1 出口核验（2026-12-18，完成）**：
  - AOT 发布接入：`ClipVault.Win.csproj` 增加 `<PublishAot>true</PublishAot>`（放工程属性而非命令行 `-p:`，不再向 `ClipVault.Core` 传播，`Core/packages.lock.json` 无变化）；Win 工程自身锁文件新增 `Microsoft.DotNet.ILCompiler` 11.0.1、`Microsoft.NET.ILLink.Tasks` 11.0.1、`runtime.win-x64.Microsoft.DotNet.ILCompiler` 11.0.1（预期项）；`TimelineCanvas` 补 `partial`（CsWinRT1028）。
  - **AOT 兼容修复**：NativeAOT 下媒体库筛选 ComboBox 的 `ItemsSource="{x:Bind Vm.*Options}"` 赋 `IReadOnlyList<FilterOption>` 抛 0x80070057 并导致 0xC000027B（Microsoft.UI.Xaml.dll）崩溃；改为构造时用代码填充 `ComboBoxItem`（`Tag=FilterOption`）并做 `SelectedIndex` / `SelectionChanged` 双向同步（与画质下拉同模式，AOT 已验证）。其余 XAML `x:Bind` 仅保留 DataTemplate 内直接属性绑定（AOT 验证可用）。
  - 产物体积（`.artifacts/phase1-aot-final/`，`dotnet publish -c Release`）：发布目录 119.1 MB（含 pdb 47.3 MB），去 pdb 71.8 MB；按发布口径剔除 pdb 与非 zh-CN/en-us 语言 MUI 后，绿色目录 `.artifacts/winui-dist-final/ClipVault/` 应用本体 **68.5 MB**（71 个文件，满足 ≤ ~70MB），exe 10.2 MB；含 runtime 资产（FFmpeg + libmpv 249.7 MB）整目录 318.2 MB。（中间发布产物约 440MB，已随工作树清理；数据保留在本节。）
  - 产物级验证（在 AOT 绿色目录 `winui-dist-final` 上执行，退出码均为 0）：9 个 `--selftest*` 场景全 PASS——M0 20/20、eof 6/6、proxy-failure 6/6、library(M1) 23/23、m2 22/22、m3 11/11、m4 18/18、m5 11/11、media 3/3（与 `control_clipvault.cs` 的 `ExpectedChecks` 一致），证据 `.artifacts/st-aot-final/<场景>/report.json`；`--phase1-validate` 18/18 PASS（`.artifacts/phase1-run-final-aot/phase1-validation.json`，覆盖 AOT 下 mpv/Win2D/时间轴自绘/核心依赖验证）。
  - 仓库门禁：`dotnet run scripts/gate.cs -- --full` 16/16 PASS（wall=122.2s；规则/格式/严格构建/裁剪分析/单元测试/Headless/3 个端到端冒烟 default·eof·proxy-failure/依赖审计/锁文件/性能阈值）；`check-repeated-mistakes` PASS。
  - 说明：`pack.cs` / `gate.cs` / `control_clipvault.cs` 仍指向 Avalonia 目标；本次 WinUI 绿色目录按发布口径手工组装，把门禁与打包切到 WinUI 产物列入 Phase 2。

**Phase 2：清理（已完成，2026-12-18）**
- 删除 `src/ClipVault/`（Avalonia 壳：Views/Controls/Theme/App/packages.lock 等 30 个受控文件）与 `tests/ClipVault.HeadlessTests/`（4 个测试/配置源码 + 锁文件与 xunit 配置）；`ClipVault.slnx` 只保留 `ClipVault.Core`、`ClipVault.Win`、`ClipVault.Tests`。HeadlessTests 全部是 Avalonia XAML 窗口测试，纯 ViewModel 单测（`MainViewModelTests` 等）已在 `ClipVault.Tests`，无需迁移。
- `scripts/gate.cs`：工作区改三工程；格式步骤三份（WinUI 壳/核心层/单元测试）；裁剪分析改为对 `ClipVault.Win` 用隔离锁副本 `EnableTrimAnalyzer=true` 构建；依赖审计与锁文件改 Win 工程；移除 Headless 步骤。`gate --fast` 5/5 PASS；`gate --full` 13/13 PASS（wall=132.9s，含 default/eof/proxy-failure 真实 WinUI 壳冒烟：default 20/20、eof 6/6、proxy-failure 6/6；单元测试 101 通过 / 0 跳过；性能阈值 ready=384 ms / ws=155.6 MiB / priv=106.2 MiB）。
- `scripts/pack.cs`：改为 `dotnet publish` WinUI 工程（csproj 已带 `PublishAot`），发布后按口径组装绿色目录——剔除 pdb、语言目录只留 zh-CN/en-us、非语言资产目录（如 `Microsoft.UI.Xaml`）保留；产物校验必需文件（含 `ClipVault.pri`、WindowsAppSDK/Win2D 运行时 DLL）并显式拒绝 pdb 与 onnxruntime/DirectML。实测 `pack` → `dist/ClipVault/`：**318.2 MB（应用本体 68.5 MB / 70 文件 + runtime 249.7 MB）**；`VERSIONS.txt` 记录 `app_publish: self-contained nativeaot windowsappsdk-self-contained`。`pack-zip.cs`、`worktree-add.cs`/`link-assets.cs`/`make-testdata.cs`/`fetch-runtime.cs` 与 `control_clipvault.cs`（dev exe 路径改为 `src/ClipVault.Win/bin/Debug/<TargetFramework>/win-x64/ClipVault.exe`，源码新鲜度扫描 Win+Core）均切到 WinUI 路径。
- 产物验证：`control_clipvault doctor --target dev` 11/11 PASS、`--target dist` 12/12 PASS；打包产物 `dist/ClipVault` 上 9 个 `--selftest*` 场景全 PASS——M0 20/20、eof 6/6、proxy-failure 6/6、library(M1) 23/23、m2 22/22、m3 11/11、m4 18/18、m5 11/11、media 3/3（退出码 0；证据 `.artifacts/verify-clipvault/phase2-pack-<场景>/report.json`）。
- 规则与文档：`check-repeated-mistakes.cs` 主工程指向 `ClipVault.Win`（规则 3/6/7/9/11/12/25、路径常量与扫描根同步；规则 12 按 WinUI 主 TFM 允许其余工程使用基础 TFM）；`AGENTS.md`、`README.md`、`docs/project-summary.md`、`verify-clipvault/SKILL.md` 与 features 文档改为 WinUI 3 定位（历史里程碑报告保留原样）。
- 本报告 §2.2（报废资产）与 §2.3（基础设施影响）已全部落地。

**重复入库去重性能修复（2026-12-18，已完成）**
- 根因：`entries.file_path` 没有索引，且 `UpsertEntry` 用 `WHERE file_path = $path OR ($fp <> '' AND fingerprint = $fp)` 的 OR 查询让 SQLite 无法走索引，每条入库都全表扫描；首次写入随表增长与重复入库随库规模都呈 O(n²) 退化（Spike E：10k 首次 10.7s、重复 46.2s 超 20s 阈值）。
- 修复：`LibraryStore.Initialize` 增加 `CREATE INDEX IF NOT EXISTS idx_entries_file_path ON entries(file_path)`（旧库启动时自动补齐，`SchemaVersion` 不变）；去重查询拆成两次索引查询（先按路径、无命中且指纹非空再按指纹，均 `ORDER BY id ASC LIMIT 1`），保持「路径优先、最小 id 优先」原语义；M5 分页检查偏移改为按 `syntheticCount` 推导（默认 1000 仍为 0/800/1000），使 `--selftest-m5-count 10000` 可整跑。
- 验证：`ClipVault.Tests` 102 通过 / 0 跳过（新增批内去重语义回归与旧库升级补齐索引断言）；`--scenario m5 --benchmark-count 10000` **11/11 PASS**：首次入库 `batch_ingest_ms=1771`（原 10673）、重复入库 `batch_repeat_ingest_ms=1104`（原 46235，约 42×）、分页 `pagination_query_ms=79`；证据 `.artifacts/verify-clipvault/fix-10k-m5/report.json`、`.artifacts/fix-10k-m5.log`。

**Phase 3：mac 原生化**——不变，仍前置 mac 硬件，Windows 1.0 之后。

### 11.3 Phase 1 首批小验证（6 项，均小于 spike）

1. **Popup/ComboBox/Flyout 悬在视频上**：WinUI 弹层走 `DesktopPopupSiteBridge`（独立顶层），大概率在子 HWND 之上——但画质档位下拉会弹到视频区域，必须实测确认。
2. **文件拖放到窗口**（`AllowDrop`）、**文件选择器**（WinAppSDK 2.x 现代 picker）、**键盘快捷键**、**中文 IME 输入**。
3. **mpv 在 AOT 下运行**：Spike A 是 JIT 跑通，补验 `MpvNative` 的 DllImport/LibraryImport 在 AOT 产物中正常。
4. **核心依赖 AOT 兼容**：SQLite（e_sqlite3）、System.IO.Hashing、System.Text.Json source-gen（反射序列化在 AOT 已禁用）。
5. **混合 DPI 多屏 + 125%/150%**（老遗留项，Win32 定位子窗口按 DPI 缩放需过此关）。
6. **时间轴自绘性能**（Win2D vs Canvas，千帧缩略图条滚动）。

**11.3 执行结果（2026-12-18，工作树 `winui3-phase1`，`ClipVault.Win --phase1-validate`，JIT 与 NativeAOT 各 18/18 PASS）**

| # | 验证项 | 结果 | 实测 / 结论 |
|---|---|---|---|
| 1 | Flyout / ComboBox 悬在视频上 | 通过 | ComboBox 下拉默认走独立弹层窗口 `Microsoft.UI.Content.PopupWindowSiteBridge`，命中测试与截图确认位于视频子 HWND 之上；**Flyout 默认 `ShouldConstrainToRootBounds=true` 会被视频子 HWND 盖住（实测不可见）**，设为 `false` 后走独立弹层窗口（探针像素 41707，截图确认可见）。⇒ 弹层统一规则补充：Flyout 必须显式 `ShouldConstrainToRootBounds=false`，或继续统一走独立顶层 Window |
| 2 | 拖放 / picker / 快捷键 / 中文输入 | 通过（含人工待确认项） | `AllowDrop` + DragOver/Drop 已接线；`FileOpenPicker` + `InitializeWithWindow` 构造成功；注入 Ctrl+L 触发 `KeyboardAccelerator`；`SendInput` Unicode 注入「中文输入」进入 TextBox。**真实 Explorer 拖放、输入法组合过程、picker 对话框交互仍需人工确认** |
| 3 | mpv 在 AOT 下运行 | 通过 | NativeAOT 产物（`runtime_aot=true`）：mpv client API 2.7 初始化 12ms；4K H.264 加载 329ms、`d3d11va` 3840×2160；播放推进 0.27s；精确 seek 45ms；`MpvNative` 的 DllImport/LibraryImport 与 DllImportResolver 在 AOT 正常 |
| 4 | 核心依赖 AOT 兼容 | 通过 | NativeAOT 下 SQLite（e_sqlite3 建库/写入/FTS）、System.IO.Hashing（XxHash64 指纹）、System.Text.Json source-gen（AppConfig 读写、.mblib 备份导出/导入往返）全部正常 |
| 5 | 混合 DPI 多屏 + 125%/150% | 部分验证（环境限制） | 当前机器仅 1 台 1920×1080@96（1.00x）；已确认 manifest `PerMonitorV2` 生效（线程感知等级=2）且窗口 DPI 与显示器一致；跨屏混合 DPI 切换需多显示器/125%/150% 真机补验 |
| 6 | 时间轴自绘性能 | 通过，选 Win2D | Win2D 1.4.0 只依赖 `Microsoft.WindowsAppSDK.WinUI`（slim，未拉完整元包）；千缩略图 90 帧滚动：Win2D 按可见区画约 18 张，绘制均值 **0.042ms** / 峰值 0.945ms（AOT 均值 0.016ms），帧间隔均值 16.61ms / 峰值 17.48ms；XAML Canvas+Shapes 1101 元素帧间隔均值 **21.03ms** / 峰值 28.69ms（已破 16.7ms 预算）⇒ 定案 Win2D |

工程骨架与证据：
- 新增 `src/ClipVault.Win`（WinUI 3 slim `Microsoft.WindowsAppSDK.WinUI` 2.7.2 + Win2D 1.4.0；`System.Drawing.Common` 9.0.0 仅验证截图用；unpackaged + self-contained + 可 AOT 发布），引用 `ClipVault.Core`；`Program.cs` 设 `DispatcherQueueSynchronizationContext`；Win32 STATIC 子 HWND 嵌 mpv，按客户区 + 工具栏高度 × DPI 定位。
- 验证入口：`ClipVault.exe --phase1-validate <outdir>`（可 `--only v1,v6` 子集）；报告 `phase1-validation.json`。
- 证据（工作树内忽略目录）：`.artifacts/phase1-run-jit-2/`、`.artifacts/phase1-run-aot/`（含 `phase1-v1-flyout.png`、`phase1-v1-combobox.png`、`phase1-validation.json`）。NativeAOT 发布产物 102.4MB（含 pdb 33MB、语言资源目录约 3.8MB；去 pdb ≈69.4MB，贴近 ~70MB 出口线；exe 8.2MB，无 onnxruntime/DirectML）。
- 坑记录：命令行 `-p:PublishAot=true` 会作为全局属性传播到被引用工程，把 `Microsoft.DotNet.ILCompiler`/`ILLink.Tasks` 写进 `ClipVault.Core/packages.lock.json`；正式 pack 需隔离各工程锁文件副本（同 gate 裁剪分析做法）或验证 `PublishAot` 放进 Win csproj 是否不再传播。
- 门禁：`check-repeated-mistakes` 规则 12 放行 `UseWinUI` 工程的 `{主工程 TFM}-windows*`，规则 6/9 等扫描范围纳入 `src/ClipVault.Win`；`gate.cs` 的构建/格式/锁文件步骤纳入 Win 工程（`gate --fast` 7/7 PASS）。

### 11.4 明确不做的事

- 不用完整 `Microsoft.WindowsAppSDK` 元包发布；不用 experimental TableView；不把 `ContentDialog` 当视频上的弹层。
- 不赌微软短期缩小 WinAppSDK 体积、修复 airspace、或一方 TableView 转正（按"不会发生"做计划，发生了算送分）。
- Phase 1 期间不给 Avalonia 版再加新功能（避免沉没成本继续累积）。
- 顺带（与 UI 无关、两版都受益）：**10k 重复入库去重 46.2s 超阈值**是真 bug（纯 DB 侧），Phase 0 未一并修；已于 2026-12-18 修复（见 §11.2 重复入库去重性能修复）。
- `--phase1-validate` 小验证壳保留在主程序：仅显式命令行参数触发，不暴露 UI、不影响正常启动；保留作 WinUI / Windows App SDK 升级时的回归探针（AOT、mpv、Win2D、SendInput 快捷键等 18 项）。

### 11.5 当前进度与下一步

- Phase 0：已完成（见 §11.2）。
- Phase 1 首步：`src/ClipVault.Win` 骨架 + §11.3 六项小验证已完成（见 §11.3 执行结果）。
- 已完成第 1 块：应用外壳/路径配置（见 §11.2 进展）。
- 已完成第 2 块：媒体库页（列表/分页/筛选/侧栏编辑/独立顶层对话框/备份导入入口，见 §11.2 进展）。
- 已完成第 3 块：播放器页（Win2D 时间轴、mpv 子窗口定位修正、播放源状态机/代理切档、关键帧回填、播控快捷键，见 §11.2 进展）。
- 已完成第 4 块：剪辑台（面板/缩略图条/片段叠加/无损裁剪与合并/导出取消/系统播放器）、备份/导入验证与窗口壳自测全场景移植（M0、M1–M4、eof、proxy-failure、m2/m3/m5/media 全 PASS；修复自测关闭卡死，见 §11.2 进展）。
- Phase 1 出口核验已完成：AOT 发布接通（csproj `PublishAot`，Core 锁文件不再污染）、修复 AOT 下媒体库筛选下拉 `ItemsSource` 绑定崩溃、最终 AOT 绿色目录应用本体 68.5 MB（≤ ~70MB）、9 个自测全 PASS、`--phase1-validate` 18/18 PASS、`gate --full` 16/16 PASS（见 §11.2）。
- Phase 2 清理已完成（2026-12-18）：Avalonia 工程与 HeadlessTests 已删除，`ClipVault.slnx` 只留 Core/Win/Tests；`gate.cs`/`pack.cs`/`pack-zip.cs`/`control_clipvault.cs` 全部切到 WinUI 产物（`pack` 自带 pdb 与语言资源裁剪、onnxruntime/DirectML 防回归）；`AGENTS.md`/`README.md`/`docs/project-summary.md`/SKILL 与 features 文档改为 WinUI 3 定位。`gate --fast` 5/5 PASS、`gate --full` 13/13 PASS、`pack` 绿色目录 318.2 MB（应用本体 68.5 MB / 70 文件）、dist `doctor` 12/12 PASS、dist 上 9 个 `--selftest*` 场景全 PASS（见 §11.2）。
- 重复入库去重性能修复已完成（2026-12-18，见 §11.2）：`idx_entries_file_path` 索引 + 去重查询拆两次索引查询，10k 重复入库 46.2s → 1.1s（首次 10.7s → 1.8s），`--scenario m5 --benchmark-count 10000` 11/11 PASS。
- 发布合规与收尾（2026-12-18）：FFmpeg（GPLv3）与 libmpv（LGPLv2.1+，zhongfly 构建 mpv commit `9880c3f7a5`）许可声明落地为仓库根 `THIRD-PARTY-NOTICES.md` + `licenses/GPL-3.0.txt`、`licenses/LGPL-2.1.txt`，`pack.cs` 随绿色目录分发并校验；`--phase1-validate` 明确保留为升级回归探针；用户发布包以 v0.2.0 产出（绿色目录 318.3 MB / 应用本体 68.6 MB，zip 133.0 MB；v0.2.0 产物上 9 个 `--selftest*` 场景与 10k M5 全 PASS）。
- 剩余待办均需真机或人工验证：F 混合 DPI 多屏 + 125%/150%、G 真实上千大文件 FFprobe 批导/跨机迁移，以及真实 Explorer 拖放、输入法组合、picker 交互；Phase 3（mac 原生化）仍前置 mac 硬件，Windows 1.0 之后。

---

## 12. 参考资料

- Avalonia：https://avaloniaui.net
- libmpv 手册：https://mpv.io/manual/master/
- FFmpeg：https://ffmpeg.org
- Choose a Windows development path：https://learn.microsoft.com/windows/apps/get-started/
- Windows developer FAQ：https://learn.microsoft.com/windows/apps/get-started/windows-developer-faq
- Windows App SDK release notes：https://learn.microsoft.com/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-2-0
- What's supported when migrating from UWP to WinUI 3：https://learn.microsoft.com/windows/apps/windows-app-sdk/migrate-to-windows-app-sdk/what-is-supported
- CommunityToolkit DataGrid（已弃用）：https://learn.microsoft.com/dotnet/communitytoolkit/archive/windows/datagrid
- ItemsRepeater 设计指南：https://learn.microsoft.com/windows/apps/design/controls/items-repeater
- Microsoft.UI.Reactor：https://microsoft.github.io/microsoft-ui-reactor/main/architecture-overview/
