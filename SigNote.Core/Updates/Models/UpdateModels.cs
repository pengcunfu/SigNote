using System.Text.Json.Serialization;

namespace SigNote.Core.Updates.Models;

/// <summary>GitHub Releases 上的 latest.json 更新清单。</summary>
public sealed class UpdateManifest
{
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

/// <summary>一次可用的更新：新版本号 + 独立 exe 下载地址 + 期望 SHA256。</summary>
public sealed record UpdateInfo(string Version, string DownloadUrl, string? Sha256);
