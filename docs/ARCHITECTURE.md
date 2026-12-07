# NEXUS Explorer — Architecture (Milestone 2)

## Repository

```
Better explorer/
├─ global.json                 .NET SDK pin (10.0.100, roll forward latestFeature)
├─ Directory.Build.props       x64 default platform, nullable, LangVersion preview, version
├─ Directory.Packages.props    central package versions
├─ .editorconfig / .gitignore
├─ NexusExplorer.slnx
├─ scripts/build.ps1, run.ps1
├─ docs/ARCHITECTURE.md, screenshots/
└─ src/NexusExplorer/
   ├─ App.xaml(.cs)            DI container, startup, global exception handling
   ├─ MainWindow.xaml(.cs)     title bar + tabs, toolbar, body, status bar
   ├─ Models/                  plain records and enums (no UI types)
   ├─ Services/                settings, theme, shortcuts, logging, notifications
   │  ├─ Navigation/           Location resolution, breadcrumb, history
   │  ├─ FileSystem/           drives, folder content providers, M3 operation contract
   │  ├─ Data/                 SQLite metadata store (favorites, recent)
   │  └─ Platform/             Win32 interop (known folders)
   ├─ ViewModels/              MVVM state + commands (CommunityToolkit.Mvvm)
   ├─ Views/                   UserControls: sidebar, browser, inspector, home, shortcuts
   ├─ Helpers/                 x:Bind functions, formatting, colours, animations
   └─ Resources/               Colors / Typography / Controls dictionaries
```

## Layers

```
Views (XAML, code-behind only for UI plumbing)
  │ x:Bind
ViewModels ── MainViewModel ─┬─ FileBrowserViewModel (one per tab)
                             ├─ NavigationViewModel (sidebar)
                             ├─ InspectorViewModel
                             └─ HomeViewModel
  │ constructor injection
Services ── INavigationService, IFileSystemService, IMetadataStore, ISettingsService,
            IThemeService, IShortcutService, INotificationService, IAppLogger
  │
Platform ── DriveInfo, SHGetKnownFolderPath, SQLite, %LocalAppData%\NexusExplorer
```

- **Location** is the single navigation currency: `record Location(Key, Kind, Title, Glyph, Path)`.
  Virtual pages use `nexus:` keys (`nexus:home`, `nexus:thispc`, `nexus:recent`, `nexus:favorites`);
  physical locations use their path. `NavigationService.TryResolve` turns either into a `Location`.
- **Tabs** are `FileBrowserViewModel` instances created through a `Func<FileBrowserViewModel>` factory.
  Each owns its history, view mode, sort, filter and selection. `MainViewModel` owns the tab list,
  the closed-tab stack and session save/restore (`AppSettings.Tabs`).
- **Folder contents** come from `IFolderContentProvider`. The app registers
  `PhysicalFolderContentProvider`: enumeration on the thread pool, hidden/system filtering from
  `AppSettings.ShowHiddenItems`, a strict probe so "access denied" on the folder itself is an error
  rather than an empty list, and per-entry failures skipped and logged.
- **Opening** goes through `IFileSystemService.OpenFileAsync` (`ShellExecuteEx` via
  `UseShellExecute = true`) and `RevealInExplorerAsync` (`explorer.exe /select,`).
- **Live updates**: each `FileBrowserViewModel` owns one `FileSystemWatcher` for the folder on
  screen. Events restart a 350 ms `DispatcherQueueTimer`; the tick runs a silent reload (no
  spinner, no history, selection kept by path). Closing a tab disposes its watcher.
- **File operations** (`IFileOperationService`) are an interface only. It is not registered, so
  nothing can call it by accident. The UI shows those commands disabled with "Milestone 3".
- **Planned features** are listed once in `FeatureCatalog`; disabled menu items and
  "coming later" notifications read their milestone from there.

## Persistence

| Data | Where | Format |
| --- | --- | --- |
| Theme, accent, view mode, layout, window size, open tabs | `%LocalAppData%\NexusExplorer\settings.json` | JSON, atomic write (temp file + replace) |
| Favorites, recent locations | `%LocalAppData%\NexusExplorer\nexus.db` | SQLite, WAL, migrations via `PRAGMA user_version` |
| Logs | `%LocalAppData%\NexusExplorer\logs\nexus-YYYYMMDD.log` | text |

Every location on disk (`Location.IsPhysical`) is recorded in Recent and can be pinned; app pages are not.

## Theming

`Resources/Colors.xaml` defines `Nexus*Brush` keys in `ThemeDictionaries` (Default = dark, Light,
HighContrast). `ThemeService` sets `ElementTheme` on the window root, updates caption button colours,
and applies the accent by mutating the shared accent brushes and `SystemAccentColor*` resources,
then re-applies the theme so built-in WinUI controls pick it up.

## Extension points for later milestones

| Milestone | Hook |
| --- | --- |
| M3 file operations | implement and register `IFileOperationService`; enable menu items keyed by `FeatureCatalog` |
| M4 preview / dual pane | `InspectorViewModel` preview slot; `MainViewModel` can host a second `FileBrowserViewModel` |
| M5 search | `IMetadataStore` migrations (index tables) |
| M6 | settings model and shortcut registry are data-driven |
