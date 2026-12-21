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

The operator keeps correcting agents in this repo for the same mistakes. Change the repo so the next agent can't make them. Assume every contributor is an agent that sees only the files it opened, copies the nearest example, and takes the shortest path that compiles; design the repo so a change that looks right from one file is right for the whole repo.

## Find the mistake classes

First, read recent commits, reverts, review comments, agent instruction files, and comments that explain workarounds. Group the mistakes into classes. A class counts once it has happened twice.

## Fix each class at the highest level that works

1. **Eliminate it with architecture.** Give each piece of state one owner and each task one supported way; hide internals so the wrong import fails; replace hand-synced lists with one source of truth; delete old ways and dead code an agent would copy.
2. **Enforce it with types so the bad state can't be written.** If bad code still compiles, add a lint or CI check whose error names the file, type, or function to use instead; if the pattern is already common, fail only when a change adds more.
3. **Test the behavior.** Fix or delete any test that still passes when the behavior it checks breaks, or that fails when only the internals change.
4. **Write docs or agent rules last, only for judgment calls.** Nothing fails when an agent skips them.

## Fix and prove

Then fix the most frequent classes now, one commit each. Prove each new check fails on a real past mistake. Run the same command locally and in CI. Exceptions go on the offending line with a reason, an expiry date, and a human's approval.

## Keep rules enforced

The rule list lives in two places, each the single source for its layer: C# semantic rules are `CLV0001`–`CLV0010` in `tools/ClipVault.Analyzers` (compile-time errors, proven against real mistakes), everything the compiler cannot see (XAML, docs, binaries, git config, commit messages) is numbered in the header of `scripts/check-repeated-mistakes.cs`. Do not duplicate either list in `AGENTS.md`. When the operator corrects you, fix the mistake and add or extend the check at the highest level that works — a Roslyn diagnostic for anything expressible in the syntax/semantic model, a script rule only for non-C# surfaces; if the rule was already there and nothing enforces it, fix it at the highest level in the same change. Drop a rule once its mistake can't happen. **Reply:** each class with its evidence, the level you picked, and why a higher level didn't work.

## 本仓库专有规则（ClipVault）

- **证明行尾/编码类规则**：检查器不要用 `git diff` / `git status` 枚举待检文件——Git 会归一化 CRLF↔LF，只改行尾会显示无改动而假通过；要直接遍历约定路径读字节并报出行号。临时改坏用 `git checkout -- <file>` 恢复，不留探针文件；一次只改坏一类（行尾类与语义类分开），避免两类失败混在一起。
- **用改写前的旧提交证明规则**：证明对象被 amend/rebase 改写后，只要对象仍在对象库（`git cat-file -e <旧提交>` 可读），`dotnet run scripts/check-repeated-mistakes.cs -- --ref <旧提交>` 仍可用来证明新规则拦得住真实历史失误（即使它已不在任何分支上）；先在当前树确认工作区 PASS，再用 `--ref <旧提交>` 确认报出预期错误。
- **检查器自身是 live surface**：`scripts/**.cs` 属于 live surface，`scripts/check-repeated-mistakes.cs` 的注释、错误文案与规则描述若原样写出被禁模式会自命中（曾使当前树多报 3 行）；把被禁片段拆开写或用字符串拼接构造匹配串；改完同时跑当前树（期望 PASS）与 `--ref <引入前提交>`（期望 FAIL）。**证明 --ref 输出会截断**：检查器失败只打印有限条违规（上限见脚本），历史提交同时触发多条规则时新规则可能被截到列表外，grep 不到不代表没命中；先看首行总违规数，再按规则关键词分别 grep，必要时提高上限。
- **规则作用域按类覆盖**：修复或扩展既有规则时核对所有同类层（如 `src/ClipVault.Win/SelfTest` 与 `src/ClipVault.Core/Verification`），缺口扩展现有规则而不是只治事故目录。
- **运行时不变量的证明**：规则守护的是运行时行为（如 gate 不得改写已入库文件）时，不要只造合成坏文件；临时撤掉保护参数/隔离（如 `-p:NuGetLockFilePath=`）跑真实命令，确认新检查 FAIL 并列出被改写文件，收尾同时还原脚本与被改写的受跟踪文件（`git checkout -- <file>`），再确认 PASS。
- **历史改写**：用 `git commit-tree <tree> -p <prev>` 链式构造新链（不碰工作区，树必然与原 tip 一致），`git diff <新> <旧> --stat` 为空并跑 gate；备份、批准与推送见 `AGENTS.md`「本地开发工作流」。为修提交语言而改写时，另查 `git log --all` 与本地 remote-tracking refs 不残留英文旧提交。
- **SSH 新端点主机键**：首次接入新 SSH 端点（如 `ssh.github.com:443`）不许把 keyscan 输出直接写进 known_hosts。流程：`ssh-keyscan -t ed25519 <host>` 实测键 → `ssh-keygen -lf` 算指纹 → 与官方公布指纹逐字符比对，并与本机已信任键（如 `github.com`）对照原始公钥 → 让操作者在 Git 交互确认框里点 OK。
- **环境注记**：Shell 可能在会话中途切换（PowerShell ↔ Git Bash）：写命令前先确认 Shell 种类，bash 里跑 PowerShell 片段用 `pwsh -NoProfile -File <脚本>`。沙箱默认只放行仓库目录，操作仓库外路径（`../`、`~/.ssh`、gh 凭据文件等）会被拒——预判到就先说明理由，再显式跳出沙箱执行。命令已完整输出并带退出码后，宿主有时仍追加「命令被安全策略拦截…」尾注；这是提示层噪音，先用只读命令（如 `git status --short`、`Test-Path`）核对实际状态再决定是否重试，不要盲目重跑写操作或还原命令。同一文件的多处 `Edit` 不要放在同一个并行调用批次里：宿主自动审批可能以 `target_not_pending` 跳过其中部分编辑，造成静默缺改与重试；按文件串行编辑，并逐条核对每个 `Edit` 的返回。

当前 backlog：origin URL 必须为 SSH deploy key 别名（尚无历史违反样本，攒到第一次违反再加规则）；`control_clipvault.cs` 场景清单与 gate 冒烟清单、文档的一致性检查（目前靠人工评估选定场景，尚无失败样本）。
