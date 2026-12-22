# 新建条目改为媒体库内的页面，不再用模态对话框

「新建条目」在字段只有 5 个时是独立顶层模态窗口（`ManualEntryDialog`，打开期间用 `EnableWindow(owner,false)` 禁宿主）。ADR 0012 把它扩成与详情页共用的 19 字段表单后，模态窗口的三个前提都不成立了：长表单需要空间与对照、19 字段误关的代价高（模态没有草稿脏确认）、模态窗口无法被 `--selftest`/截图脚本驱动（本仓库每轮交付都要真实窗口证据）。

## 决定

1. 新增 `LibraryPage.EntryCreate`（`LibraryNavTarget.Create`）：媒体库内页面，复用详情页同一个容器与同一份 `EntryMetadataEditor`；页面差异只有标题栏文案（「新建条目」/保存按钮「创建条目」/取消）、隐藏预览图卡片与编辑开关。
2. 进入即创建态：`LibraryWorkspace.BeginCreateEntry()` 清空草稿并置 `IsCreatingEntry`；`ShowAsync` 切到任何其它页面时 `EndCreateEntry()`，草稿回到当前条目，空白草稿不会串到详情页。
3. 保存走创建：`SaveEntryMetadataAsync` 在新建页调用 `LibraryWorkspace.CreateManualEntryAsync()`（草稿 `TryBuildMetadata` → `LibraryStore.CreateManual(EntryMetadata)` 单事务），成功后 `ShowAsync(Entry(newId))` 进入详情查看态；校验失败留在新建页并显示字段错误。
4. 取消 = 返回：`CancelEditAsync` 先走 `ConfirmDiscardDraftAsync`（新建态文案「新建的条目尚未保存…」），确认后 `EndCreateEntry()` + `BackAsync()`。
5. 删除 `ManualEntryDialog` 与 `ILibraryWorkspaceUi.CreateManualEntryAsync` / `FakeLibraryWorkspaceUi.OnCreateManualEntry` 接缝：只保留一条创建路径与一套校验反馈。

## 后果

- 新建流程可被 `--selftest library` 与 `capture` 直接驱动：窗口自测的「新建条目页：填写元数据后创建条目并进入详情查看态」覆盖进入 / 填表 / 保存 / 落点。
- 新建与编辑共享草稿脏确认、面包屑与返回，19 字段误关不再直接丢输入。
- 新建页没有预览图入口（创建前没有条目 id），保存后进详情页再补；编辑开关在新建页隐藏，避免"退出编辑模式"与"取消新建"两个概念打架。
- 导航快照多一个 `IsCreating`；`LibraryNavigator` 的保存 / 取消 / 刷新分支各多一条。
- 独立模态窗口从产品中消失；`DialogUtil` 仍服务设置、导出选项与确认对话框等短表单。

Considered Options:
- 保留模态对话框：19 字段长表单 + 无脏确认 + 无法脚本取证，且与"长表单在页面"的既有惯例不一致，放弃。
- 复用 `LibraryPage.EntryDetail` 加 `IsCreating` 分支：`EntryDetail` 依赖 `SelectedEntry`，硬塞"没有条目的详情页"会让保存 / 编辑态 / 面包屑都多一个分支，放弃。
- 保留对话框作为快捷键快速创建（只填编号 / 标题）：两套创建路径、两套校验文案，放弃。
- 新建页不做脏确认、Esc 直接丢：19 字段下风险太高，放弃。