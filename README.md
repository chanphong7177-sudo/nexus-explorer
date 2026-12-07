# NEXUS Explorer

A premium native file explorer for Windows, built with WinUI 3 and the Windows App SDK.

**Status: Milestone 1 (application shell).** The shell, navigation model, tabs, theming, inspector,
shortcuts and persistence are real. Folder *contents* are **sample data** until Milestone 2 — every
sample item is badged `SAMPLE DATA` in the UI, and no filesystem write operation exists yet.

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

## Placeholders (disabled and labelled in the UI)

| Feature | Milestone |
| --- | --- |
| Real folder listing, opening files | M2 |
| Cut / copy / paste / rename / delete, new folder, drag and drop | M3 |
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
| Open selection / go back | `Enter` / `Backspace` |
| Shortcuts help | `F1`, `Ctrl+/` |

## Layout

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
