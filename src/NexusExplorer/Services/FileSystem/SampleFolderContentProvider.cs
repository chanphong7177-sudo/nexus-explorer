using NexusExplorer.Services.Platform;

namespace NexusExplorer.Services.FileSystem;

/// <summary>
/// Generates deterministic, realistic-looking folder contents for Milestone 1.
/// Every item is flagged <see cref="FileItem.IsSample"/> and none of it exists on disk.
/// The same path always produces the same items, so navigation feels stable.
/// </summary>
public sealed class SampleFolderContentProvider(INavigationService navigation) : IFolderContentProvider
{
    private enum Flavor
    {
        Generic,
        DriveRoot,
        Desktop,
        Documents,
        Downloads,
        Pictures,
        Videos,
        Music,
    }

    private static readonly Dictionary<Flavor, (string[] Folders, string[] Files)> Catalog = new()
    {
        [Flavor.DriveRoot] = (
            ["Program Files", "Program Files (x86)", "Projects", "Users", "Windows"],
            []),
        [Flavor.Desktop] = (
            ["Work in progress", "Screenshots"],
            ["Notes.txt", "Release checklist.md", "Screenshot 2026-12-01 141522.png", "Moodboard.pdf"]),
        [Flavor.Documents] = (
            ["Projects", "Invoices", "Research", "Personal", "Templates"],
            ["Quarterly Report Q3.docx", "Budget 2026.xlsx", "Product Roadmap.pptx", "Contract - Signed.pdf",
             "Meeting Notes.txt", "Design Brief.docx", "Expenses.csv", "Architecture Overview.md"]),
        [Flavor.Downloads] = (
            ["Installers", "Archives"],
            ["dotnet-sdk-10.0-win-x64.exe", "brand-assets.zip", "invoice-1042.pdf", "wallpaper-4k.jpg",
             "podcast-episode-12.mp3", "dataset.json", "screen-recording.mp4", "fonts-collection.7z", "setup.msi"]),
        [Flavor.Pictures] = (
            ["Screenshots", "Camera Roll", "Wallpapers", "Travel 2026"],
            ["IMG_2041.jpg", "IMG_2042.jpg", "IMG_2047.heic", "logo-final.png", "mockup.psd", "diagram.svg", "avatar.webp"]),
        [Flavor.Videos] = (
            ["Captures", "Projects"],
            ["Product demo.mp4", "Interview raw.mov", "Tutorial part 1.mkv", "Tutorial part 2.mkv", "Teaser.webm"]),
        [Flavor.Music] = (
            ["Albums", "Playlists", "Voice memos"],
            ["Ambient Focus.mp3", "Night Drive.flac", "Morning Run.m4a", "Field Recording.wav", "Demo Mix.ogg"]),
        [Flavor.Generic] = (
            ["Archive", "Drafts", "Assets", "Exports", "Old", "Shared", "Review", "2025", "2026"],
            ["README.md", "notes.txt", "summary.docx", "data.xlsx", "slides.pptx", "report.pdf", "photo.jpg",
             "clip.mp4", "track.mp3", "backup.zip", "config.json", "script.ps1", "Program.cs", "MainPage.xaml",
             "styles.css", "index.html", "query.sql", "budget.csv", "cover.png", "changelog.md"]),
    };

    public bool ProvidesSampleData => true;

    public Task<FolderListing> GetContentsAsync(Location location, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = location.Path ?? location.Key;
        var items = Generate(path);
        return Task.FromResult(new FolderListing(items, IsSample: true));
    }

    private IReadOnlyList<FileItem> Generate(string path)
    {
        var random = new Random(StableHash(path));
        var (flavor, depth) = Classify(path);
        var (folders, files) = Catalog[flavor];
        var generic = Catalog[Flavor.Generic];

        // Below the curated top level, mix the flavor's files with generic ones.
        var isTopLevel = depth == 0;
        var folderNames = isTopLevel ? folders : Pick(random, generic.Folders, depth >= 3 ? 0 : random.Next(1, 4));
        var fileNames = isTopLevel ? files : Pick(random, files.Concat(generic.Files).Distinct().ToArray(), random.Next(4, 11));

        var today = DateTimeOffset.Now.Date;
        var items = new List<FileItem>(folderNames.Length + fileNames.Length);

        foreach (var name in folderNames)
        {
            var full = Path.Combine(path, name);
            var modified = new DateTimeOffset(today).AddHours(-random.Next(2, 24 * 120));
            items.Add(new FileItem
            {
                Name = name,
                FullPath = full,
                Kind = FileItemKind.Folder,
                Category = FileCategory.Folder,
                TypeName = "File folder",
                ChildCount = random.Next(2, 40),
                DateModified = modified,
                DateCreated = modified.AddDays(-random.Next(10, 600)),
                IsSample = true,
                Target = navigation.FromPath(full),
            });
        }

        foreach (var name in fileNames)
        {
            var extension = Path.GetExtension(name);
            var (category, typeName) = FileTypeRegistry.Describe(extension);
            var modified = new DateTimeOffset(today).AddMinutes(-random.Next(30, 60 * 24 * 200));
            items.Add(new FileItem
            {
                Name = name,
                FullPath = Path.Combine(path, name),
                Kind = FileItemKind.File,
                Category = category,
                Extension = extension,
                TypeName = typeName,
                SizeBytes = SampleSize(random, category),
                DateModified = modified,
                DateCreated = modified.AddDays(-random.Next(0, 300)),
                IsReadOnly = random.Next(0, 12) == 0,
                IsSample = true,
            });
        }

        return items;
    }

    private (Flavor Flavor, int Depth) Classify(string path)
    {
        if (path.Length <= 3 && path.EndsWith(":\\", StringComparison.Ordinal))
        {
            return (Flavor.DriveRoot, 0);
        }

        var library = navigation.FindLibraryAncestor(path);
        if (library is { } match)
        {
            var relative = path.Length > match.Library.Path!.Length ? path[(match.Library.Path!.Length + 1)..] : string.Empty;
            var depth = relative.Length == 0 ? 0 : relative.Split('\\').Length;
            var flavor = match.Id switch
            {
                KnownFolderId.Desktop => Flavor.Desktop,
                KnownFolderId.Documents => Flavor.Documents,
                KnownFolderId.Downloads => Flavor.Downloads,
                KnownFolderId.Pictures => Flavor.Pictures,
                KnownFolderId.Videos => Flavor.Videos,
                KnownFolderId.Music => Flavor.Music,
                _ => Flavor.Generic,
            };
            return (flavor, depth);
        }

        var segments = path.TrimEnd('\\').Split('\\').Length - 1;
        return (Flavor.Generic, Math.Max(1, segments));
    }

    private static string[] Pick(Random random, string[] source, int count)
    {
        count = Math.Min(count, source.Length);
        return source.OrderBy(_ => random.Next()).Take(count).ToArray();
    }

    private static long SampleSize(Random random, FileCategory category)
    {
        var (min, max) = category switch
        {
            FileCategory.Video => (40L << 20, 2L << 30),
            FileCategory.Audio => (2L << 20, 60L << 20),
            FileCategory.Image => (120L << 10, 18L << 20),
            FileCategory.Archive => (4L << 20, 900L << 20),
            FileCategory.Executable => (1L << 20, 300L << 20),
            FileCategory.Pdf => (90L << 10, 12L << 20),
            FileCategory.Presentation => (800L << 10, 40L << 20),
            FileCategory.Document or FileCategory.Spreadsheet => (14L << 10, 4L << 20),
            _ => (400L, 220L << 10),
        };
        return min + (long)(random.NextDouble() * (max - min));
    }

    /// <summary>FNV-1a; string.GetHashCode is randomized per process and would break determinism.</summary>
    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 2166136261;
            foreach (var ch in text.ToUpperInvariant())
            {
                hash = (hash ^ ch) * 16777619;
            }

            return (int)hash;
        }
    }
}
