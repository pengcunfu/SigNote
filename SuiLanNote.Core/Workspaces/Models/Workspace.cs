namespace SuiLanNote.Core.Workspaces.Models;

/// <summary>一个登记过的本地文件夹工作区。</summary>
public sealed class Workspace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? LastOpenedAt { get; set; }
}
