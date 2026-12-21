# 时间轴带几何由 TimelineLayout 独占

时间轴的媒体带几何此前存在两处实现：`TimelineLayout` 持有布局常量（缩略图带高、带间隔、进度轨区），而 `TimelineVisualSession.ComputeTimelineHeight` 用一串字面量（`44 + 2 + wave + 24`、`68`、`48`）独立重算控制区高度。同一几何在两处各写一份，调整带高或轨道区必须同步两处，漏改一处即高度与布局错位。此外声波下限有两个互相冲突的数值：配置区间 `AppConfig.MinWaveformHeight = 24` 与布局私有常量 `TimelineLayout.MinWaveformHeight = 18`——配置保证请求值不小于 24，布局却按 18 兜底，两套口径并存。

## 决定

1. `TimelineLayout` 成为带几何的唯一 owner：新增 `ComputeHeight`，两带同开 = 缩略图带 + 间隔 + 声波带 + 进度轨区，单带与无带按几何下限取，公式全部引用模块自身常量。
2. `TimelineVisualSession` 删除 `ComputeTimelineHeight`，同时解除对 `ClipVault.Config` 的依赖；`MainWindow.Edit` 的高度调用点改走 `TimelineLayout.ComputeHeight`。
3. 声波下限统一为 `AppConfig.MinWaveformHeight`（24）：删除 `TimelineLayout.MinWaveformHeight(18)`，布局内的下限与收敛都引用配置常量。配置区间是持久化值的用户可见契约，布局几何跟随配置，不再另设数值。

## 后果

- 高度公式的字面量只存在一处，调整带几何不需要再同步两个模块。
- 声波下限从两个数值收敛为一个（24），布局行为与配置区间不可能再漂移；此前 18 的分支在配置路径下本就不可达。
- `TimelineVisualSession` 退回纯会话状态机（加载/开关/取消/回退），不再承担几何计算。
- 高度公式的用例从 `TimelineVisualSessionTests` 迁至 `TimelineLayoutTests`，公式数值不变（48/68/110/150/94 等断言原样保留）。

Considered Options:
- `ComputeTimelineHeight` 留在 `TimelineVisualSession`，改为引用 `TimelineLayout` 常量：会话模块仍持有一份几何公式，且需要把大量布局常量公开，ownership 依旧分裂，放弃。
- 下限统一为 18（把 `AppConfig.MinWaveformHeight` 改成 18）：放宽了配置区间，改变已持久化配置值的含义，配置区间是用户可见契约，放弃。
- 布局保留 18 作为渲染兜底、只统一引用路径：两套下限数值仍并存，与本次要消除的冲突不符，放弃。
