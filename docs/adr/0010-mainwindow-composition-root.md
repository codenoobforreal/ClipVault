# MainWindow 收缩为组合根，壳层按职责域拆为五个模块

MainWindow 此前同时承担组合根与全部壳层职责：4996 行的窗口类里直接写着播放控制、打开链路、剪辑会话生命周期、设置套用与壳层装饰五类逻辑，字段、构造接线与业务方法交织。任何一类职责的修改都要在窗口内定位散落的多处代码，职责边界只能靠约定维持，没有可检查的单一来源；窗口也无法在不复制逻辑的情况下被自测或替换任一职责。

## 决定

1. MainWindow 收缩为组合根：只保留字段声明、构造接线（模块构造与依赖注入）、事件订阅与薄转发方法；五类职责的逻辑实体全部迁出，窗口不再直接持有其实现。
2. 壳层按职责域拆为五个模块，均取「internal interface + internal sealed class 隐式实现」：`PlayerController`（播放控制）、`VideoOpener`（打开链路）、`EditSessionController`（剪辑会话生命周期）、`SettingsApplier`（设置套用与显示标志状态）、`ShellChrome`（壳层装饰：播放条显隐、响应式布局、子窗口定位）。成员保持 public 以满足隐式实现（CS0737）。
3. 模块不回指窗口：XAML 控件与窗口能力（句柄、关闭态、剪辑态、页面导航、响应式布局触发等）经构造注入；状态字段（如缩略图/声波显示标志）迁入模块持有，窗口以只读转发属性（`ShowThumbnails`/`ShowWaveform`）读取，不复制状态。
4. 已搬迁的方法在窗口保留薄转发方法（`SyncShellChrome`、`ApplyResponsiveLayout`、`RepositionChild`、`ApplySettings`、`OnSettingsChanged`、`SetEditDisplayFlags`、`SyncDisplayFlagsFromConfig`、`SyncTimelineInteractionSettings`、`UpdateEditTimelineHeight` 等）：自测与既有委托接线（事件订阅、构造参数、跨模块回调）无需改动，转发即原行为。
5. 跨类调用改道不保留重复入口：窗口静态方法 `ModifierLabel` 迁至 `SettingsApplier.ModifierLabel`，唯一调用方 `ShortcutsDialog` 改道调用模块，窗口侧不再保留同名实现。
6. 构造期循环以构造后绑定打破：`SettingsApplier` 的套用链路需要剪辑会话能力（等待视频判定/键帧刷新），而 `EditSessionController` 的构造又需要显示标志状态，互为前置；采取 `_settings` 先建、`_editSession` 后建，剪辑会话能力经 `BindEditSession(Func<bool>, Action)` 在 `_editSession` 赋值后注入，模块间不形成构造期循环，也不放宽空引用诊断。

## 后果

- 每类职责有单一来源：播放控制、打开链路、剪辑会话、设置套用、壳层装饰的修改各自落在对应模块内，窗口只做接线。
- MainWindow 从 4996 行收缩至约 1653 行（xaml.cs 897 + Edit.cs 756），五个模块合计约 1707 行；窗口体量与其承担的接线职责相当。
- 窗口能力经 Func/Action 注入、模块不回指窗口，壳层模块边界在代码结构上可检查，不依赖注释承诺。
- 薄转发与只读转发属性保证自测调用与既有接线行为不变，批次内未改任何自测与外部调用方。
- 快速套件 314/314 通过，`gate --fast` 全绿；批次完成后以 `gate --full` 全量验证。

Considered Options:
- 单模块承载全部壳层职责（如一个 `ShellModule`）：五类职责仍混在一处，拆分的收益只剩入口收敛，模块间耦合反而更深，放弃。
- 窗口直接调用模块内部实现、不经接口：失去编译期边界，自测无法替换 seam，模块间的隐性依赖重新回流窗口，放弃。
- 显示标志状态留在窗口、模块每次经 Func 读取：状态双源（窗口字段与设置配置各一份），切换标志时状态与套用动作的一致性无单一来源，放弃。
- 用属性注入或服务定位替代构造注入：窗口组合根的构造顺序本就明确，显式参数即文档，服务定位会把依赖关系重新藏回运行时，放弃。
