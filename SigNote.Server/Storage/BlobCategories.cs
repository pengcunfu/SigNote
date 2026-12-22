namespace SigNote.Server.Storage;

/// <summary>同步内容的存储分类：文本（笔记等）与图片、附件分开存放，互不影响。</summary>
public enum BlobCategory
{
    Text,
    Image,
    Attachment,
}

public static class BlobCategories
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdx",
        ".txt", ".text", ".rst", ".adoc",
        ".json", ".yaml", ".yml", ".toml", ".xml", ".csv", ".tsv", ".ini", ".conf", ".log",
        ".html", ".htm", ".css", ".js", ".ts", ".jsx", ".tsx", ".vue",
        ".py", ".cs", ".java", ".go", ".rs", ".c", ".h", ".cpp", ".sh", ".ps1", ".bat", ".sql",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".bmp", ".ico",
        ".tif", ".tiff", ".avif", ".heic",
    };

    public static BlobCategory Classify(string path)
    {
        string ext = Path.GetExtension(path);
        if (TextExtensions.Contains(ext))
            return BlobCategory.Text;
        if (ImageExtensions.Contains(ext))
            return BlobCategory.Image;
        return BlobCategory.Attachment;
    }

    public static string DirectoryName(BlobCategory category) => category switch
    {
        BlobCategory.Text => "text",
        BlobCategory.Image => "images",
        BlobCategory.Attachment => "attachments",
        _ => "attachments",
    };
}
