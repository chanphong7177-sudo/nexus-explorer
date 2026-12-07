namespace NexusExplorer.Services.FileSystem;

/// <summary>Maps file extensions to a category and a friendly type name.</summary>
public static class FileTypeRegistry
{
    private static readonly Dictionary<string, (FileCategory Category, string Name)> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".doc"] = (FileCategory.Document, "Word 97-2003 Document"),
        [".docx"] = (FileCategory.Document, "Word Document"),
        [".rtf"] = (FileCategory.Document, "Rich Text Document"),
        [".odt"] = (FileCategory.Document, "OpenDocument Text"),
        [".xls"] = (FileCategory.Spreadsheet, "Excel 97-2003 Workbook"),
        [".xlsx"] = (FileCategory.Spreadsheet, "Excel Workbook"),
        [".csv"] = (FileCategory.Spreadsheet, "CSV File"),
        [".ppt"] = (FileCategory.Presentation, "PowerPoint 97-2003 Presentation"),
        [".pptx"] = (FileCategory.Presentation, "PowerPoint Presentation"),
        [".key"] = (FileCategory.Presentation, "Keynote Presentation"),
        [".pdf"] = (FileCategory.Pdf, "PDF Document"),
        [".txt"] = (FileCategory.Text, "Text Document"),
        [".log"] = (FileCategory.Text, "Log File"),
        [".md"] = (FileCategory.Text, "Markdown Document"),
        [".jpg"] = (FileCategory.Image, "JPEG Image"),
        [".jpeg"] = (FileCategory.Image, "JPEG Image"),
        [".png"] = (FileCategory.Image, "PNG Image"),
        [".gif"] = (FileCategory.Image, "GIF Image"),
        [".webp"] = (FileCategory.Image, "WebP Image"),
        [".heic"] = (FileCategory.Image, "HEIC Image"),
        [".svg"] = (FileCategory.Image, "SVG Image"),
        [".psd"] = (FileCategory.Image, "Photoshop Document"),
        [".raw"] = (FileCategory.Image, "Camera RAW Image"),
        [".mp4"] = (FileCategory.Video, "MP4 Video"),
        [".mov"] = (FileCategory.Video, "QuickTime Movie"),
        [".mkv"] = (FileCategory.Video, "Matroska Video"),
        [".avi"] = (FileCategory.Video, "AVI Video"),
        [".webm"] = (FileCategory.Video, "WebM Video"),
        [".mp3"] = (FileCategory.Audio, "MP3 Audio"),
        [".flac"] = (FileCategory.Audio, "FLAC Audio"),
        [".wav"] = (FileCategory.Audio, "WAV Audio"),
        [".m4a"] = (FileCategory.Audio, "MPEG-4 Audio"),
        [".ogg"] = (FileCategory.Audio, "Ogg Audio"),
        [".zip"] = (FileCategory.Archive, "Compressed (zipped) Folder"),
        [".7z"] = (FileCategory.Archive, "7-Zip Archive"),
        [".rar"] = (FileCategory.Archive, "RAR Archive"),
        [".tar"] = (FileCategory.Archive, "TAR Archive"),
        [".gz"] = (FileCategory.Archive, "GZip Archive"),
        [".iso"] = (FileCategory.Archive, "Disc Image File"),
        [".cs"] = (FileCategory.Code, "C# Source File"),
        [".xaml"] = (FileCategory.Code, "XAML File"),
        [".json"] = (FileCategory.Code, "JSON File"),
        [".xml"] = (FileCategory.Code, "XML Document"),
        [".js"] = (FileCategory.Code, "JavaScript File"),
        [".ts"] = (FileCategory.Code, "TypeScript File"),
        [".py"] = (FileCategory.Code, "Python File"),
        [".html"] = (FileCategory.Code, "HTML Document"),
        [".css"] = (FileCategory.Code, "CSS Stylesheet"),
        [".sql"] = (FileCategory.Code, "SQL File"),
        [".ps1"] = (FileCategory.Code, "PowerShell Script"),
        [".exe"] = (FileCategory.Executable, "Application"),
        [".msi"] = (FileCategory.Executable, "Windows Installer Package"),
        [".bat"] = (FileCategory.Executable, "Windows Batch File"),
        [".dll"] = (FileCategory.Executable, "Application Extension"),
    };

    public static (FileCategory Category, string TypeName) Describe(string extension)
    {
        if (Map.TryGetValue(extension, out var entry))
        {
            return entry;
        }

        return string.IsNullOrEmpty(extension)
            ? (FileCategory.Other, "File")
            : (FileCategory.Other, $"{extension.TrimStart('.').ToUpperInvariant()} File");
    }
}
