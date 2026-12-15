# 状态标签

本地工单使用五个状态标签，取值与含义如下。

| 标签 | 含义 |
|---|---|
| `needs-triage` | 维护者需要评估问题 |
| `needs-info` | 等待报告者补充信息 |
| `ready-for-agent` | 规格完整，可以由 agent 离线执行 |
| `ready-for-human` | 需要人工实现 |
| `wontfix` | 不处理 |

技能提到某个状态时，使用表中的标签字符串。本地 markdown 工单把这些字符串作为 `Status:` 行的值。

仓库存在 `SCOPE.md` 时，先按它判断工单是否属于范围。超出范围的工单关闭为“not planned”。
