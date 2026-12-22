# Library: manage entries, search, filter, and relocate originals

## Sub-features

### Manage the media library (M1)

- LIB-1 SQLite schema creation (`entries`, `people`, `categories`, `entry_people`, `entry_categories`, `entries_fts` plus placeholder numbering), WAL, foreign keys, `user_version=2`; LIB-2 ingest with FFprobe backfill and content fingerprint, repeated ingest reuses the same entry, renamed original with the same fingerprint reuses the entry and updates its path; LIB-3 metadata edit (编号/标题/演员/导演/类别), trimming and dedupe, unique non-empty 编号, FTS5 sync, orphan cleanup; LIB-4 delete entry cascade (links, orphan people/categories, FTS row) while keeping the original file on disk; LIB-5 file status online/missing/pending refresh (`待关联` entries stay pending until a file is linked; `标题待补全` placeholder titles are tracked), re-probe updates technical parameters; LIB-6 media library view: entry list, auto-selected detail form, save, open in-app player, open with system default player (Shell boundary), view switching between library and player.
- LIB-7 picker handlers (`PickAndIngestAsync` / `PickAndOpenAsync`) with injectable selection sources, the window `OnDrop` handler verified through the same drop path (WinUI cannot construct `DragEventArgs` in-process), real `ConfirmDialog` window cancel/confirm clicks, and a real external player process launch (`mpv.exe`) verified and cleaned up.
- LIB-8 manual metadata-only entry (`新建条目` / `ManualEntryDialog`): the dialog hosts the same `EntryMetadataEditor` as the detail form, so all 19 metadata fields are editable at creation (编号/标题/中文标题/评分/系列/出版商/发行日期/字幕策略/已看过/磁力链接/内容描述/备注/语言/字幕语言/同内容组/片段映射/演员/导演/类别) and land in one transaction (`LibraryStore.CreateManual(EntryMetadata)`, including series/publisher and entry relations); video preview images and technical parameters stay out of the form (they are added from the detail page after creation); a validation failure keeps the dialog open and names the offending field; a blank title writes a sequential placeholder 「未知视频001」 (at least 3 digits, expands past 999, numbering never reused after delete); a non-empty code stays unique; the entry starts with an empty path, status `待关联` and a title-placeholder mark (saving the original placeholder keeps the mark, typing a real title clears it); garbled-filename ingest also gets a placeholder title while keeping the original filename; 「关联本地文件…」 attaches a chosen original (`LibraryIntake.AttachAsync`) and backfills technical parameters; placeholder/pending entries travel in `.mblib` backups.

### Search, filter, and relocate originals (M2)

- SEARCH-1 keyword search via FTS5 with LIKE fallback for CJK substrings/people/categories, escaping `%`, `_`, `\`. SEARCH-2 structured filters: code, actor, director, category, min/max duration, resolution (4K/1080p+/720p+/SD), video codec, audio codec (incl. none), file status (在线/丢失/待关联), entry flag (仅看无原片 / 仅看标题待补全), combinable with AND. SEARCH-3 pagination (`limit`/`offset`) with total, online, missing and pending counts; UI page size 200 and 「加载更多」. SEARCH-4 UI filter bar: keyword row (`关键词` + 搜索/重置) plus collapsible 「更多筛选」 (编号/演员/导演/类别/时长≥/≤/分辨率/视频编码/音频编码/状态/条目标记); apply, empty-result hint, invalid duration rejection, reset; FTS row stays in sync after metadata edits.
- RELOC-1 startup/refresh marks inaccessible originals missing, status filter reflects it. RELOC-2 relocate from historical directories (all originals' directories, including vanished ones with error tolerance) or a picked directory, using size bucketing then content fingerprint comparison; same-size different-content decoys do not match. RELOC-3 UI 「重定位历史目录」 relocates all missing entries; 「重定位目录…」 scopes to the selected missing entry, otherwise all missing entries; updates list, count, selection and shows old → new path.

## How to get to it (user POV)

### Manage the media library (M1)

- Launch `ClipVault.exe` with no arguments: opens the 媒体库 view; left list, right detail form. `入库视频…` toolbar button: multi-select file picker → ingest (unscripted). `新建条目` toolbar button: opens the 新建条目 dialog (`ManualEntryDialog`, separate top-level window showing the same 19-field metadata form as the detail page inside a scrolling panel; Enter = 创建条目 unless the focused control is a multiline field such as 内容描述/磁力链接/备注/片段映射, Esc/取消 closes without creating, invalid fields keep the dialog open with the field named at the bottom); a blank title gets a placeholder title and the new entry starts `待关联` (unscripted). Drag a video onto the window, or click `打开视频` in the player: ingest and open (drag/picker unscripted; startup argument scripted).
- Select an entry: fields fill in; click `保存元数据` (or `Ctrl+S`), `关联本地文件…` (picks an original for the selected entry and backfills technical parameters; unscripted picker), `重新探测`, `在应用内播放`, `系统播放器打开`, `删除条目`. Filter bar 状态 includes `待关联`; 「更多筛选」 → 条目标记 filters 仅看无原片 / 仅看标题待补全 (see `features/search-relocation.md`). Toolbar `媒体库` / `播放器` switches views (`Ctrl+L` toggles); `播放器` opens the M0 playback surface.

### Search, filter, and relocate originals (M2)

- Launch `ClipVault.exe` (no args) → 媒体库 view; type in `关键词`, expand 「更多筛选」 for the structured fields/combos, click 「搜索」/「重置」; when results exceed a page click 「加载更多」.
- Move/rename originals on disk, click 「刷新」 (or restart) → entries show `丢失`; filter 状态=丢失 to list them. Click 「重定位历史目录」 or 「重定位目录…」 (folder picker; selected missing entry limits scope); selected missing entry relocation also shows old → new path in detail message.

## Driving it with control-clipvault

### Manage the media library (M1)

Preconditions: build the target (`dotnet build src/ClipVault.Win/ClipVault.Win.csproj -c Debug`), one test clip exists, no other `ClipVault.exe` is running, interactive desktop available.

- **Library self-test (isolated temporary DB):** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m1-library-h264 --scenario library --root .artifacts/verify-clipvault/roots/m1-verify` — expect `selftest: PASS`; report at `.artifacts/verify-clipvault/m1-library-h264/report.json` with `Metrics.selftest_mode == "library"`, schema tables, ingest technical summary, FTS text, and UI binding details; repeat with `testdata/clip_4k_hevc10.mp4`.
- **Packaged library self-test:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m1-library-dist --scenario library --root .artifacts/verify-clipvault/roots/m1-dist` — expect `selftest: PASS` and `e_sqlite3.dll` present in `dist/ClipVault/`.
- **GUI library capture:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m1/library-selected.png --settle 1.0` — launch with a root whose `data/library.db` has at least one entry (for example the root used by the M0 playback selftest, which ingests on open). Expect title `ClipVault · 媒体库与播放`, left entry list, right metadata form with fields, technical summary, path, fingerprint and timestamps; log contains `library ready: entries=N`.
- **Manual-entry and placeholder coverage:** the fast suite runs `tests/ClipVault.Tests/Integration/Library/PlaceholderEntryTests.cs` (sequential non-reused placeholder titles, `待关联` status, link/attach, garbled filename, backup round-trip), `LibraryWorkspaceTests.WorkspaceManualEntryWritesEveryDialogFieldInOneStep` and `LibraryMetadataTests.ManualCreationWritesEveryMetadataFieldAndRelationsInOneStep` (all 19 fields plus relations in a single creation) without launching the UI; the `library` window selftest additionally asserts `新建条目表单与详情页共用同一份元数据表单（全部字段可填）` (both forms wired to every entry of the field table). The dialog itself and the 关联本地文件… picker have no helper command; report them as unverified unless driven manually.
- **M0 playback regression:** run the default `selftest` after M1 changes.

### Search, filter, and relocate originals (M2)

Preconditions: build target, test clip exists, no other `ClipVault.exe` running, interactive desktop.

- **search-relocate self-test (isolated temporary DB and dirs):** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name search-relocate --scenario search-relocate --root .artifacts/verify-clipvault/roots/search-relocate-verify` — expect `selftest: PASS`; report `Metrics.selftest_mode == "search-relocate"`. Checks cover all filters, combined filters, pagination, FTS sync, UI filter bar invalid/reset, UI load more, missing-file marking, historical relocation with same-size decoy and missing-dir tolerance, wrong-dir no false match, UI selected-entry relocation, UI all-missing relocation, final missing-status filter.
- **Packaged search-relocate:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name search-relocate-dist --scenario search-relocate --root .artifacts/verify-clipvault/roots/search-relocate-dist`.
- **GUI filter bar capture:** `dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m2/library-filters.png --settle 1.0` — expect the `关键词` box with 搜索/重置, the collapsed 「更多筛选」 Expander (expanding it shows 编号/演员/导演/类别/时长≥/≤/分辨率/视频编码/音频编码/状态/条目标记; clicking the Expander is pointer-only), relocation buttons and count text `匹配 N 条 · 在线 A · 丢失 B · 待关联 C`.
- **Regressions:** run `--scenario library` and default `--selftest`; each expects `selftest: PASS`.

## Gotchas

### Manage the media library (M1)

- The media library self-test uses a temporary database under `data/selftest-library-<guid>/` and removes it; it never touches the real `data/library.db`. `capture` without a video logs `mpv initialized:` when the hidden player host initializes and `library ready:` when the library view is shown; the helper accepts either. Deleting an entry keeps the original video file; deleting the test's dummy renamed file is part of the status test.
- The native file-picker dialog window itself is not OS-automated; the test injects the selected path through `FakeLibraryWorkspaceUi.OnPickIngestFiles` (the `ILibraryWorkspaceUi.PickIngestFilesAsync` seam) / `PlayerFilePickerOverride` and drives the real handlers. Drag-drop checks `AllowDrop=True` and invokes the same `OnDrop` handler directly (WinUI cannot construct `DragEventArgs` in-process); Explorer-originated OLE drag is not simulated and no routed `DragOver`/`Drop` event with a real `IStorageFile` is raised.
- The real external-player check launches the system-associated player (on the reference machine `C:\applications\mpv\mpv.exe`), records PID/name/exe/title, then kills only that PID; it expects `metrics.external_player_process=mpv` and `external_player_cleaned=true`. Close any unrelated mpv windows before running so the recorded PID is unambiguous.
- Manual entries have no original file: their 编号 uniqueness and placeholder numbering live in the shared library DB, deleting a placeholder entry never recycles its placeholder number, and pending entries are not affected by refresh or relocation until a file is linked. The confirm dialog checks use `ConfirmDialog.OpenedHook` to read the message/button and click cancel or confirm on the real dialog window.

### Search, filter, and relocate originals (M2)

- search-relocate self-test creates its own temp entries including relocation fixtures with dummy files; it never touches the real `data/library.db`. Relocation uses the persisted `file_size` plus quick content fingerprint; dummy files must have distinct content at matching sizes to test decoys, and `FakeMediaInfo.Size` must be set to the real file length for candidate bucketing.
- UI folder picker uses `FakeLibraryWorkspaceUi.OnPickFolder` (the `ILibraryWorkspaceUi.PickFolderAsync` seam) in tests; the native folder dialog itself is not OS-automated. Empty query returns all entries; filtered counts show `匹配 X 条 · 在线 A · 丢失 B · 待关联 C`.
