# 关键帧查询由 KeyframeIndex 独占

关键帧的时间查询此前有三套实现：`KeyframeSnap` 负责裁剪点吸附与校验（线性扫描）、`TimelineLayout` 负责刻度与密度的可视区间查询（自带一份二分 LowerBound）、`TimelineCanvas.StepKeyframe` 负责滚轮逐关键帧步进（线性扫描）。同一组关键帧的查询语义、容差与遍历方式散落在 Core 与 Win 两层，新增一种查询要在三处各写一份。

## 决定

1. 新建 `KeyframeIndex` module：持有按时间升序去重的关键帧列表，独占全部关键帧查询——步进 `Step`、对齐 `IsAligned`/`IsEndAligned`、最近 `Nearest`、吸附 `SnapNearest`、校验 `Validate`、区间定位 `LowerBound`，全部二分实现。`Create` 容忍乱序与重复值（排序去重），调用方无需自行保证有序。
2. `TimelineCanvas` 的 `StepKeyframe` 移入 Core（`KeyframeIndex.Step`，语义不变：严格越过当前位置、无则 NaN）；`Keyframes` 属性 setter 重建索引，步进查询不再在壳层自写遍历。
3. `TimelineLayout` 的刻度与密度查询改走 `KeyframeIndex.LowerBound`，删除其私有的 `LowerBound` 副本。
4. `KeyframeSnap` 删除：`EditPlan` 持有索引（`SetKeyframes` 时重建），吸附与校验改走索引；`EditWorkspace` 的对齐容差改引索引常量；`SnapResult`/`SegmentValidation` 随迁。删除测试通过。

## 后果

- 关键帧查询语义只存在一处，对齐容差（0.01s）、片尾容差（0.05s）、步进容差（1e-4s）单一定义，三套查询不可能再出现口径漂移。
- 步进逻辑从 Win 壳层移入 Core，由单元测试直接覆盖；壳层只剩接线。
- 索引构建一次、多次查询，比每次调用重新扫描更省；排序去重让各调用点不必重复保证输入有序。
- 行为不变：刻度、密度、吸附、校验、步进的既有用例原样通过（快速套件 310/310）。

Considered Options:
- 保留 `KeyframeSnap` 作为薄门面、内部委托索引：同一语义仍有两个名字，删除测试不够干净，放弃。
- 只移 `StepKeyframe` 进 Core，保留 `KeyframeSnap` 与布局查询：三套查询仍散落，正是本次要消除的重复，放弃。
- 索引保持无状态、每次传列表（沿用 `KeyframeSnap` 形态）：每次查询重复搜索，且调用方需自行保证有序，不如构建一次多次查询，放弃。
