using System.Reflection;

namespace SigNote.Host.Infrastructure;

/// <summary>
/// 版本信息单一来源：运行时从程序集文件版本读取（由 csproj &lt;FileVersion&gt; 注入），
/// 避免代码里写死常量与 csproj / VERSION 不同步。
/// </summary>
public static class VersionInfo
{
    /// <summary>当前程序集版本，如 "0.2.0"。</summary>
    public static string Version
    {
        get
        {
            string? raw = typeof(VersionInfo).Assembly
                .GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            if (string.IsNullOrWhiteSpace(raw))
                raw = typeof(VersionInfo).Assembly.GetName().Version?.ToString();
            if (string.IsNullOrWhiteSpace(raw))
                return "0.0.0";

            string[] parts = raw.Split('.');
            if (parts.Length > 3)
                parts = parts[..3];
            return string.Join('.', parts);
        }
    }
}
