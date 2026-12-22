using System.Reflection;

namespace SigNote.Server.Admin;

/// <summary>读取内嵌的管理后台单页（Admin/admin.html）。</summary>
public static class AdminPage
{
    private static readonly Lazy<string> Content = new(Load, isThreadSafe: true);

    public static string Html => Content.Value;

    private static string Load()
    {
        Assembly assembly = typeof(AdminPage).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream("SigNote.Server.Admin.admin.html");
        if (stream is null)
            return "<!doctype html><meta charset=\"utf-8\"><title>SigNote 管理后台</title><p>管理页面资源缺失。</p>";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
