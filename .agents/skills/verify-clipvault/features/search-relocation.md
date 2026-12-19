# Search, filter, and relocate originals (M2)

The media library combines full-text keyword search with structured filters (code, actor, director, category, duration range, resolution tier, video/audio codec, online/missing/pending status, entry flag), paginates results, and refreshes file status. When originals are moved or renamed, entries become missing (`丢失`); relocation scans historical media directories or a chosen directory, pre-filters by file size, and matches content fingerprints before rebinding the path.

## Sub-features

- SEARCH-1 Keyword search via FTS5 with LIKE fallback for CJK substrings/people/categories, escaping `%`, `_`, `\`.
- SEARCH-2 Structured filters: code, actor, director, category, min/max duration, resolution (4K/1080p+/720p+/SD), video codec, audio codec (incl. none), file status (在线/丢失/待关联), entry flag (仅看无原片 / 仅看标题待补全); combinable with AND.
- SEARCH-3 Pagination (`limit`/`offset`) with total, online, missing and pending counts; UI page size 200 and 「加载更多」.
- SEARCH-4 UI filter bar: keyword row (`关键词` + 搜索/重置) plus collapsible 「更多筛选」 (编号/演员/导演/类别/时长≥/≤/分辨率/视频编码/音频编码/状态/条目标记); apply, empty-result hint, invalid duration rejection, reset. FTS row stays in sync after metadata edits.
- RELOC-1 Startup/refresh marks inaccessible originals missing; status filter reflects it.
- RELOC-2 Relocate from historical directories (all originals' directories, including vanished ones with error tolerance) or a picked directory, using size bucketing then content fingerprint comparison; same-size different-content decoys do not match.
- RELOC-3 UI 「重定位历史目录」 relocates all missing entries; 「重定位目录…」 scopes to the selected missing entry, otherwise all missing entries; updates list, count, selection and shows old → new path.

## How to get to it (user POV)

- Launch `ClipVault.exe` (no args) → 媒体库 view; type in `关键词`, expand 「更多筛选」 for the structured fields/combos, click 「搜索」/「重置」; when results exceed a page click 「加载更多」.
- Move/rename originals on disk, click 「刷新」 (or restart) → entries show `丢失`; filter 状态=丢失 to list them.
- Click 「重定位历史目录」 or 「重定位目录…」 (folder picker; selected missing entry limits scope). Selected missing entry relocation also shows old → new path in detail message.

## Driving it with control-clipvault

Preconditions: build target, test clip exists, no other `ClipVault.exe` running, interactive desktop.

- **M2 self-test (isolated temporary DB and dirs):**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m2-search-reloc --scenario m2 --root .artifacts/verify-clipvault/roots/m2-verify
  ```
  Expect `selftest: PASS`; report `Metrics.selftest_mode == "m2"`. Checks cover all filters, combined filters, pagination, FTS sync, UI filter bar invalid/reset, UI load more, missing-file marking, historical relocation with same-size decoy and missing-dir tolerance, wrong-dir no false match, UI selected-entry relocation, UI all-missing relocation, final missing-status filter.
- **Packaged M2:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m2-dist --scenario m2 --root .artifacts/verify-clipvault/roots/m2-dist
  ```
- **GUI filter bar capture:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m2/library-filters.png --settle 1.0
  ```
  Expect the `关键词` box with 搜索/重置, the collapsed 「更多筛选」 Expander (expanding it shows 编号/演员/导演/类别/时长≥/≤/分辨率/视频编码/音频编码/状态/条目标记; clicking the Expander is pointer-only), relocation buttons and count text `匹配 N 条 · 在线 A · 丢失 B · 待关联 C`.
- **Regressions:** run `--scenario library` and default `--selftest`; each expects `selftest: PASS`.

## Gotchas

- M2 self-test creates its own temp entries including relocation fixtures with dummy files; it never touches the real `data/library.db`.
- Relocation uses the persisted `file_size` plus quick content fingerprint; dummy files must have distinct content at matching sizes to test decoys, and `FakeMediaInfo.Size` must be set to the real file length for candidate bucketing.
- UI folder picker uses `FakeLibraryWorkspaceUi.OnPickFolder` (the `ILibraryWorkspaceUi.PickFolderAsync` seam) in tests; the native folder dialog itself is not OS-automated.
- Empty query returns all entries; filtered counts show `匹配 X 条 · 在线 A · 丢失 B · 待关联 C`.
