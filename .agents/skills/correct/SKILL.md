---
name: correct
description: Find the mistakes agents keep repeating in this repo and make each
  one impossible. Try architecture first, then types, then a lint whose error
  names the fix, then a test, and write docs last. Prove each check fails on a
  real past mistake. Repeat this each time the operator corrects you. Use for
  /correct.
  中文触发：总是犯同样的错、反复纠正 agent、别再犯、把教训变成检查、加 lint 或测试防复发、建立规则对照表、长任务中途停止、反复问进行到哪里了、别再卡住。
disable-model-invocation: true
---

# Correct

The operator keeps correcting agents in this repo for the same mistakes. Change the repo so the next agent can't make them.

Assume every contributor is an agent that sees only the files it opened, copies the nearest example, and takes the shortest path that compiles. Design the repo so a change that looks right from one file is right for the whole repo.

## Find the mistake classes

First, read recent commits, reverts, review comments, agent instruction files, and comments that explain workarounds. Group the mistakes into classes. A class counts once it has happened twice.

## Fix each class at the highest level that works

1. **Eliminate it with architecture.** Give each piece of state one owner and each task one supported way. Hide internals so the wrong import fails. Replace hand-synced lists with one source of truth. Delete old ways and dead code an agent would copy.
2. **Enforce it with types so the bad state can't be written.** If bad code still compiles, add a lint or CI check whose error names the file, type, or function to use instead. If the pattern is already common, fail only when a change adds more.
3. **Test the behavior.** Fix or delete any test that still passes when the behavior it checks breaks, or that fails when only the internals change.
4. **Write docs or agent rules last, only for judgment calls.** Nothing fails when an agent skips them.

## Fix and prove

Then fix the most frequent classes now, one commit each. Prove each new check fails on a real past mistake. Run the same command locally and in CI. Exceptions go on the offending line with a reason, an expiry date, and a human's approval.

## Keep the rule table

Last, keep a table in the agent instruction file that pairs each rule with what enforces it. When the operator corrects you, fix the mistake and add the rule. If the rule was already there and nothing enforces it, that's a repeat, so fix it at the highest level in the same change. Drop a rule once its mistake can't happen.

**Reply:** each class with its evidence, the level you picked, and why a higher level didn't work.

## 本仓库专有规则（ClipVault）

- **提交语言**：git 提交主题使用中文；Conventional Commits 的 `type` / `scope` / `: ` 规范保持不变（`feat:`、`fix(app):` 等前缀不翻译），只翻译描述。历史提交同样要求中文。正文以中文为主，允许英文标识符、路径与代码片段（正文语言不可靠判定，不做检查）。改写历史前先导出 bundle 备份，改写后检查 `git log --all` 与本地 remote-tracking refs 不残留英文旧提交；不要推送远端。
- **中断报告**：长任务被打断或操作者问“进行到哪里了 / 怎么停止了”时，先列出已完成、未完成、下一步，再继续；不要只回“继续”或静默。

提交主题语言已由 `scripts/check-repeated-mistakes.cs` 强制（扫描 HEAD 最近 20 条）。提交正文语言与「先报进度再继续」已评估为不工具化：判据不可靠（正文混排英文标识符、进度是对话行为），修复成本高（改写历史）；两者的替代约定写在 `AGENTS.md` 的「常用命令 · 进度报告」与规则表末尾，不再作为 backlog 悬挂。
