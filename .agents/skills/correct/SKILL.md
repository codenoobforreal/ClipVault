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

- **提交正文**：以中文为主，允许英文标识符、路径与代码片段；正文语言不可靠判定，不做检查。提交主题语言与 Conventional 前缀已由规则 5 强制，不在此重复。
- **历史改写**：先 `git bundle create ../clipvault-backups/<日期>-<tip>.bundle --all` 导出仓库外备份——`.artifacts/` 会被发布清理误删，备份不放仓库内。改写用 `git commit-tree <tree> -p <prev>` 链式构造新链：不碰工作区、树必然与原 tip 一致，`git diff <新> <旧> --stat` 为空加 `git rev-list --count` 核验后跑 gate。推送远端仅在操作者明确批准后用 `git push --force-with-lease`；治理约定以 `AGENTS.md`「本地开发工作流」为准，此处不重复细节以免两处漂移。为修提交语言而改写时，另查 `git log --all` 与本地 remote-tracking refs 不残留英文旧提交。
- **SSH 新端点主机键**：首次接入新 SSH 端点（如 `ssh.github.com:443`）不许把 keyscan 输出直接写进 known_hosts。流程：`ssh-keyscan -t ed25519 <host>` 实测键 → `ssh-keygen -lf` 算指纹 → 与官方公布指纹逐字符比对，并与本机已信任键（如 `github.com`）对照原始公钥 → 让操作者在 Git 交互确认框里点 OK。
- **环境注记**：Shell 可能在会话中途切换（PowerShell ↔ Git Bash）：写命令前先确认 Shell 种类，bash 里跑 PowerShell 片段用 `pwsh -NoProfile -File <脚本>`。沙箱默认只放行仓库目录，操作仓库外路径（`../`、`~/.ssh`、gh 凭据文件等）会被拒——预判到就先说明理由，再显式跳出沙箱执行。
- **中断报告**：长任务被打断或操作者问“进行到哪里了 / 怎么停止了”时，先列出已完成、未完成、下一步，再继续；不要只回“继续”或静默。

提交主题语言已由 `scripts/check-repeated-mistakes.cs` 强制（扫描 HEAD 最近 20 条）。提交正文语言与「先报进度再继续」已评估为不工具化：判据不可靠（正文混排英文标识符、进度是对话行为），修复成本高（改写历史）；两者的替代约定写在 `AGENTS.md` 的「常用命令 · 进度报告」与规则表末尾，不再作为 backlog 悬挂。当前 backlog：origin URL 必须为 SSH deploy key 别名（尚无历史违反样本，攒到第一次违反再加规则）；错分支提交防护（仅发生 1 次，等再现）；AGENTS.md/README 里 `gate.cs -- --<档位>` 与 gate.cs 实际接受的档位同步检查（CI 时代 `--ci` 漂移过，但文档与代码同提交修掉，无失败历史态可证明）。
