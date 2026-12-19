# Manage the media library (M1)

ClipVault keeps entries in `data/library.db` (SQLite, WAL, FTS5) under the writable root. Opening a video ingests it automatically: FFprobe fills technical parameters, a content fingerprint identifies the original file, and an existing entry is reused instead of duplicated. The user edits 编号、标题、演员、导演、类别 in the detail pane, re-probes, opens the original in-app or in the system default player, or deletes the entry without deleting the original file. A user can also create a metadata-only entry with 「新建条目」 (no original file): it gets status `待关联`, a placeholder title 「未知视频001」 when the title is left blank, and 「关联本地文件…」 later binds an original and backfills the technical parameters.

## Sub-features

- LIB-1 SQLite schema creation (`entries`, `people`, `categories`, `entry_people`, `entry_categories`, `entries_fts` plus placeholder numbering), WAL, foreign keys, `user_version=2`.
- LIB-2 Ingest with FFprobe backfill and content fingerprint; repeated ingest reuses the same entry; renamed original with the same fingerprint reuses the entry and updates its path.
- LIB-3 Metadata edit (编号/标题/演员/导演/类别), trimming and dedupe, unique non-empty 编号, FTS5 sync, orphan cleanup.
- LIB-4 Delete entry cascade (links, orphan people/categories, FTS row) while keeping the original file on disk.
- LIB-5 File status online/missing/pending refresh (`待关联` entries stay pending until a file is linked; `标题待补全` placeholder titles are tracked); re-probe updates technical parameters.
- LIB-6 Media library view: entry list, auto-selected detail form, save, open in-app player, open with system default player (Shell boundary), view switching between library and player.
- LIB-7 Picker handlers (`PickAndIngestAsync` / `PickAndOpenAsync`) with injectable selection sources, the window `OnDrop` handler verified through the same drop path (WinUI cannot construct `DragEventArgs` in-process), real `ConfirmDialog` window cancel/confirm clicks, and a real external player process launch (`mpv.exe`) verified and cleaned up.
- LIB-8 Manual metadata-only entry (`新建条目` / `ManualEntryDialog`): code, title, actors, directors, categories; a blank title writes a sequential placeholder 「未知视频001」 (at least 3 digits, expands past 999, numbering never reused after delete); a non-empty code stays unique; the entry starts with an empty path, status `待关联` and a title-placeholder mark (saving the original placeholder keeps the mark, typing a real title clears it); garbled-filename ingest also gets a placeholder title while keeping the original filename; 「关联本地文件…」 attaches a chosen original (`LibraryIntake.AttachAsync`) and backfills technical parameters; placeholder/pending entries travel in `.mblib` backups.

## How to get to it (user POV)

- Launch `ClipVault.exe` with no arguments: opens the 媒体库 view; left list, right detail form.
- `入库视频…` toolbar button: multi-select file picker → ingest (unscripted).
- `新建条目` toolbar button: opens the 新建条目 dialog (`ManualEntryDialog`, separate top-level window; Enter = 创建条目, Esc/取消 closes without creating); a blank title gets a placeholder title and the new entry starts `待关联` (unscripted).
- Drag a video onto the window, or click `打开视频` in the player: ingest and open (drag/picker unscripted; startup argument scripted).
- Select an entry: fields fill in; click `保存元数据` (or `Ctrl+S`), `关联本地文件…` (picks an original for the selected entry and backfills technical parameters; unscripted picker), `重新探测`, `在应用内播放`, `系统播放器打开`, `删除条目`.
- Filter bar 状态 includes `待关联`; 「更多筛选」 → 条目标记 filters 仅看无原片 / 仅看标题待补全 (see `features/search-relocation.md`).
- Toolbar `媒体库` / `播放器` switches views (`Ctrl+L` toggles); `播放器` opens the M0 playback surface.

## Driving it with control-clipvault

Preconditions: build the target (`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`), one test clip exists, no other `ClipVault.exe` is running, interactive desktop available.

- **Library self-test (isolated temporary DB):**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m1-library-h264 --scenario library --root .artifacts/verify-clipvault/roots/m1-verify
  ```
  Expect `selftest: PASS`; report at `.artifacts/verify-clipvault/m1-library-h264/report.json` with `Metrics.selftest_mode == "library"`, schema tables, ingest technical summary, FTS text, and UI binding details. Repeat with `testdata/clip_4k_hevc10.mp4`.
- **Packaged library self-test:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m1-library-dist --scenario library --root .artifacts/verify-clipvault/roots/m1-dist
  ```
  Expect `selftest: PASS` and `e_sqlite3.dll` present in `dist/ClipVault/`.
- **GUI library capture:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m1/library-selected.png --settle 1.0
  ```
  Launch with a root whose `data/library.db` has at least one entry (for example the root used by the M0 playback selftest, which ingests on open). Expect title `ClipVault · 媒体库与播放`, left entry list, right metadata form with fields, technical summary, path, fingerprint and timestamps; log contains `library ready: entries=N`.
- **Manual-entry and placeholder coverage (fast suite):** `dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug` runs `tests/ClipVault.Tests/Integration/Library/PlaceholderEntryTests.cs` (sequential non-reused placeholder titles, `待关联` status, link/attach, garbled filename, backup round-trip) without launching the UI. The 新建条目 dialog and 关联本地文件… picker have no helper command; report them as unverified unless driven manually.
- **M0 playback regression:** run the default `selftest` after M1 changes.

## Gotchas

- The media library self-test uses a temporary database under `data/selftest-library-<guid>/` and removes it; it never touches the real `data/library.db`.
- `capture` without a video logs `mpv initialized:` when the hidden player host initializes and `library ready:` when the library view is shown; the helper accepts either.
- Deleting an entry keeps the original video file; deleting the test's dummy renamed file is part of the status test.
- The native file-picker dialog window itself is not OS-automated; the test injects the selected path through `FakeLibraryWorkspaceUi.OnPickIngestFiles` (the `ILibraryWorkspaceUi.PickIngestFilesAsync` seam) / `PlayerFilePickerOverride` and drives the real handlers. Drag-drop checks `AllowDrop=True` and invokes the same `OnDrop` handler directly (WinUI cannot construct `DragEventArgs` in-process); Explorer-originated OLE drag is not simulated and no routed `DragOver`/`Drop` event with a real `IStorageFile` is raised.
- The real external-player check launches the system-associated player (on the reference machine `C:\applications\mpv\mpv.exe`), records PID/name/exe/title, then kills only that PID. It expects `metrics.external_player_process=mpv` and `external_player_cleaned=true`. Close any unrelated mpv windows before running so the recorded PID is unambiguous.
- Manual entries have no original file: their 编号 uniqueness and placeholder numbering live in the shared library DB, deleting a placeholder entry never recycles its placeholder number, and pending entries are not affected by refresh or relocation until a file is linked.
- The confirm dialog checks use `ConfirmDialog.OpenedHook` to read the message/button and click cancel or confirm on the real dialog window.
