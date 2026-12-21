# 文档索引

本目录只保留与当前实现一致的文档；历史里程碑报告、迁移调研等一次性材料已删除，需要时从 git 历史查看。

## 用户

- [README](../README.md)：安装、使用、快捷键、常见问题。
- [releases/](releases/)：各版本发布说明（`vX.Y.Z.md`，发布流程生成）。

## 需求与架构

- [project-summary.md](project-summary.md)：需求清单、技术选型、总体架构、里程碑、风险。
- [architecture.md](architecture.md)：按当前代码整理的模块职责、接缝、数据流与持久化。
- [settings.md](settings.md)：`config.json` 字段参考（默认值、取值范围、生效时机）。
- [media-process-module.md](media-process-module.md)：FFmpeg/FFprobe 媒体进程 module 的 seam 与 adapter 设计。
- [database-field-audit.md](database-field-audit.md)：SQLite schema v5 字段取舍与备份兼容策略。
- [adr/](adr/)：架构决策记录（ADR-0001 … ADR-0010）。

## 开发与验证

- [development.md](development.md)：环境、构建、测试、门禁、验证、打包与发布、脚本清单。
- [test-architecture.md](test-architecture.md)：测试分层边界（Unit / Integration / EndToEnd / 真实窗口）。
- [../.agents/skills/verify-clipvault/SKILL.md](../.agents/skills/verify-clipvault/SKILL.md)：真实窗口验证技能与逐特性取证配方。
- [../AGENTS.md](../AGENTS.md)：仓库协作约定、质量关口与本地发布流程。

## Agent 协作

- [agents/issue-tracker.md](agents/issue-tracker.md)：本地 Markdown 问题跟踪约定（`.scratch/`，不入库）。
- [agents/triage-labels.md](agents/triage-labels.md)：工单状态标签。
- [agents/domain.md](agents/domain.md)：领域文档与 ADR 的阅读约定。
