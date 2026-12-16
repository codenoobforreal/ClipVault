# Manage the media library (M1)

ClipVault keeps entries in `data/library.db` (SQLite, WAL, FTS5) under the writable root. Opening a video ingests it automatically: FFprobe fills technical parameters, a content fingerprint identifies the original file, and an existing entry is reused instead of duplicated. The user edits 编号、标题、演员、导演、类别 in the detail pane, re-probes, opens the original in-app or in the system default player, or deletes the entry without deleting the original file.

## Sub-features

- LIB-1 SQLite schema creation (`entries`, `people`, `categories`, `entry_people`, `entry_categories`, `entries_fts`), WAL, foreign keys, `user_version=1`.
- LIB-2 Ingest with FFprobe backfill and content fingerprint; repeated ingest reuses the same entry; renamed original with the same fingerprint reuses the entry and updates its path.
- LIB-3 Metadata edit (编号/标题/演员/导演/类别), trimming and dedupe, unique non-empty 编号, FTS5 sync, orphan cleanup.
- LIB-4 Delete entry cascade (links, orphan people/categories, FTS row) while keeping the original file on disk.
- LIB-5 File status online/missing refresh; re-probe updates technical parameters.
- LIB-6 Media library view: entry list, auto-selected detail form, save, open in-app player, open with system default player (Shell boundary), view switching between library and player.
- LIB-7 Picker handlers (`PickAndIngestAsync` / `PickAndOpenAsync`) with injectable selection sources, real routed drag-drop events using a real `IStorageFile`, real `ConfirmDialog` window cancel/confirm clicks, and a real external player process launch (`mpv.exe`) verified and cleaned up.

## How to get to it (user POV)

- Launch `ClipVault.exe` with no arguments: opens the 媒体库 view; left list, right detail form.
- `入库视频…` toolbar button: multi-select file picker → ingest (unscripted).
- Drag a video onto the window, or click `打开视频` in the player: ingest and open (drag/picker unscripted; startup argument scripted).
- Select an entry: fields fill in; click `保存元数据`, `重新探测`, `在应用内播放`, `系统播放器打开`, `删除条目`.
- Toolbar `媒体库` / `播放器` switches views; `播放器` opens the M0 playback surface.

## Driving it with control-clipvault

Preconditions: build the target (`dotnet build src/ClipVault/ClipVault.csproj -c Debug`), one test clip exists, no other `ClipVault.exe` is running, interactive desktop available.

- **Library self-test (isolated temporary DB):**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --video testdata/clip_4k_h264.mp4 --name m1-library-h264 --scenario library --root .artifacts/verify-clipvault/roots/m1-verify
  ```
  Expect `selftest: PASS checks=23/23`; report at `.artifacts/verify-clipvault/m1-library-h264/report.json` with `Metrics.selftest_mode == "library"`, schema tables, ingest technical summary, FTS text, and UI binding details. Repeat with `testdata/clip_4k_hevc10.mp4`.
- **Packaged library self-test:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- selftest --target dist --video testdata/clip_4k_h264.mp4 --name m1-library-dist --scenario library --root .artifacts/verify-clipvault/roots/m1-dist
  ```
  Expect `checks=23/23` and `e_sqlite3.dll` present in `dist/ClipVault/`.
- **GUI library capture:**
  ```
  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- capture --root .artifacts/verify-clipvault/roots/m1-dev --out .artifacts/verify-clipvault/m1/library-selected.png --settle 1.0
  ```
  Launch with a root whose `data/library.db` has at least one entry (for example the root used by the M0 playback selftest, which ingests on open). Expect title `ClipVault · 媒体库与播放`, left entry list, right metadata form with fields, technical summary, path, fingerprint and timestamps; log contains `library ready: entries=N`.
- **M0 playback regression:** run the default `selftest` (20/20) after M1 changes.

## Gotchas

- The media library self-test uses a temporary database under `data/selftest-library-<guid>/` and removes it; it never touches the real `data/library.db`.
- `capture` without a video logs `mpv initialized:` when the hidden player host initializes and `library ready:` when the library view is shown; the helper accepts either.
- Deleting an entry keeps the original video file; deleting the test's dummy renamed file is part of the status test.
- The native file-picker dialog window itself is not OS-automated; the test injects the selected path through `FakeLibraryWorkspaceUi.OnPickIngestFiles` (the `ILibraryWorkspaceUi.PickIngestFilesAsync` seam) / `PlayerFilePickerOverride` and drives the real handlers. Drag-drop raises real `DragOver`/`Drop` routed events on the window with a real `IStorageFile`; Explorer-originated OLE drag is not simulated.
- The real external-player check launches the system-associated player (on the reference machine `C://applications//mpv//mpv.exe`), records PID/name/exe/title, then kills only that PID. It expects `metrics.external_player_process=mpv` and `external_player_cleaned=true`. Close any unrelated mpv windows before running so the recorded PID is unambiguous.
- The confirm dialog checks use `ConfirmDialog.OpenedHook` to read the message/button and click cancel or confirm on the real dialog window.
