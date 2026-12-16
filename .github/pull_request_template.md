## 变更

<!-- 一句话：改了什么、为什么 -->

## 本地验证

- [ ] `dotnet run scripts/gate.cs -- --full` 通过（提交/合并前档位）
- [ ] 若断网或 GitHub 不可用，已在 PR 里贴出本地 gate 结论作为依据

## 审批与合并（机制，不是建议）

- 本仓库的 PR 由 AI agent 创建与修复。**agent 不得批准自己的 PR，也不得合并。**
- 人类批准是合并的必要条件：`main` 要求至少 1 个 human approval + `gate` 检查通过。
- `dismiss stale approvals` 已开启：批准之后 agent 再推新提交，批准自动作废，需重新批准。
- 合并只允许 squash（历史保持线性）；`main` 禁止 force push 与删除。
