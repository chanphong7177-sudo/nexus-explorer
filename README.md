# NEXUS Explorer

A premium native file explorer for Windows, built with WinUI 3 and the Windows App SDK.

**Status: Milestone 3 (file operations).** Folders show what is actually on disk, files open with
their default app, listings update live, and files can be copied, moved, renamed, deleted (to the
Recycle Bin), created, cut/copied/pasted (interoperable with Windows Explorer) and dragged and dropped.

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

Or directly:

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

![Real Documents folder](docs/screenshots/m2-01-documents-real.png)

## File operations (Milestone 3)

- Copy, move and delete go through the Windows shell (`SHFileOperationW`) on a background STA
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

## Placeholders (disabled and labelled in the UI)

| Feature | Milestone |
| --- | --- |
| Rich preview, dual pane | M4 |
| Advanced search | M5 |

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| New tab / close tab / reopen | `Ctrl+T` / `Ctrl+W`, `Ctrl+F4` / `Ctrl+Shift+T` |
| Next / previous tab | `Ctrl+Tab`, `Ctrl+PgDn` / `Ctrl+Shift+Tab`, `Ctrl+PgUp` |
| Back / forward / up / home | `Alt+Left` / `Alt+Right` / `Alt+Up` / `Alt+Home` |
| Refresh | `F5`, `Ctrl+R` |
| Filter | `Ctrl+F`, `Ctrl+E` |
| Grid / list / details | `Ctrl+Shift+1` / `2` / `3` |
| Toggle sidebar / inspector | `Ctrl+B` / `Ctrl+I`, `Alt+P` |
| Toggle light/dark | `Ctrl+Shift+L` |
| Show / hide hidden items | `Ctrl+H` |
| Open selection / go back | `Enter` / `Backspace` |
| Cut / copy / paste | `Ctrl+X` / `Ctrl+C` / `Ctrl+V` |
| Rename | `F2` |
| Delete to Recycle Bin / delete permanently | `Del` / `Shift+Del` (asks first) |
| New folder | `Ctrl+Shift+N` |
| Shortcuts help | `F1`, `Ctrl+/` |

## Layout

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
