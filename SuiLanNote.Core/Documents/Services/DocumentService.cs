using SuiLanNote.Core.Documents.Models;
using SuiLanNote.Core.Files.Services;

namespace SuiLanNote.Core.Documents.Services;

/// <summary>
/// 文档读写：读取时检测编码与换行（对外统一 LF），保存时保留原编码与换行并做外部修改冲突检测。
/// </summary>
public sealed class DocumentService
{
    private const long MaxFileSize = 8 * 1024 * 1024;
    /// <summary>文件系统时间戳精度差异容忍度。</summary>
    private const long MtimeToleranceMs = 5;

    public DocumentReadResult Read(string root, string relativePath)
    {
        string full = WorkspaceFileService.ResolvePath(root, relativePath);
        if (!File.Exists(full))
            throw new FileNotFoundException("文件不存在", relativePath);
        var info = new FileInfo(full);
        if (info.Length > MaxFileSize)
            throw new InvalidOperationException("文件过大（超过 8 MB），暂不支持打开");

        byte[] bytes = File.ReadAllBytes(full);
        (string text, string encoding) = EncodingService.Decode(bytes);
        string eol = EncodingService.DetectEol(text);
        string content = EncodingService.NormalizeEol(text, "lf");
        return new DocumentReadResult
        {
            Path = relativePath,
            Content = content,
            MtimeMs = WorkspaceFileService.ToMs(info.LastWriteTimeUtc),
            Size = info.Length,
            Encoding = encoding,
            Eol = eol,
        };
    }

    /// <summary>
    /// 保存文档。baseMtimeMs 为读取（或上次保存）时的修改时间；磁盘文件在此期间被外部修改时返回 Conflict，
    /// 由用户决定覆盖（force=true）还是重新加载。
    /// </summary>
    public DocumentSaveResult Save(
        string root, string relativePath, string content,
        long baseMtimeMs, string eol = "lf", string encoding = "utf-8", bool force = false)
    {
        string full = WorkspaceFileService.ResolvePath(root, relativePath);
        long nowMtime = 0;
        if (File.Exists(full))
        {
            var info = new FileInfo(full);
            nowMtime = WorkspaceFileService.ToMs(info.LastWriteTimeUtc);
            if (!force && baseMtimeMs > 0 && Math.Abs(nowMtime - baseMtimeMs) > MtimeToleranceMs)
            {
                // 磁盘内容与要保存的内容一致（例如另一个实例已保存同样内容）时不算冲突
                try
                {
                    (string diskText, _) = EncodingService.Decode(File.ReadAllBytes(full));
                    if (!string.Equals(EncodingService.NormalizeEol(diskText, "lf"), content, StringComparison.Ordinal))
                        return new DocumentSaveResult { Ok = false, Conflict = true, MtimeMs = nowMtime };
                }
                catch
                {
                    return new DocumentSaveResult { Ok = false, Conflict = true, MtimeMs = nowMtime };
                }
            }
        }
        else
        {
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }

        string normalized = EncodingService.NormalizeEol(content, eol);
        byte[] bytes = EncodingService.Encode(normalized, encoding);
        AtomicFile.WriteAllBytes(full, bytes);
        long saved = WorkspaceFileService.ToMs(File.GetLastWriteTimeUtc(full));
        return new DocumentSaveResult { Ok = true, Conflict = false, MtimeMs = saved };
    }

    public long GetMtimeMs(string root, string relativePath)
    {
        string full = WorkspaceFileService.ResolvePath(root, relativePath);
        return File.Exists(full) ? WorkspaceFileService.ToMs(File.GetLastWriteTimeUtc(full)) : 0;
    }
}
