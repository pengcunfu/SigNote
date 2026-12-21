using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using SigNote.Core.Updates.Models;

namespace SigNote.Core.Updates.Services;

/// <summary>
/// 自动更新检查与下载：读取 GitHub Releases 的 latest.json 清单，比较版本，
/// 下载独立 exe 并做 SHA256 校验。更新源走 github.com 的 /releases/latest/download/
/// 静态地址，不调用 api.github.com，避免未认证 API 的 60 次/小时限流。
/// 可用环境变量 SIGNOTE_UPDATE_MANIFEST 覆盖清单地址（本地联调 / 私有源）。
/// </summary>
public sealed class UpdateService
{
    public const string DefaultManifestUrl =
        "https://github.com/pengcunfu/SigNote/releases/latest/download/latest.json";

    public const string ManifestEnvVar = "SIGNOTE_UPDATE_MANIFEST";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _currentVersion;
    private readonly string _downloadDirectory;
    private readonly string? _manifestUrl;

    public UpdateService(
        string currentVersion,
        HttpClient? http = null,
        string? downloadDirectory = null,
        string? manifestUrl = null)
    {
        _currentVersion = currentVersion ?? "";
        _http = http ?? CreateHttpClient();
        _downloadDirectory = string.IsNullOrWhiteSpace(downloadDirectory)
            ? Path.Combine(Path.GetTempPath(), "SigNote-update")
            : Path.GetFullPath(downloadDirectory);
        _manifestUrl = manifestUrl;
    }

    /// <summary>本次检查使用的清单地址（构造参数 &gt; 环境变量 &gt; 默认 GitHub 地址）。</summary>
    public string ManifestUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_manifestUrl))
                return _manifestUrl.Trim();
            string? env = Environment.GetEnvironmentVariable(ManifestEnvVar);
            if (!string.IsNullOrWhiteSpace(env))
                return env.Trim();
            return DefaultManifestUrl;
        }
    }

    /// <summary>检查更新；已是最新返回 null。异常统一转为中文提示，由界面展示。</summary>
    public async Task<UpdateInfo?> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string url = ManifestUrl;

        UpdateManifest manifest;
        try
        {
            string json = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions)
                ?? throw new JsonException("清单内容为 null");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            throw new InvalidOperationException($"无法解析更新清单：{url}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"无法解析更新清单：{url}", ex);
        }

        string newVersion = manifest.Version?.Trim() ?? "";
        if (newVersion.Length == 0)
            throw new InvalidOperationException("更新清单缺少版本号");

        if (!TryParseVersion(newVersion, out Version newParsed))
            throw new InvalidOperationException($"更新清单版本号无法解析：{newVersion}");
        if (!TryParseVersion(_currentVersion, out Version currentParsed))
            throw new InvalidOperationException($"当前版本号无法比较：{newVersion} vs {_currentVersion}");
        if (newParsed <= currentParsed)
            return null;

        if (string.IsNullOrWhiteSpace(manifest.Url))
            throw new InvalidOperationException("更新清单缺少下载地址");

        return new UpdateInfo(newVersion, manifest.Url.Trim(), manifest.Sha256?.Trim());
    }

    /// <summary>
    /// 下载新版本 exe 到临时目录并做 SHA256 校验；progress 为 0..100。
    /// 校验失败或下载中断时删除半成品并抛出异常。
    /// </summary>
    public async Task<string> DownloadAsync(
        UpdateInfo info,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_downloadDirectory);
        string safeVersion = string.Concat(info.Version.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        string dest = Path.Combine(_downloadDirectory, $"SigNote-{safeVersion}-win-x64.exe");

        try
        {
            using (HttpResponseMessage response = await _http
                       .GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                       .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long? total = response.Content.Headers.ContentLength;
                await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using FileStream fs = File.Create(dest);
                byte[] buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total is > 0)
                        progress?.Report((int)Math.Min(100, read * 100 / total.Value));
                }
            }

            if (!string.IsNullOrWhiteSpace(info.Sha256))
            {
                string actual;
                await using (FileStream fs = File.OpenRead(dest))
                    actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();

                string expected = info.Sha256.Trim().ToLowerInvariant();
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    TryDelete(dest);
                    throw new InvalidOperationException($"SHA256 校验失败：期望 {expected}，实际 {actual}");
                }
            }

            progress?.Report(100);
            return dest;
        }
        catch
        {
            TryDelete(dest);
            throw;
        }
    }

    /// <summary>
    /// 解析版本号：允许前缀 v、三段式 X.Y.Z 及可选的 -prerelease 后缀；
    /// 预发布版本低于同号正式版。
    /// </summary>
    internal static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        int suffix = text.IndexOfAny(['-', '+']);
        if (suffix >= 0)
            text = text[..suffix];

        if (!Version.TryParse(text, out Version? parsed) || parsed is null)
            return false;

        version = parsed;
        return true;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SigNote-Update/1.0");
        return client;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败不影响主流程
        }
    }
}
