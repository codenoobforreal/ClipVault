# 问题跟踪：本地 Markdown

项目的问题与规格存放在 `.scratch/` 下的 markdown 文件里，不使用远程跟踪器。

## 约定

- 每个功能一个目录：`.scratch/<feature-slug>/`。
- 规格文件为 `.scratch/<feature-slug>/spec.md`。
- 实现工单每个文件一张，放在 `.scratch/<feature-slug>/issues/<NN>-<slug>.md`，编号从 `01` 开始。不要把所有工单写进同一个文件。
- 工单文件靠前位置用 `Status:` 行记录状态，取值见 `docs/agents/triage-labels.md`。
- 评论和讨论历史追加到文件末尾的 `## Comments` 标题下。

## 技能要求发布到问题跟踪器时

在 `.scratch/<feature-slug>/` 下新建文件。目录不存在时先创建目录。

## 技能要求读取相关工单时

直接读取引用路径的文件。用户通常会给出路径或工单编号。

## Wayfinder 操作

`/wayfinder` 使用一个 map 文件，每个工单对应一个 child 文件。

- map 文件：`.scratch/<effort>/map.md`，包含 Notes、Decisions so far 和 Fog 三部分。
- child 工单：`.scratch/<effort>/issues/NN-<slug>.md`，编号从 `01` 开始，正文写问题。`Type:` 行记录类型，取值为 `research`、`prototype`、`grilling` 或 `task`。`Status:` 行记录 `claimed` 或 `resolved`。
- 阻塞关系：文件靠前位置写 `Blocked by: NN, NN`。列出的文件全部为 `resolved` 后，工单解除阻塞。
- 可领取范围：扫描 `.scratch/<effort>/issues/` 中未解决、未阻塞且未领取的文件，编号最小的优先。
- 领取：把 `Status:` 改为 `claimed` 并保存，然后开始工作。
- 解决：在 `## Answer` 标题下写答案，把 `Status:` 改为 `resolved`，再在 map 文件的 `## Decisions so far` 标题下添加一句摘要和链接。
