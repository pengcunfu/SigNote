namespace SigNote.Core.Workspaces.Models;

/// <summary>一个登记过的本地文件夹工作区。</summary>
public sealed class Workspace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? LastOpenedAt { get; set; }
    /// <summary>封面：null 为默认渐变，preset:&lt;id&gt; 为预设渐变，file:&lt;文件名&gt; 为自定义图片（存放在应用数据目录的 covers 文件夹）。</summary>
    public string? Cover { get; set; }
}
