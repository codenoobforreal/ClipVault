# ClipVault

Windows 桌面端本地视频媒体库 + 无损剪辑工具（.NET 10 + Avalonia 11 + libmpv + FFmpeg CLI + SQLite，绿色免安装）。

- 方案与需求：`docs/project-summary.md`
- 当前进度与验证记录：`docs/m0-report.md`
- 构建：`dotnet build src/ClipVault/ClipVault.csproj -c Debug`
- 自测：`src/ClipVault/bin/Debug/net10.0/ClipVault.exe --selftest testdata/clip_4k_h264.mp4 --selftest-report testdata/m0-selftest.json`
- 绿色打包：`bash scripts/pack.sh`（产物 `dist/ClipVault/`）

## Agent skills

### Issue tracker

Issues and specs live as local markdown files under `.scratch/<feature>/` (no remote tracker, no GitHub SSH). See `docs/agents/issue-tracker.md`.

### Triage labels

Default five canonical labels: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix` (used as the `Status:` value in local ticket files). See `docs/agents/triage-labels.md`.

### Domain docs

Single-context layout: `GLOSSARY.md` at repo root + `docs/adr/` (created lazily when terms/decisions get resolved). See `docs/agents/domain.md`.
