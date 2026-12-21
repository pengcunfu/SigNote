using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using SigNote.Core.Updates.Models;
using SigNote.Core.Updates.Services;

namespace SigNote.Tests;

public class UpdateServiceTests : IDisposable
{
    private readonly string _downloadDir;

    public UpdateServiceTests()
    {
        _downloadDir = Path.Combine(Path.GetTempPath(), "signote-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_downloadDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_downloadDir))
                Directory.Delete(_downloadDir, recursive: true);
        }
        catch
        {
            // 清理失败忽略
        }
    }

    [Fact]
    public async Task CheckForUpdates_NewerVersion_ReturnsInfo()
    {
        var service = CreateService("0.2.0", manifest: """
            {"version":"0.3.0","url":"https://example.com/SigNote-0.3.0-win-x64.exe","sha256":"abc"}
            """);

        UpdateInfo? info = await service.CheckForUpdatesAsync();

        Assert.NotNull(info);
        Assert.Equal("0.3.0", info!.Version);
        Assert.Equal("https://example.com/SigNote-0.3.0-win-x64.exe", info.DownloadUrl);
        Assert.Equal("abc", info.Sha256);
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.1.9")]
    public async Task CheckForUpdates_SameOrOlder_ReturnsNull(string remoteVersion)
    {
        var service = CreateService("0.2.0", manifest: $$"""
            {"version":"{{remoteVersion}}","url":"https://example.com/SigNote.exe","sha256":"abc"}
            """);

        Assert.Null(await service.CheckForUpdatesAsync());
    }

    [Fact]
    public async Task CheckForUpdates_AcceptsVPrefixAndPrereleaseSuffix()
    {
        var service = CreateService("0.2.0", manifest: """
            {"version":"v0.3.0-beta.1","url":"https://example.com/SigNote.exe","sha256":"abc"}
            """);

        UpdateInfo? info = await service.CheckForUpdatesAsync();

        Assert.NotNull(info);
        Assert.Equal("v0.3.0-beta.1", info!.Version);
    }

    [Fact]
    public async Task CheckForUpdates_HttpError_ThrowsFriendlyMessage()
    {
        var service = CreateService("0.2.0", handler: new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound)));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckForUpdatesAsync());
        Assert.Contains("无法解析更新清单", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdates_InvalidJson_ThrowsFriendlyMessage()
    {
        var service = CreateService("0.2.0", manifest: "not json");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckForUpdatesAsync());
        Assert.Contains("无法解析更新清单", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdates_MissingVersion_ThrowsChineseMessage()
    {
        var service = CreateService("0.2.0", manifest: """
            {"url":"https://example.com/SigNote.exe","sha256":"abc"}
            """);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckForUpdatesAsync());
        Assert.Equal("更新清单缺少版本号", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdates_UnparsableVersion_ThrowsChineseMessage()
    {
        var service = CreateService("0.2.0", manifest: """
            {"version":"latest","url":"https://example.com/SigNote.exe","sha256":"abc"}
            """);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckForUpdatesAsync());
        Assert.Contains("版本号无法解析", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdates_MissingUrl_ThrowsChineseMessage()
    {
        var service = CreateService("0.2.0", manifest: """
            {"version":"0.3.0","sha256":"abc"}
            """);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckForUpdatesAsync());
        Assert.Equal("更新清单缺少下载地址", ex.Message);
    }

    [Fact]
    public async Task Download_VerifiesSha256AndWritesFile()
    {
        byte[] payload = Encoding.UTF8.GetBytes("new exe bytes");
        string hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var service = CreateService("0.2.0", handler: new StubHandler((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith("latest.json"))
                return JsonResponse("""{"version":"0.3.0","url":"https://example.com/SigNote.exe","sha256":"__HASH__"}""".Replace("__HASH__", hash));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }));

        UpdateInfo info = (await service.CheckForUpdatesAsync())!;
        var reported = new List<int>();
        string staged = await service.DownloadAsync(info, new SyncProgress(reported.Add));

        Assert.True(File.Exists(staged));
        Assert.Equal(payload, await File.ReadAllBytesAsync(staged));
        Assert.Equal(100, reported[^1]);
    }

    [Fact]
    public async Task Download_Sha256Mismatch_DeletesFileAndThrows()
    {
        byte[] payload = Encoding.UTF8.GetBytes("new exe bytes");
        var service = CreateService("0.2.0", handler: new StubHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) }));

        var info = new UpdateInfo("0.3.0", "https://example.com/SigNote.exe", new string('0', 64));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(info));

        Assert.Contains("SHA256 校验失败", ex.Message);
        Assert.Empty(Directory.GetFiles(_downloadDir));
    }

    [Fact]
    public void ManifestUrl_PrefersExplicitOverride()
    {
        var service = new UpdateService("0.2.0", manifestUrl: "http://127.0.0.1:9/latest.json");
        Assert.Equal("http://127.0.0.1:9/latest.json", service.ManifestUrl);
    }

    private UpdateService CreateService(string currentVersion, string? manifest = null, HttpMessageHandler? handler = null)
    {
        if (handler is null)
        {
            handler = new StubHandler((_, _) => JsonResponse(manifest ?? "{}"));
        }
        return new UpdateService(
            currentVersion,
            new HttpClient(handler),
            downloadDirectory: _downloadDir,
            manifestUrl: "https://example.com/latest.json");
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request, cancellationToken));
    }

    private sealed class SyncProgress : IProgress<int>
    {
        private readonly Action<int> _report;

        public SyncProgress(Action<int> report)
        {
            _report = report;
        }

        public void Report(int value) => _report(value);
    }
}
