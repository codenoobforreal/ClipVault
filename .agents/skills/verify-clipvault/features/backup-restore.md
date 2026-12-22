# Export and import .mblib backups (M3)

ClipVault exports the media library as a single `.mblib` zip containing `manifest.json` (format, schema version, app version, exported time, counts) and `library.json` (entries, people, categories, original file references and content fingerprints), without video files or any local cache (proxies / thumbnails / keyframes); only portable data is exported and derived artifacts are regenerated from the source video after import. Import can rebuild a library (clearing existing entries) or merge into it (dedupe by non-empty code or fingerprint, union metadata). Missing originals can be rebound by scanning a target directory by size + content fingerprint.

## Sub-features

- BACKUP-1 export `.mblib` zip with manifest + library JSON, UTF-8, atomic temp→move, empty library supported. BACKUP-2 replace import rebuilds from archive: clears entries/links/people/categories/FTS, recreates entries with technical parameters, metadata, timestamps, file refs and fingerprints; original files are not deleted. BACKUP-3 merge import dedupes by non-empty code then fingerprint; unions actors/directors/categories keeping order; keeps existing non-empty title/code; fills empty code from backup; keeps unrelated entries.
- BACKUP-4 archive validation rejects missing manifest/library, unsupported schema version, invalid JSON, manifest/library count mismatch, duplicate non-empty codes and any extra file or entry path referencing a local cache (proxies / thumbs / data) without touching the library. BACKUP-5 imported entries are online if the referenced file exists at import time, otherwise missing (path/fingerprint preserved). BACKUP-6 import with optional relocate directory (or UI folder prompt when new entries are missing) scans target directory by size bucket + content fingerprint and rebinds moved/renamed originals. BACKUP-7 UI: 「导出备份…」 save picker; 「导入备份 ▾」 menu with 「合并导入…」 and 「清空重建媒体库…」 (real confirmation dialog, cancel leaves library untouched); status bar summary and list refresh.

## How to get to it (user POV)

- Media library toolbar 「导出备份…」 → choose `.mblib` path. 「导入备份 ▾」 → 「合并导入…」 or 「清空重建媒体库…」 → confirm dialog for replace → choose `.mblib` file. If new imported originals are missing, choose target directory to scan and rebind; cancel keeps them missing for later relocation buttons.

## Driving it with control-clipvault

Preconditions: build target, test clip exists, no other `ClipVault.exe` running, interactive desktop.

- **backup-restore self-test (isolated temporary DBs/dirs):** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name backup-restore --scenario backup-restore --root .artifacts/verify-clipvault/roots/backup-restore-verify` — expect `selftest: PASS`, `Metrics.selftest_mode == "backup-restore"`. Checks cover archive structure + empty export, rebuild round-trip + FTS, replace over non-empty library, merge dedupe/metadata union/code fill, corrupt archive validation, missing marking, import-time auto relocation, UI export, UI merge import with auto relocation, UI replace cancel, UI replace confirm.
- **Packaged backup-restore:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name backup-restore-dist --scenario backup-restore --root .artifacts/verify-clipvault/roots/backup-restore-dist`.
- **GUI toolbar capture:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m3/library-backup-toolbar.png --settle 1.0` — expect 导出备份… and 导入备份 ▾ buttons in the toolbar.
- **Regressions:** rerun `--scenario search-relocate`, `--scenario library`, and default `--selftest`; each expects `selftest: PASS`.

## Gotchas

- The M3 test moves its dummy B original into a target directory to simulate another machine; the export archive itself never contains video data.
- Replace import is confirmed through `FakeLibraryWorkspaceUi.OnConfirm` (the `ILibraryWorkspaceUi` seam); the real UI uses `ConfirmDialog.ShowAsync`. Cancel path must not invoke the import file picker or change the DB. (`ConfirmDialog.OpenedHook` is the M1 library test's seam, not M3's.) Save/open/folder native dialog windows are not OS-automated; tests inject paths via `FakeLibraryWorkspaceUi.OnPickExportPath` / `OnPickImportPath` / `OnPickFolder` (the `ILibraryWorkspaceUi.PickBackupExportPathAsync` / `PickBackupImportPathAsync` / `PickFolderAsync` seams) and call the real handlers.
- The status summary before auto-relocation reports missing count at import time; final message appends `扫描目录重绑定 N 条，仍丢失 M 条`.
