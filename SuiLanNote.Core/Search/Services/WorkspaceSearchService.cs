using SuiLanNote.Core.Files.Services;
using SuiLanNote.Core.Search.Models;

namespace SuiLanNote.Core.Search.Services;

/// <summary>工作区全文搜索：逐个扫描笔记文本文件，按行返回命中位置。</summary>
public sealed class WorkspaceSearchService
{
    public const int MaxMatches = 200;
    private const long MaxFileSize = 2 * 1024 * 1024;
    private const int MaxPreviewLength = 240;

    public SearchResult Search(string root, string query, bool caseSensitive = false, int maxMatches = MaxMatches)
    {
        var result = new SearchResult { Query = query };
        if (string.IsNullOrEmpty(query) || !Directory.Exists(root))
            return result;

        StringComparison comparison = caseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        foreach (string rel in WorkspaceFileService.ListAllNotes(root))
        {
            if (result.Matches.Count >= maxMatches)
            {
                result.Truncated = true;
                break;
            }
            string full;
            try
            {
                full = WorkspaceFileService.ResolvePath(root, rel);
                var info = new FileInfo(full);
                if (!info.Exists || info.Length > MaxFileSize)
                    continue;
                byte[] bytes = File.ReadAllBytes(full);
                if (EncodingService.LooksBinary(bytes))
                    continue;
                (string text, _) = EncodingService.Decode(bytes);
                result.FilesSearched++;

                string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    int index = line.IndexOf(query, comparison);
                    if (index < 0)
                        continue;
                    string preview = line.Trim();
                    if (preview.Length > MaxPreviewLength)
                        preview = preview[..MaxPreviewLength] + "…";
                    result.Matches.Add(new SearchMatch
                    {
                        Path = rel,
                        Line = i + 1,
                        Column = index + 1,
                        Text = preview,
                    });
                    if (result.Matches.Count >= maxMatches)
                    {
                        result.Truncated = true;
                        break;
                    }
                }
            }
            catch
            {
                // 单个文件读取失败（被占用、无权限）时跳过
            }
        }
        return result;
    }
}
