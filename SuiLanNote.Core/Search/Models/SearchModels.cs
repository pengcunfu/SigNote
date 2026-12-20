namespace SuiLanNote.Core.Search.Models;

/// <summary>全文搜索的一条命中：行号从 1 开始，Text 是该行去掉首尾空白后的预览。</summary>
public sealed class SearchMatch
{
    public string Path { get; set; } = "";
    public int Line { get; set; }
    public int Column { get; set; }
    public string Text { get; set; } = "";
}

public sealed class SearchResult
{
    public string Query { get; set; } = "";
    public List<SearchMatch> Matches { get; set; } = [];
    public bool Truncated { get; set; }
    public int FilesSearched { get; set; }
}
