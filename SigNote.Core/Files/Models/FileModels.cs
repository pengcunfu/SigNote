namespace SigNote.Core.Files.Models;

/// <summary>文件树中的一项；Path 是相对工作区根目录的路径，统一用正斜杠。</summary>
public sealed class FileEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsDir { get; set; }
    public long Size { get; set; }
    public long MtimeMs { get; set; }
}

/// <summary>回收站中的一项：记录原位置、删除时间与占用空间。</summary>
public sealed class TrashEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public bool IsDir { get; set; }
    public string DeletedAt { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>文本编码 / 换行检测结果（供文档读写与搜索共用）。</summary>
public static class FileKinds
{
    /// <summary>文件树与快速打开认可的笔记文本扩展名。</summary>
    public static readonly string[] NoteExtensions =
        [".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".txt"];

    public static bool IsNoteFile(string path)
    {
        string ext = Path.GetExtension(path);
        return NoteExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsMarkdownFile(string path)
    {
        string ext = Path.GetExtension(path);
        return !string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase) && IsNoteFile(path);
    }

    public static string GetContentType(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            ".avif" => "image/avif",
            ".pdf" => "application/pdf",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            ".m4a" => "audio/mp4",
            _ => "application/octet-stream",
        };
    }
}
