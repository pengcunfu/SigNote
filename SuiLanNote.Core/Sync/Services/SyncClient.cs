using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SuiLanNote.Core.Sync.Models;

namespace SuiLanNote.Core.Sync.Services;

/// <summary>同步服务端 HTTP 客户端（JSON over HTTP，Bearer 令牌认证）。</summary>
public sealed class SyncClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public SyncClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    public static string NormalizeServerUrl(string? url)
    {
        string trimmed = (url ?? "").Trim();
        if (trimmed.Length == 0)
            throw new SyncApiException("invalid_url", "请填写服务器地址");
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
            throw new SyncApiException("invalid_url", "服务器地址必须以 http:// 或 https:// 开头");
        return trimmed.TrimEnd('/');
    }

    public Task<SyncAuthResponseDto> RegisterAsync(string serverUrl, string username, string password, CancellationToken ct = default) =>
        SendAsync<SyncAuthResponseDto>(HttpMethod.Post, $"{serverUrl}/api/auth/register", null, new { username, password }, ct);

    public Task<SyncAuthResponseDto> LoginAsync(string serverUrl, string username, string password, CancellationToken ct = default) =>
        SendAsync<SyncAuthResponseDto>(HttpMethod.Post, $"{serverUrl}/api/auth/login", null, new { username, password }, ct);

    public Task LogoutAsync(string serverUrl, string token, CancellationToken ct = default) =>
        SendAsync<JsonElement>(HttpMethod.Post, $"{serverUrl}/api/auth/logout", token, null, ct);

    public async Task<List<SyncSpaceDto>> ListSpacesAsync(string serverUrl, string token, CancellationToken ct = default)
    {
        SyncSpacesResponseDto response = await SendAsync<SyncSpacesResponseDto>(
            HttpMethod.Get, $"{serverUrl}/api/spaces", token, null, ct).ConfigureAwait(false);
        return response.Items ?? [];
    }

    public Task<SyncSpaceDto> CreateSpaceAsync(string serverUrl, string token, string name, CancellationToken ct = default) =>
        SendAsync<SyncSpaceDto>(HttpMethod.Post, $"{serverUrl}/api/spaces", token, new { name }, ct);

    public Task<SyncResponseDto> SyncAsync(
        string serverUrl, string token, string spaceId, SyncRequestDto request, CancellationToken ct = default) =>
        SendAsync<SyncResponseDto>(
            HttpMethod.Post,
            $"{serverUrl}/api/spaces/{Uri.EscapeDataString(spaceId)}/sync",
            token,
            request,
            ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, string? token, object? body, CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, url);
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            string json = JsonSerializer.Serialize(body, JsonOptions);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SyncApiException("network", $"无法连接同步服务器：{ex.Message}");
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw ParseError(response, text);
            try
            {
                T? result = JsonSerializer.Deserialize<T>(text, JsonOptions);
                if (result is null)
                    throw new SyncApiException("invalid_response", "服务器返回了空响应");
                return result;
            }
            catch (JsonException)
            {
                throw new SyncApiException("invalid_response", "服务器返回了无法解析的数据");
            }
        }
    }

    private static SyncApiException ParseError(HttpResponseMessage response, string text)
    {
        int status = (int)response.StatusCode;
        string code = $"http_{status}";
        string message = $"服务器返回错误（{status}）";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out JsonElement err) && err.ValueKind == JsonValueKind.Object)
                {
                    if (err.TryGetProperty("code", out JsonElement c) && c.ValueKind == JsonValueKind.String)
                        code = c.GetString() ?? code;
                    if (err.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String)
                        message = m.GetString() ?? message;
                }
                else if (root.TryGetProperty("title", out JsonElement title) && title.ValueKind == JsonValueKind.String)
                {
                    message = title.GetString() ?? message;
                }
            }
        }
        catch
        {
            // 非 JSON 错误响应：保留默认信息
        }
        return new SyncApiException(code, message);
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
