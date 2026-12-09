# NEXUS Explorer

A premium native file explorer for Windows, built with WinUI 3 and the Windows App SDK.

**Status: Milestone 6 (installer).** Folders show what is actually on disk, files open with their
default app, listings update live, and files can be copied, moved, renamed, deleted (to the Recycle
Bin), created, cut/copied/pasted and dragged and dropped. The details pane previews images, text and
code, PDFs, audio and video, zip archives and folders; any tab can split into two panes. Search,
duplicate finder, storage analyzer and batch rename are in. NEXUS now ships as a normal Windows
installer with Start menu and desktop shortcuts and an entry in *Settings > Apps*.

## Install

Run `NexusExplorer-Setup-<version>-x64.exe` (build it with `./scripts/package.ps1`, see below).

- Installs for the current Windows account only, to `%LOCALAPPDATA%\Programs\NEXUS Explorer` by
  default. *Change folder...* picks another place (picking `D:\Apps` installs into
  `D:\Apps\NEXUS Explorer`). Choosing a new folder for an existing install moves it there.
  Program Files is refused, because updates run without administrator rights.
  No administrator rights, and nothing else to install first: .NET and the Windows App SDK are inside.
- Creates a Start menu shortcut, and a desktop shortcut unless you untick it.
- Shows up in *Settings > Apps > Installed apps*, where *Uninstall* removes it again.
- Running Setup again updates in place. Settings, favorites and history (in
  `%LOCALAPPDATA%\NexusExplorer`) are kept on update and on uninstall unless you ask to delete them.
- **Updates itself.** A few seconds after start, NEXUS checks the latest
  [GitHub release](https://github.com/chanphong7177-sudo/nexus-explorer/releases) (at most every 6
  hours). A newer version is downloaded in the background and checked against the SHA-256 in the
  release's `update.json`; when you close NEXUS it installs silently, and the next start runs the
  new version. *Settings > Updates* has the on/off switch, the current status and *Check now*. Dev
  builds and the portable zip never update themselves.
- The files are not code-signed yet, so Windows SmartScreen shows *Windows protected your PC* the
  first time. Click *More info*, then *Run anyway*.

![Home](docs/screenshots/01-home-dark.png)

## Requirements

| Tool | Version |
| --- | --- |
| Windows | 10 1809 (17763) or later, x64 |
| .NET SDK | 10.0.100 or later (`global.json` rolls forward to the latest feature band) |
| Visual Studio (optional) | 2022 17.14+ / 2026 with the *WinUI application development* workload |

No MSIX packaging or developer mode is needed: the app runs **unpackaged** with a self-contained
Windows App SDK runtime copied next to the exe.

## Build and run

```powershell
./scripts/build.ps1                 # Debug x64
./scripts/build.ps1 -Configuration Release
./scripts/run.ps1                   # build + launch
./scripts/run.ps1 -NoBuild          # launch last build
```

Or directly (the solution `NexusExplorer.slnx` builds both projects, x64 by default):

```powershell
dotnet build src/NexusExplorer/NexusExplorer.csproj -c Debug -p:Platform=x64
src/NexusExplorer/bin/x64/Debug/net10.0-windows10.0.19041.0/win-x64/NexusExplorer.exe
```

## Packages

Versions are pinned centrally in `Directory.Packages.props`.

| Package | Version | Use |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | 2.6.5 | WinUI 3, windowing, Mica |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.3231 | Windows SDK projections |
| CommunityToolkit.Mvvm | 8.4.2 | `[ObservableProperty]` partial properties, `[RelayCommand]` |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | Service container |
| Microsoft.Data.Sqlite | 10.0.15 | Favorites and recent locations |

## What works (real)

- **Window chrome**: custom title bar with tabs, Mica backdrop, drag region, native caption buttons.
- **Tabs**: new, close, close others, duplicate, reopen closed (stack), next/previous,
  per-tab history and view mode, session restored on next launch.
- **Navigation**: back / forward / up / refresh / home, clickable breadcrumb, sidebar selection synced
  to the current location.
- **Sidebar**: Workspace, Libraries (resolved via `SHGetKnownFolderPath`), and **real drives**
  detected through `DriveInfo` with label, free space and usage bar. Collapsible (`Ctrl+B`).
- **Views**: Grid, List, Details with sortable columns (name, date, type, size), multi-select,
  selection kept across view switches.
- **Filter**: live filter of the current folder (`Ctrl+F`).
- **Inspector**: single item, multi-selection summary, or current-location summary. Collapsible (`Ctrl+I`).
- **Home**: greeting, libraries, drives, favorites, recent locations.
- **Favorites and Recent**: stored in SQLite (`%LocalAppData%\NexusExplorer\nexus.db`); pin/unpin,
  remove from recent, clear recent.
- **Theme**: Dark (default), Light, System; 8 accent colors; saved in `settings.json`.
- **Context menus**: item, background, tab and sidebar menus.
- **Keyboard shortcuts**: see `F1` in the app or the table below.
- **Logging**: `%LocalAppData%\NexusExplorer\logs\`.

## Real browsing (Milestone 2)

- Folder listings come from the file system on a background thread (`PhysicalFolderContentProvider`).
  Only metadata is read, so OneDrive online-only files are not downloaded by browsing.
- **Open**: double-click or `Enter` opens folders in the tab and files with their default app
  (same shell path as Windows Explorer: associations, `.lnk` shortcuts, "Open with", UAC).
- **Live updates**: a `FileSystemWatcher` per tab; changes are coalesced (350 ms) into a silent
  reload that keeps the selection.
- **Hidden items**: hidden and system entries are skipped by default, like Explorer. Toggle with
  `Ctrl+H`, the settings panel, or the background context menu.
- **Show in Windows Explorer** on items, **Open in Windows Explorer** on the folder background.
- **Errors**: access denied, missing folders, disconnected drives and over-long paths show a clear
  message instead of an empty folder. Unreadable entries inside a folder are skipped and logged.
- Any folder (not just libraries and drives) can be pinned to Favorites and appears in Recent.

![Live folder view](docs/screenshots/m2-02-live-update.png)

## File operations (Milestone 3)

- Delete (and copy/move when *Use the Windows copy dialog* is on; see Transfer Center below) go through the Windows shell (`SHFileOperationW`) on a background STA
  thread, so you get **Explorer's own progress, replace/skip conflict and permission (UAC) dialogs**.
- **Delete** (`Del`) sends items to the **Recycle Bin**. **Delete permanently** (`Shift+Del`) always
  asks first; the confirmation focuses *Cancel*, so Enter or Space never confirms by accident.
- **Rename** (`F2`) selects the name without its extension and validates it (invalid characters,
  reserved names like `CON`, trailing dots or spaces, existing names) before touching the disk.
- **New folder** (`Ctrl+Shift+N`) and **New text document** (background menu) pick a unique name
  and open the rename box.
- **Cut / copy / paste** (`Ctrl+X` / `Ctrl+C` / `Ctrl+V`) use the Windows clipboard, so you can copy
  in NEXUS and paste in Explorer, and the other way around. Pasting a copy into the same folder
  creates `name - Copy`.
- **Drag and drop**: drag items onto a folder or onto the empty area of a list. Same rules as
  Explorer: same drive moves, other drive copies, `Shift` forces move, `Ctrl` forces copy.
  Drops from Explorer or the desktop are accepted too.
- After an operation the new or moved items are selected.

## Preview and dual pane (Milestone 4)

The design reference is the open-source [Files](https://files.community) app: a details and
preview pane on the right, thumbnails in grid view, and dual panes in one tab.

- **Details and preview pane** (`Ctrl+I`, `Alt+P`). Select one item to preview it:
  - **Images**: JPEG, PNG, GIF (animated), BMP, ICO, TIFF, SVG, and WebP/HEIC/AVIF when the Windows
    codec is installed. Big photos are decoded at pane size, not full resolution. Adds dimensions,
    date taken and camera to the properties.
  - **Text and code**: the first 192 KB / 1,500 lines, monospace, with encoding detection (UTF-8,
    UTF-8 BOM, UTF-16, Latin-1) and a language label. Binary files are detected and skipped.
  - **PDF**: rendered pages with previous/next buttons, using the Windows PDF engine.
  - **Audio and video**: inline player with compact controls; duration, resolution, artist and album
    in the properties. Auto-play is off by default (settings).
  - **Zip archives** (`.zip`, `.nupkg`, `.vsix`): the entry list, unpacked size and compression ratio,
    read without extracting.
  - **Folders**: the first 40 items and the item count.
  - **Everything else**: the Windows shell thumbnail when there is one (Office documents, PSD, ...).
  - Previews load 140 ms after the selection settles, run in the background, and are cancelled when
    the selection moves on, so arrowing through a folder stays fast. OneDrive online-only files are
    never downloaded for a preview.
- **Resizable pane**: drag its inner edge (260 to 720 px); the width is saved.
- **Thumbnails in grid view** for photos, videos, PDFs, presentations and album art, loaded as tiles
  scroll into view (4 at a time, cached). Toggle in settings.
- **Dual pane** (`Ctrl+Shift+D` or the toolbar button). The tab splits into two independent panes.
  The pane you click or focus is the *active* one (accent outline): the toolbar, address bar, search,
  status bar, sidebar and details pane follow it. `F6` switches panes. Drag the gap between them to
  resize. Context menu: *Open in other pane*, *Copy to "…"*, *Move to "…"*. Drag and drop between
  panes works too. Each tab remembers its second pane across restarts.

## Search, duplicates, storage and batch rename (Milestone 5)

- **Search** (`Ctrl+F`). Typing in the search box filters the folder on screen as before. Press
  **Enter** to search the folder and every subfolder. Results stream in while the search runs
  (capped at 10,000), open as a page with back/forward, and work like a folder: sort, preview,
  copy, delete, rename, *Open file location*. Filters can be combined with name words:

  | Filter | Examples |
  | --- | --- |
  | name words (all must match) | `invoice 2026`, `"annual report"`, `IMG_*.jpg`, `*.pdf` |
  | `ext:` / `type:` | `ext:pdf`, `ext:jpg,png` |
  | `kind:` | `kind:image`, `video`, `audio`, `document`, `spreadsheet`, `presentation`, `pdf`, `archive`, `code`, `text`, `app`, `folder`, `file` |
  | `size:` | `size:>10mb`, `size:<100kb`, `size:1mb..5mb`, `size:empty` |
  | `modified:` / `date:` | `modified:today`, `yesterday`, `thisweek`, `lastweek`, `thismonth`, `lastmonth`, `thisyear`, `lastyear`, `week` (past 7 days), `month`, `year`, `modified:>2026-01-01`, `modified:2026-03-01..2026-03-31` |
  | `created:` | same values as `modified:` |
  | `content:` | `content:"quarterly report"`: text inside TXT/code/RTF, PDF, Word, Excel, PowerPoint and OpenDocument files (0.9.0) |
  | `in:` / `folder:` | `in:reports` (a parent folder name or path part) |
  | `drive:` | `drive:D` |
  | `hidden:` | `hidden:yes` (hidden items only), `hidden:no` |
  | `attr:` | `attr:readonly`, `attr:compressed,-archive` |
  | bare size | `>500MB`, `<10kb` |

  Plain words work too (0.9.0): `PDFs this month`, `videos larger than 1GB`, `photos created last
  year`. They need a type word plus a date or size, so a name search such as `photos` is never
  reinterpreted; the page says how the words were read ("Showing PDFs modified this month").

  A filter that can't be read is shown as a warning under the title instead of being ignored
  silently. Hidden and system folders are skipped unless *Show hidden items* is on; junctions are
  never followed; OneDrive online-only files are matched by name but never downloaded.

## Search intelligence (0.9.0)

- **Filter chips** on every search page: location, type, size, modified, created, *Contains text*,
  hidden items. Each chip rewrites the query text, so the search box, history and saved searches
  always show exactly what ran. *Clear filters* keeps only the words.
- **Where to search.** The location chip lists the folders searched; add another folder, search a
  whole drive, one indexed location, or everything indexed. From Home (no folder on screen) Enter
  searches every indexed location.
- **Local search index** (Settings → *Search index and history*, or Command Center → *Manage
  search index*). Opt-in: only the folders and drives you add are indexed; Windows and program
  folders are refused. Indexing runs on one low-priority background thread, starts 15 s after
  launch, picks up changes through file system notifications plus a rescan, and can be paused,
  rebuilt per location or as a whole. Each location shows its state, item count and how many
  documents had their text read. Text extraction has size limits (text 32 MB, PDF/Office 200 MB,
  3,000 PDF pages, 2 million characters) and skips password-protected and online-only files.
  Unplugged drives keep their entries and come back when reconnected. The index is
  `%LocalAppData%\NexusExplorer\index.db`, separate from your settings, so deleting it only costs a
  re-index. Searches in indexed locations answer from the index; other folders are walked live,
  and the page says which (*From the index*, *Live scan*, *Index + live scan*). A content search in
  a location whose documents are still being read says how many are left.
- **History and saved searches.** The search box suggests saved searches, recent searches (last
  100, can be turned off and cleared) and filter keywords as you type. *Save search* keeps the
  words, filters and location; saved searches also appear in the Command Center.
- Nothing is uploaded and no AI service is used; everything works offline.
- **Find duplicates** (right-click a folder, or empty space, then *Find duplicates*). Files are
  compared by content in three passes: same size, then a hash of the first and last 64 KB, then a
  full SHA-256 for big files that still match. Most files are ruled out without being read. Groups
  are sorted by space you would get back. *Select copies* checks all but the newest, oldest or
  shortest-path copy; *Recycle* sends the checked copies to the Recycle Bin after a confirmation.
  It refuses to delete every copy of a file. Empty files and cloud placeholders are skipped.
- **Analyze storage** (same menus). Every item in the folder with its total size, a bar and its
  share, biggest first, filling in while folders are measured. Totals by file type on top.
  Double-click a folder to drill into it, or a file to open its folder with it selected. Sizes are
  file sizes, not space on disk; junctions are not followed, so nothing is counted twice.
- **Batch rename** (select items, right-click, *Batch rename…*). One dialog with a live preview of
  every new name:
  - New name template: `{name}`, `{n}` / `{n:000}` (counter), `{date}` / `{date:yyyy-MM-dd}`
    (date modified), `{ext}`, `{parent}`.
  - Find and replace (plain text or regular expression, match case), letter case, start number,
    and whether extensions change too.
  - Invalid names, reserved names, two items with the same new name and names already taken are
    shown per line, and *Rename* stays disabled until they are fixed.
  - Swaps and chains (`a→b`, `b→c`) work: items are moved to temporary names first. If any rename
    fails, everything already renamed is moved back.

## Transfer Center (0.9.0)

Copy and move (paste, drag and drop, *Copy/Move to other pane*) now run in NEXUS's own queue
instead of the Windows copy dialog. Open it from the copy icon in the title bar, the progress line
in the status bar, or `Ctrl+Shift+J`.

- **Queue**: transfers run one at a time by default (two jobs fighting over one disk are slower).
  Each job can be paused, resumed, cancelled, retried, run next, or started now beside the others.
- **Never a half file under the real name**: files are copied with `CopyFileEx` (Explorer's copy
  routine; attributes, timestamps, alternate data streams and the downloaded-from-internet mark are
  kept) to `name.nexuspart`, and renamed only when complete.
- **Conflicts are always asked**: *Replace* (the existing item goes to the **Recycle Bin**, only after
  the new copy is complete; if it can't be recycled, the existing item stays), *Rename incoming*
  ("report (2).docx"), or *Skip*. The dialog shows both items side by side and can check whether
  their contents are identical. "Do this for the other conflicts" and "Cancel the whole transfer"
  are there too. Folders merge; a file never replaces a folder.
- **Optional verification**: compare every copy with its original (SHA-256) before it gets its name.
- **Problems**:
  - destination full: the job pauses with a message; free space, then resume. The file is copied again.
  - drive unplugged or network share gone: the job stops as *Interrupted*; reconnect, then retry.
  - access denied or file in use: that item is listed, the rest continue. *Retry refused items
    with Windows* hands access-denied items to the Windows copy engine, which can ask for
    administrator permission.
- **Restarts**: the queue is saved in `nexus.db`. A transfer cut off by closing NEXUS (or a crash)
  shows as *Interrupted* next time; its partial file is deleted. *Retry* recognises files already
  finished (same size and date; for moves the content is compared before an original is deleted).
- **Moves** on the same drive are renames. Across drives, each original is deleted only after its
  copy is complete; folders are removed only when empty, so skipped items stay where they were.
- Junctions and symbolic links inside copied folders are not followed (they are listed instead).
- *Use the Windows copy dialog instead* (in the Transfer Center) brings back the old behaviour.

## History and undo (0.9.0)

Every copy, move, rename (single and batch), delete and new folder/file is recorded in `nexus.db`,
including those done from Cleanup and Duplicates, and kept between sessions (newest 500). Open the
list from the clock icon in the title bar or `Ctrl+Shift+H`; `Ctrl+Z` undoes the latest operation
that can still be undone. In a text box (address bar, search, rename), `Ctrl+Z` undoes typing as usual.

Undo is careful rather than complete:

| Operation | Undo |
| --- | --- |
| Copy | Each copy goes to the **Recycle Bin**, only if unchanged since (same size and date). A file the copy replaced comes back from the Recycle Bin. Folders it created are removed only when empty. |
| Move, rename | Items go back, only where their old place is free. Moves across drives go back through the Transfer Center. |
| Batch rename | Names go back all or nothing (swaps work). |
| Delete to the Recycle Bin | Items are restored from the Recycle Bin (like *Restore* in Explorer), unless something with the same name is there again. |
| New folder / new file | Removed only if still empty (the file goes to the Recycle Bin). |
| Permanent delete | Listed, but can't be undone. |

Nothing is ever overwritten or permanently deleted by an undo. Whatever was left alone is listed with
the reason, and the entry shows *Partly undone*.

## Clean up old files (0.8)

Right-click a folder or a drive (or empty space) and pick *Clean up old files*. The page lists four
kinds of suggestions, each with a count and size you can click to filter:

- **Junk files**: `.tmp` files, unfinished downloads (`.crdownload`, `.part`…), crash dumps,
  Office `~$` owner files, `Thumbs.db`, macOS `.DS_Store`. Junk younger than a day is left alone.
  The *Temp folder* button opens the same page for `%TEMP%`, where every file older than a day
  counts as junk.
- **Large and old** and **Not used in a long time**: files whose *last used* date is older than the
  chosen time (3 months to 5 years, default 1 year). Large means at least 100 MB (adjustable).
- **Empty folders**: folders with no files anywhere inside. Only the topmost one is listed. A folder
  holding a hidden file is not empty.

*Last used* is the newest of the modified and created dates, plus the last-opened (NTFS last
access) date when Windows records it and *Count opened date* is on. Windows often does not record
opened dates (the `NtfsDisableLastAccessUpdate` setting); the page reads that setting and says
which dates it used, because a file you only open and read can otherwise look unused.

What it never suggests: Windows, Program Files, ProgramData and AppData (on any drive), folders
that contain DLLs (installed apps and games), dot folders such as `.git`, `node_modules`, system
files, hidden files (unless *Show hidden items* is on), junctions, OneDrive online-only files, and
known folders such as Documents.

Removal: check items (or *Select → Everything in this list*) and press *Recycle*. Everything goes to
the Recycle Bin after a confirmation; nothing is deleted permanently. Each item is checked again
first, and a file that changed since the scan (or an "empty" folder that now holds files) is left
alone. On removable and network drives, which have no Recycle Bin, the page only lists suggestions.
Each kind lists at most its 10,000 largest items; the totals count everything.

## Packaging and installer (Milestone 6)

```powershell
./scripts/package.ps1                  # full build: app publish, uninstaller, payload, setup
./scripts/package.ps1 -SkipAppPublish  # reuse the last app publish (when only the setup changed)
./scripts/package.ps1 -Publish -Notes "What changed"   # also create GitHub release v<version>
```

To ship an update: raise `<Version>` in `Directory.Build.props`, commit, `git push`, then run
`package.ps1 -Publish`. It refuses to publish uncommitted or unpushed code or a version that is
already released, and needs the GitHub CLI signed in (`gh auth login`). The repository is
`<NexusUpdateRepository>` in `Directory.Build.props`; an empty value turns updates off.

Output in `artifacts/package/<version>/`:

| File | What it is |
| --- | --- |
| `NexusExplorer-Setup-<version>-x64.exe` | The installer (about 160 MB: the app, .NET and the Windows App SDK) |
| `NexusExplorer-<version>-x64-portable.zip` | Portable build: unzip anywhere and run `NexusExplorer.exe` |
| `SHA256SUMS.txt` | Checksums of both |
| `update.json` | Version, download URL, size and SHA-256 of the installer, read by installed copies |

How it fits together:

1. The app is published self-contained (`dotnet publish -r win-x64 --self-contained`). A target in
   `NexusExplorer.csproj` copies the compiled XAML (`*.xbf`) and `NexusExplorer.pri` into the
   publish folder. Unpackaged WinUI publish leaves them out, and without them the app crashes at start.
2. `src/NexusExplorer.Setup` is published once without a payload and copied into the app folder as
   `Uninstall.exe`.
3. The app folder is zipped, and the setup project is published again with the zip embedded
   (`-p:NexusPayloadZip=...`). With a payload the exe installs; without one it uninstalls.

The setup has no WinForms or WPF. Its windows are the standard Windows *Task Dialog* (the same
dialogs Windows itself uses), called directly, and shortcuts are made through the shell's
`IShellLink`. It uses no NuGet packages.

Install steps, in order: unpack into a sibling folder (`NEXUS Explorer.new-xxxx`), then swap it in
for the old folder, then create shortcuts and the *Installed apps* entry. If unpacking fails or you
press *Cancel*, the old version is left as it was. Setup refuses to install into a drive root, a
Windows or user folder, or a folder that already has other files in it, and stops if NEXUS is open.

Command line (for scripts and package managers):

| Command | Does |
| --- | --- |
| `Setup.exe /quiet` | Install with no window |
| `Setup.exe /quiet /launch` | Install silently, then open the app |
| `Setup.exe /nodesktop` | No desktop shortcut |
| `Setup.exe /dir="D:\Apps\NEXUS Explorer"` | Install somewhere else (an empty or earlier NEXUS folder; not Program Files) |
| `Setup.exe /quiet /waitpid=1234` | Wait for process 1234 to exit first (how the app runs its own update) |
| `Uninstall.exe` | Remove, with a confirmation window |
| `Uninstall.exe /quiet` | Remove silently, keep settings |
| `Uninstall.exe /quiet /purge` | Remove silently, also delete settings, favorites and history |
| `/log="C:\temp\setup.log"` | Log file (default `%TEMP%\NexusExplorer-Setup.log`) |

Exit codes: `0` done, `1` failed, `2` cancelled, `3` NEXUS is open, `87` bad arguments.

Not done yet: code signing, MSIX / Microsoft Store packaging, and ARM64 packages (the projects build
for ARM64 but the installer has only been produced and tested for x64).

## Placeholders

Nothing is shown as "coming later" in this milestone.

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| New tab / close tab / reopen | `Ctrl+T` / `Ctrl+W`, `Ctrl+F4` / `Ctrl+Shift+T` |
| Next / previous tab | `Ctrl+Tab`, `Ctrl+PgDn` / `Ctrl+Shift+Tab`, `Ctrl+PgUp` |
| Back / forward / up / home | `Alt+Left` / `Alt+Right` / `Alt+Up` / `Alt+Home` |
| Refresh | `F5`, `Ctrl+R` |
| Filter | `Ctrl+F`, `Ctrl+E` |
| Grid / list / details | `Ctrl+Shift+1` / `2` / `3` |
| Toggle sidebar / details and preview | `Ctrl+B` / `Ctrl+I`, `Alt+P` |
| Dual pane on / off, switch pane | `Ctrl+Shift+D`, `F6` |
| Toggle light/dark | `Ctrl+Shift+L` |
| Show / hide hidden items | `Ctrl+H` |
| Open selection / go back | `Enter` / `Backspace` |
| Cut / copy / paste | `Ctrl+X` / `Ctrl+C` / `Ctrl+V` |
| Rename | `F2` |
| Delete to Recycle Bin / delete permanently | `Del` / `Shift+Del` (asks first) |
| New folder | `Ctrl+Shift+N` |
| Transfer Center | `Ctrl+Shift+J` |
| Undo the last file operation (outside text boxes) | `Ctrl+Z` |
| History | `Ctrl+Shift+H` |
| Shortcuts help | `F1`, `Ctrl+/` |

## Layout

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
