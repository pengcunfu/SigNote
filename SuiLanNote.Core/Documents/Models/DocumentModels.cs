namespace SuiLanNote.Core.Documents.Models;

/// <summary>读取文档的结果；Content 统一为 LF 换行。</summary>
public sealed class DocumentReadResult
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
    public long MtimeMs { get; set; }
    public long Size { get; set; }
    public string Encoding { get; set; } = "utf-8";
    public string Eol { get; set; } = "lf";
}

/// <summary>保存文档的结果；Conflict=true 表示磁盘文件在读取后被外部修改，未写入。</summary>
public sealed class DocumentSaveResult
{
    public bool Ok { get; set; }
    public bool Conflict { get; set; }
    public long MtimeMs { get; set; }
}
