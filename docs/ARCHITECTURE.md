# NEXUS Explorer — Architecture (Milestone 6)

## Repository

```
Better explorer/
├─ global.json                 .NET SDK pin (10.0.100, roll forward latestFeature)
├─ Directory.Build.props       x64 default platform, nullable, LangVersion preview, version
├─ Directory.Packages.props    central package versions
├─ .editorconfig / .gitignore
├─ NexusExplorer.slnx
├─ scripts/build.ps1, run.ps1, package.ps1
├─ docs/ARCHITECTURE.md, screenshots/
├─ src/NexusExplorer.Setup/    installer and uninstaller (one exe, see "Packaging")
│  ├─ Program.cs, InstallFlow.cs, UninstallFlow.cs
│  ├─ Core/                    Installer, Uninstaller, SafePaths, FolderRemover, registry entry, options
│  ├─ Native/                  Task Dialog, IShellLink (source-generated COM) and Win32 imports
│  └─ Ui/                      Dialogs: plain pages and a progress page that runs work on a background thread
└─ src/NexusExplorer/
   ├─ App.xaml(.cs)            DI container, startup, global exception handling
   ├─ MainWindow.xaml(.cs)     title bar + tabs, toolbar, body, status bar
   ├─ Models/                  plain records and enums (no UI types)
   ├─ Services/                settings, theme, shortcuts, logging, notifications
   │  ├─ Navigation/           Location resolution, breadcrumb, history
   │  ├─ FileSystem/           drives, folder contents, shell file operations, clipboard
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
ViewModels ── MainViewModel ─┬─ FileBrowserViewModel (one per tab, plus an optional second pane)
                             ├─ NavigationViewModel (sidebar)
                             ├─ InspectorViewModel
                             └─ HomeViewModel
  │ constructor injection
Services ── INavigationService, IFileSystemService, IMetadataStore, ISettingsService,
            IThemeService, IShortcutService, INotificationService, IAppLogger,
            ISearchService, IDuplicateFinder, IStorageAnalyzer,
            IFileOperationService, IFileClipboardService, IThumbnailService, IPreviewService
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
- **File operations** (`IFileOperationService`) are implemented by `ShellFileOperationService`.
  Copy, move, delete and rename call `SHFileOperationW` on a dedicated STA thread with the main
  window as owner, so Windows shows its own progress, conflict and UAC dialogs and the UI thread
  stays free. Delete uses `FOF_ALLOWUNDO` (Recycle Bin) unless the user chose *Delete permanently*,
  which the view confirms first (focus on *Cancel*, one delete at a time, key repeat ignored).
  A same-folder copy adds `FOF_RENAMEONCOLLISION` (`name - Copy`). Moving a folder into itself and
  no-op moves are rejected before the shell is called. New folder / new file use .NET APIs with an
  existence check. Results come back as `FileOperationResult` (`Succeeded`, `Error`, `Cancelled`,
  `AffectedPaths`); the view model reloads at once and selects `AffectedPaths`.
- **Clipboard** (`IFileClipboardService`) uses the WinRT `DataPackage` with storage items and
  `RequestedOperation` Move/Copy, which Windows exposes as `CF_HDROP` + `Preferred DropEffect`.
  That is the format Explorer reads and writes, so cut/copy/paste works across both apps.
- **Drag and drop**: the lists set `CanDragItems` and provide storage items plus a private
  `NexusExplorer.Paths` text format (fast path inside the app). Folder item templates and the list
  background are drop targets. The operation follows Explorer (same drive moves, other drive
  copies, Shift/Ctrl override); drops onto the item itself or its own folder are refused.
- **Dual pane**: a tab is a `FileBrowserViewModel`; in dual-pane mode it owns a second one in
  `SecondaryPane` (created, disposed and persisted by `MainViewModel`, saved as
  `TabItem.SecondaryLocationKey`). `MainViewModel.ActivePane` is the pane the toolbar, status bar,
  sidebar sync, inspector and shortcuts act on; a `FileBrowserView` calls `ActivatePane` on pointer
  press or focus. `OtherPane` and `OpenInOtherPane` back the "to other pane" commands, which run the
  transfer on the destination pane so the new items are selected there.
- **Previews**: `IPreviewService` turns a `FileItem` into a `PreviewContent` subtype (`ImagePreview`,
  `TextPreview`, `PdfPreview`, `MediaPreview`, `ArchivePreview`, `FolderPreview`, `ThumbnailPreview`,
  `NoPreview`) plus extra metadata rows. `InspectorViewModel` debounces (140 ms), cancels stale
  requests and keeps the preview across live reloads when path, size and date are unchanged.
  `InspectorView` shows one host per subtype and owns the `MediaPlayerElement` (created per preview,
  stopped and released on change so files are not left locked). PDFs use `Windows.Data.Pdf`.
- **Thumbnails**: `IThumbnailService` wraps `StorageFile.GetThumbnailAsync` (shell thumbnail cache),
  4 concurrent requests, an LRU of 600 images keyed by path + modified time + size. Generic type
  icons are discarded so the app's own glyphs are used. Grid view asks for thumbnails from
  `ContainerContentChanging`, so only realized tiles load.
- **Planned features** are listed once in `FeatureCatalog`; disabled menu items and
  "coming later" notifications read their milestone from there.

## Persistence

| Data | Where | Format |
| --- | --- | --- |
| Theme, accent, view mode, layout (pane widths, dual-pane split), window size, open tabs and their second panes | `%LocalAppData%\NexusExplorer\settings.json` | JSON, atomic write (temp file + replace) |
| Favorites, recent locations | `%LocalAppData%\NexusExplorer\nexus.db` | SQLite, WAL, migrations via `PRAGMA user_version` |
| Logs | `%LocalAppData%\NexusExplorer\logs\nexus-YYYYMMDD.log` | text |

Every location on disk (`Location.IsPhysical`) is recorded in Recent and can be pinned; app pages are not.

## Theming

`Resources/Colors.xaml` defines `Nexus*Brush` keys in `ThemeDictionaries` (Default = dark, Light,
HighContrast). `ThemeService` sets `ElementTheme` on the window root, updates caption button colours,
and applies the accent by mutating the shared accent brushes and `SystemAccentColor*` resources,
then re-applies the theme so built-in WinUI controls pick it up.

## Tool pages (Milestone 5)

Search, duplicate finder and storage analyzer are *locations*, not dialogs, so they get tabs,
history, breadcrumbs and session restore for free.

- `Location` kinds `Search`, `Duplicates`, `Storage`, keys `nexus:search?in=<folder>&q=<text>`,
  `nexus:duplicates?in=<folder>`, `nexus:storage?in=<folder>`. `Path` is the folder the tool works
  on, so *Up* goes back to it. `IsToolPage` marks them; they are virtual (not pinned, not watched).
- `Services/Search`:
  - `SearchQuery` parses the search text into name patterns and filters, with warnings for
    anything it cannot read. `MatchesEntry` is span-based so the walk does not allocate per file.
  - `SearchService` walks with `FileSystemEnumerable` on a worker thread and hands matches over in
    batches (200 items or 250 ms). `FileBrowserViewModel.RunSearchAsync` queues them and drains on
    the UI thread, one drain pending at a time, then sorts once at the end.
  - `DuplicateFinder`: size buckets, edge hash, full SHA-256; two readers at a time.
  - `StorageAnalyzer`: one recursive walk per child folder (4 in parallel), totals per category.
- `Services/FileSystem/BatchRenamer` plans (pure, checked) and applies renames in two phases with
  rollback. `BatchRenameViewModel` rebuilds the plan on every option change, so the preview is
  exactly what will run.
- View models: `DuplicatesViewModel`, `StorageViewModel` (owned by the pane's
  `FileBrowserViewModel` while the page is open, cancelled when it navigates away).
  `FileBrowserView` shows the item list, the duplicates panel or the storage panel by page kind.
- Cleanup page (0.8): `Location` kind `Cleanup`, key `nexus:cleanup?in=<folder>`.
  `Services/Search/CleanupScanner` walks the folder once (single thread, post-order so empty
  folders are known bottom-up), classifies each file as junk, large-and-old or unused (first match
  wins), and keeps the 10,000 largest per kind in a min-heap while counting everything. It reads
  `NtfsDisableLastAccessUpdate` once to decide whether last-access times can be trusted.
  `CleanupViewModel` owns the options (saved in `settings.json`: `cleanupUnusedDays`,
  `cleanupLargeFileMegabytes`, `cleanupUseLastAccess`), the filter tiles and removal, which re-checks
  each item (unchanged size and modified time, folder still empty) and sends it to the Recycle Bin
  through `IFileOperationService`.

## Packaging (Milestone 6)

- `scripts/package.ps1` publishes the app self-contained, publishes `NexusExplorer.Setup` without a
  payload as `Uninstall.exe` into the app folder, zips the folder, then publishes the setup again
  with the zip as an embedded resource. Version comes from `Directory.Build.props` for every project.
- `NexusExplorer.csproj` has a `NexusCopyXamlToPublish` target. Unpackaged WinUI publish does not
  copy `*.xbf` and `NexusExplorer.pri`; without them `InitializeComponent` throws
  `XamlParseException` at start.
- The setup is a single self-contained exe with no UI framework: `Ui/Dialogs` wraps
  `TaskDialogIndirect` (comctl32 v6 via `app.manifest`, structs packed to 1 byte as in
  `commctrl.h`). The progress page starts the work on `TDN_CREATED`, reads the latest progress on
  `TDN_TIMER`, and vetoes Cancel/close while work runs (it cancels the token instead and closes
  when the work ends), so the window never freezes and never closes mid-swap.
- Install = unpack to `<dir>.new-xxxx`, check the app exe is there, rename `<dir>` to
  `<dir>.old-xxxx`, rename the new folder into place, delete the old one. Any failure before the
  last rename puts the old folder back. Leftover `.new-*` / `.old-*` folders are removed on the next run.
- `SafePaths.EnsureSafeAppDirectory` guards every folder the setup replaces or deletes: no drive
  roots, no known Windows or user folders, and the folder must be empty or contain `NexusExplorer.exe`.
  `FolderRemover` deletes file by file, removes junctions as links without entering them, and
  uses non-recursive folder deletes.
- `Uninstall.exe` cannot delete itself, so it copies itself to `%TEMP%` and the copy does the work
  (`/relocated`). In `/quiet` mode the original waits for the copy and returns its exit code. A
  hidden `cmd` deletes the temporary copy (and the original `Uninstall.exe` if it was still held)
  a few seconds later, but only once the app itself is gone.
- Per-user entry: `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\NexusExplorer`
  (`UninstallString`, `QuietUninstallString`, `DisplayIcon`, `EstimatedSize`, and
  `NexusDesktopShortcut` so an update keeps the user's shortcut choice).

## Updates

- `Services/Updates/UpdateService` (singleton). Started from `App.OnLaunched` 8 seconds after the
  window opens. Reads `https://github.com/<repo>/releases/latest/download/update.json`
  (`UpdateManifest`), and for a newer version downloads the installer to
  `%LOCALAPPDATA%\NexusExplorer\updates`, hashing while it downloads; a size or SHA-256 mismatch
  throws the file away. A verified file is recorded in `updates\pending.json`.
- `MainWindow.OnClosed` calls `MainViewModel.OnAppClosing`, which starts the pending installer with
  `/quiet /waitpid=<pid> /log=...\logs\update-setup.log` and lets the app exit. The installer waits
  for the process to go, then does the normal staged swap (rollback on failure). After three failed
  attempts for one version it stops retrying and says so in Settings. The next start sees the
  installed version is not older than the pending one and clears the folder.
- The repository comes from `<NexusUpdateRepository>` (Directory.Build.props), baked in as
  `AssemblyMetadata`. Only copies with `Uninstall.exe` next to the exe update themselves.
  `NEXUS_UPDATE_FEED` overrides the feed URL for testing (plain http only for localhost).
- Setup's *Change folder...* runs `IFileOpenDialog` (`FOS_PICKFOLDERS`) from the Task Dialog's
  button callback, so the setup page stays open and its text updates in place.
  `InstallFolders` appends `NEXUS Explorer` to a non-empty pick, refuses Program Files and Windows
  (updates run without admin), and test-writes the folder. A new folder for an existing install
  removes the old copy after the new one is in place.

## Extension points for later milestones

| Milestone | Hook |
| --- | --- |
| Indexed search (after M5) | `ISearchService` is the seam: an index-backed implementation can replace the file walk; `IMetadataStore` migrations hold the index tables |
| Signing | `package.ps1` is the single place to add `signtool`; `UpdateService` could then also check the Authenticode signature before running an update |
