# 领域文档

工程技能浏览代码前，按本文件读取项目的领域文档。

## 先读这些

- 仓库根目录的 `GLOSSARY.md`。
- 如果存在 `GLOSSARY-MAP.md`，它指向每个上下文各自的 `GLOSSARY.md`。按主题读取相关文件。
- `docs/adr/` 中与当前工作相关的 ADR。多上下文仓库还要检查 `src/<context>/docs/adr/` 中的上下文级决策。

这些文件不存在时直接继续。不要提示缺失，也不要主动建议创建。`/domain-modeling` 技能在术语或决策真正确定时再创建它们。

## 文件布局

当前仓库是单上下文布局：

```text
/
├── GLOSSARY.md
├── docs/adr/
│   ├── 0001-example-decision.md
│   └── 0002-another-decision.md
└── src/
```

如果根目录出现 `GLOSSARY-MAP.md`，仓库为多上下文布局。此时系统级决策放在 `docs/adr/`，上下文级决策放在 `src/<context>/docs/adr/`，每个上下文各有一份 `GLOSSARY.md`。

## 使用术语表中的词

输出中出现的领域概念，包括工单标题、重构建议、假设和测试名称，使用 `GLOSSARY.md` 定义的术语。不要换成术语表明确排除的同义词。

需要的概念不在术语表中时，先判断这是否是项目未使用的自造词。如果确实是术语缺口，记录下来交给 `/domain-modeling` 处理。

## 标出 ADR 冲突

输出与已有 ADR 冲突时直接说明，不要悄悄覆盖。例如：

> 与 ADR-0007 冲突，但值得重新讨论，原因是……
