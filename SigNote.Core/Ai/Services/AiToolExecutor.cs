using System.Text.Json;
using SigNote.Core.Documents.Models;
using SigNote.Core.Documents.Services;
using SigNote.Core.Files.Models;
using SigNote.Core.Files.Services;
using SigNote.Core.Search.Models;
using SigNote.Core.Search.Services;

namespace SigNote.Core.Ai.Services;

public sealed record AiToolDefinition(string Name, string Description, string ParametersJson);

public sealed class AiToolOutcome
{
    public bool Ok { get; init; }
    /// <summary>交给模型阅读的完整结果。</summary>
    public string Content { get; init; } = "";
    /// <summary>展示在界面工具记录里的简短摘要。</summary>
    public string Summary { get; init; } = "";
}

/// <summary>
/// 自研 Agent 的笔记工具集：只能读写当前工作区内的 Markdown / 文本文件。
/// 所有路径都经 WorkspaceFileService.ResolvePath 做越界校验；文档读写走 DocumentService（保留编码与换行）。
/// </summary>
public sealed class AiToolExecutor
{
    private const int MaxListedFiles = 300;
    private const int MaxReadChars = 20000;
    private const int MaxSearchMatches = 60;
    private const int MaxWriteChars = 2_000_000;
    private const int MaxToolResultChars = 24000;

    private readonly string _root;

    public AiToolExecutor(string root)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(_root))
            throw new DirectoryNotFoundException("工作区目录不存在");
    }

    public IReadOnlyList<AiToolDefinition> Definitions { get; } =
    [
        new AiToolDefinition(
            "list_files",
            "列出当前工作区中的笔记文件（递归）。可传 dir 只看某个子文件夹。",
            """
            {
              "type": "object",
              "properties": {
                "dir": { "type": "string", "description": "可选，子文件夹相对路径，留空表示整个工作区" },
                "recursive": { "type": "boolean", "description": "是否递归列出所有笔记，默认 true" }
              }
            }
            """),
        new AiToolDefinition(
            "read_file",
            "读取工作区中一篇笔记的完整内容（相对路径，如 笔记/待办.md）。",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "笔记的相对路径，使用正斜杠分隔" }
              },
              "required": ["path"]
            }
            """),
        new AiToolDefinition(
            "search_files",
            "在当前工作区的所有笔记中按文本搜索，返回命中的文件路径、行号与行内容。",
            """
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "要搜索的关键词" },
                "caseSensitive": { "type": "boolean", "description": "是否区分大小写，默认 false" }
              },
              "required": ["query"]
            }
            """),
        new AiToolDefinition(
            "write_file",
            "创建或修改一篇笔记。mode=overwrite 覆盖写入（新建笔记默认使用），mode=append 在已有内容末尾追加。路径缺省扩展名时自动补 .md；缺少的文件夹会自动创建。",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "笔记的相对路径，如 读书笔记.md 或 笔记/总结.md" },
                "content": { "type": "string", "description": "要写入的完整内容（Markdown 文本）" },
                "mode": { "type": "string", "enum": ["overwrite", "append"], "description": "overwrite：覆盖或新建；append：追加到末尾。默认 overwrite" }
              },
              "required": ["path", "content"]
            }
            """),
        new AiToolDefinition(
            "rename_file",
            "重命名工作区中的笔记或文件夹。",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "当前相对路径" },
                "newName": { "type": "string", "description": "新名称（不含路径）" }
              },
              "required": ["path", "newName"]
            }
            """),
        new AiToolDefinition(
            "delete_file",
            "删除工作区中的笔记或文件夹（移入回收站，可在应用内恢复）。仅在用户明确要求时使用。",
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "要删除的相对路径" }
              },
              "required": ["path"]
            }
            """),
    ];

    public AiToolOutcome Execute(string name, string argumentsJson)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        }
        catch (JsonException)
        {
            return Error("工具参数不是合法的 JSON");
        }

        using (document)
        {
            JsonElement args = document.RootElement;
            if (args.ValueKind != JsonValueKind.Object)
                return Error("工具参数必须是 JSON 对象");
            try
            {
                return name switch
                {
                    "list_files" => ListFiles(args),
                    "read_file" => ReadFile(args),
                    "search_files" => SearchFiles(args),
                    "write_file" => WriteFile(args),
                    "rename_file" => RenameFile(args),
                    "delete_file" => DeleteFile(args),
                    _ => Error($"未知工具：{name}"),
                };
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException
                                           or UnauthorizedAccessException or NotSupportedException)
            {
                return Error(ex.Message);
            }
        }
    }

    private AiToolOutcome ListFiles(JsonElement args)
    {
        string dir = NormalizeRelativeDir(GetString(args, "dir"));
        if (dir.Length > 0 && !Directory.Exists(WorkspaceFileService.ResolvePath(_root, dir)))
            throw new DirectoryNotFoundException($"文件夹不存在：{dir}");
        bool recursive = GetBool(args, "recursive", defaultValue: true);
        var lines = new List<string>();
        if (!recursive)
        {
            foreach (FileEntry entry in WorkspaceFileService.ListDirectory(_root, dir))
            {
                lines.Add(entry.IsDir ? $"[文件夹] {entry.Path}" : $"{entry.Path} ({FormatSize(entry.Size)})");
                if (lines.Count >= MaxListedFiles)
                    break;
            }
        }
        else
        {
            string prefix = dir.Length == 0 ? "" : dir + "/";
            List<string> all = WorkspaceFileService.ListAllNotes(_root, MaxListedFiles + 1);
            foreach (string file in all)
            {
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                lines.Add(file);
                if (lines.Count >= MaxListedFiles)
                    break;
            }
        }

        if (lines.Count == 0)
            return Ok("当前工作区里还没有笔记文件。", "0 个笔记");
        string content = string.Join("\n", lines);
        if (lines.Count >= MaxListedFiles)
            content += $"\n……（仅显示前 {MaxListedFiles} 项）";
        return Ok(content, $"列出 {Math.Min(lines.Count, MaxListedFiles)} 项");
    }

    private AiToolOutcome ReadFile(JsonElement args)
    {
        string path = RequireString(args, "path");
        string rel = NormalizeExistingPath(path);
        var documents = new DocumentService();
        DocumentReadResult document = documents.Read(_root, rel);
        string content = document.Content;
        bool truncated = content.Length > MaxReadChars;
        if (truncated)
            content = content[..MaxReadChars] + $"\n\n……（内容过长，已截断，共 {document.Content.Length} 字符）";
        return Ok(Truncate(content, MaxToolResultChars), $"读取「{rel}」（{document.Content.Length} 字符）");
    }

    private AiToolOutcome SearchFiles(JsonElement args)
    {
        string query = RequireString(args, "query").Trim();
        if (query.Length == 0)
            return Error("query 不能为空");
        bool caseSensitive = GetBool(args, "caseSensitive", defaultValue: false);
        var search = new WorkspaceSearchService();
        SearchResult result = search.Search(_root, query, caseSensitive, MaxSearchMatches);
        if (result.Matches.Count == 0)
            return Ok("未找到匹配内容。", "未找到匹配");
        IEnumerable<string> lines = result.Matches.Select(m => $"{m.Path}:{m.Line}: {m.Text}");
        string content = string.Join("\n", lines);
        if (result.Truncated)
            content += $"\n……（仅显示前 {MaxSearchMatches} 条）";
        return Ok(Truncate(content, MaxToolResultChars), $"找到 {result.Matches.Count} 条匹配");
    }

    private AiToolOutcome WriteFile(JsonElement args)
    {
        string rawPath = RequireString(args, "path");
        string content = GetString(args, "content") ?? "";
        string mode = (GetString(args, "mode") ?? "overwrite").Trim().ToLowerInvariant();
        if (mode is not ("overwrite" or "append"))
            return Error("mode 只能是 overwrite 或 append");
        if (content.Length > MaxWriteChars)
            return Error("内容过大（超过 2 MB）");

        string rel = NormalizeNotePath(rawPath);
        string full = WorkspaceFileService.ResolvePath(_root, rel);
        if (Directory.Exists(full))
            return Error($"「{rel}」是一个文件夹，无法写入");
        string? parentRel = Path.GetDirectoryName(rel.Replace('\\', '/'))?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(parentRel))
            EnsureDirectory(parentRel);

        var documents = new DocumentService();
        bool exists = File.Exists(full);
        string finalContent = content;
        string eol = "lf";
        string encoding = "utf-8";
        long baseMtimeMs = 0;
        if (exists)
        {
            DocumentReadResult existing = documents.Read(_root, rel);
            eol = existing.Eol;
            encoding = existing.Encoding;
            baseMtimeMs = existing.MtimeMs;
            if (mode == "append")
            {
                string separator = existing.Content.Length == 0 || existing.Content.EndsWith('\n') ? "" : "\n";
                finalContent = existing.Content + separator + content;
            }
        }

        DocumentSaveResult saved = documents.Save(_root, rel, finalContent, baseMtimeMs, eol, encoding, force: false);
        if (!saved.Ok)
            return Error(saved.Conflict ? "文件在读取后被外部修改，请重试" : "写入失败");
        string action = exists ? (mode == "append" ? "追加到" : "更新") : "创建";
        return Ok(
            $"已{action}笔记「{rel}」，共 {finalContent.Length} 字符。",
            $"{action}「{rel}」");
    }

    private AiToolOutcome RenameFile(JsonElement args)
    {
        string path = RequireString(args, "path");
        string newName = GetString(args, "newName") ?? "";
        if (newName.Trim().Length == 0)
            return Error("newName 不能为空");
        string rel = NormalizeExistingPath(path);
        string renamed = WorkspaceFileService.Rename(_root, rel, newName.Trim());
        return Ok($"已将「{rel}」重命名为「{renamed}」。", $"重命名「{rel}」→「{renamed}」");
    }

    private AiToolOutcome DeleteFile(JsonElement args)
    {
        string path = RequireString(args, "path");
        string rel = NormalizeExistingPath(path);
        if (rel.Length == 0)
            return Error("不能删除工作区根目录");
        WorkspaceFileService.Delete(_root, rel, recycle: true);
        return Ok($"已将「{rel}」移入回收站，可在应用内恢复。", $"删除「{rel}」");
    }

    private string NormalizeRelativeDir(string? raw)
    {
        string value = (raw ?? "").Trim().Replace('\\', '/').Trim('/');
        if (value.Length == 0)
            return "";
        string full = WorkspaceFileService.ResolvePath(_root, value);
        string rel = WorkspaceFileService.ToRelative(_root, full);
        foreach (string segment in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (WorkspaceFileService.IsHiddenName(segment))
                throw new ArgumentException($"不能访问隐藏路径：{segment}");
        }
        return rel;
    }

    private string NormalizeExistingPath(string raw)
    {
        string path = raw.Trim().Replace('\\', '/');
        if (path.Length == 0)
            throw new ArgumentException("path 不能为空");
        if (Path.IsPathRooted(path))
            throw new ArgumentException("不允许绝对路径，请使用工作区内的相对路径");
        string full = WorkspaceFileService.ResolvePath(_root, path);
        string rel = WorkspaceFileService.ToRelative(_root, full);
        foreach (string segment in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (WorkspaceFileService.IsHiddenName(segment))
                throw new ArgumentException($"不能访问隐藏路径：{segment}");
        }
        return rel;
    }

    private string NormalizeNotePath(string raw)
    {
        string rel = NormalizeExistingPath(raw);
        if (rel.Length == 0)
            throw new ArgumentException("path 不能指向工作区根目录");
        if (!Path.HasExtension(rel))
            rel += ".md";
        if (!FileKinds.IsNoteFile(rel))
            throw new ArgumentException("只能写入 Markdown 或文本文件（.md / .markdown / .txt）");
        WorkspaceFileService.ValidateName(Path.GetFileName(rel));
        WorkspaceFileService.ResolvePath(_root, rel);
        return rel;
    }

    private void EnsureDirectory(string relativeDir)
    {
        foreach (string segment in relativeDir.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (WorkspaceFileService.IsHiddenName(segment))
                throw new ArgumentException($"不能使用隐藏目录：{segment}");
            WorkspaceFileService.ValidateName(segment);
        }
        string full = WorkspaceFileService.ResolvePath(_root, relativeDir);
        if (File.Exists(full))
            throw new IOException($"「{relativeDir}」已经是文件，无法创建文件夹");
        Directory.CreateDirectory(full);
    }

    private static string RequireString(JsonElement args, string name)
    {
        string? value = GetString(args, name);
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{name} 不能为空");
        return value;
    }

    private static string? GetString(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out JsonElement value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToString(),
            _ => null,
        };
    }

    private static bool GetBool(JsonElement args, string name, bool defaultValue)
    {
        if (!args.TryGetProperty(name, out JsonElement value))
            return defaultValue;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out bool parsed) ? parsed : defaultValue,
            _ => defaultValue,
        };
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / 1024.0 / 1024.0:0.#} MB";
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "\n……（内容过长，已截断）";

    private static AiToolOutcome Ok(string content, string summary) =>
        new() { Ok = true, Content = content, Summary = summary };

    private static AiToolOutcome Error(string message) =>
        new() { Ok = false, Content = "错误：" + message, Summary = "失败：" + message };
}
