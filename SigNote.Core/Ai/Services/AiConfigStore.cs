using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SigNote.Core.Ai.Models;

namespace SigNote.Core.Ai.Services;

/// <summary>
/// AI 助手配置持久化（ai.json）：服务商、接口地址、API Key、模型与温度。
/// 环境变量 SIGNOTE_AI_API_KEY / SIGNOTE_AI_BASE_URL / SIGNOTE_AI_MODEL 优先级高于本地配置，便于开发与联调。
/// </summary>
public sealed class AiConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private readonly string _file;
    private readonly object _gate = new();
    private AiConfig _config;

    public AiConfigStore(string? file = null)
    {
        _file = file ?? AppPaths.AiConfigFile;
        _config = Load();
    }

    public string ConfigFile => _file;

    /// <summary>本地保存的配置。</summary>
    public AiConfig Get()
    {
        lock (_gate)
            return Clone(_config);
    }

    /// <summary>生效配置：在本地配置基础上叠加环境变量覆盖。</summary>
    public AiConfig Resolve()
    {
        AiConfig config = Get();
        string envKey = Env("SIGNOTE_AI_API_KEY");
        if (envKey.Length > 0)
            config.ApiKey = envKey;
        string envBase = Env("SIGNOTE_AI_BASE_URL");
        if (envBase.Length > 0)
            config.BaseUrl = envBase;
        string envModel = Env("SIGNOTE_AI_MODEL");
        if (envModel.Length > 0)
            config.Model = envModel;
        return config;
    }

    public AiConfigView GetView()
    {
        AiConfig saved = Get();
        AiConfig effective = Resolve();
        bool envKey = Env("SIGNOTE_AI_API_KEY").Length > 0;
        return new AiConfigView
        {
            Provider = saved.Provider,
            BaseUrl = effective.BaseUrl,
            Model = effective.Model,
            Temperature = saved.Temperature,
            HasApiKey = !string.IsNullOrWhiteSpace(effective.ApiKey),
            ApiKeyMasked = MaskKey(effective.ApiKey),
            ApiKeyFromEnv = envKey,
        };
    }

    public AiConfigView Update(AiConfigPatch patch)
    {
        lock (_gate)
        {
            AiConfig next = Clone(_config);
            if (patch.Provider is not null)
                next.Provider = patch.Provider;
            if (patch.BaseUrl is not null)
                next.BaseUrl = patch.BaseUrl;
            if (patch.Model is not null)
                next.Model = patch.Model;
            if (patch.Temperature is not null)
                next.Temperature = patch.Temperature.Value;
            if (patch.ClearApiKey == true)
                next.ApiKey = "";
            else if (patch.ApiKey is not null && patch.ApiKey.Trim().Length > 0)
                next.ApiKey = patch.ApiKey;

            _config = Normalize(next);
            Save();
        }
        return GetView();
    }

    public static string MaskKey(string? key)
    {
        string value = (key ?? "").Trim();
        if (value.Length == 0)
            return "";
        if (value.Length <= 8)
            return "••••••••";
        return value[..3] + "…" + value[^4..];
    }

    private static AiConfig Normalize(AiConfig config)
    {
        config.Provider = string.IsNullOrWhiteSpace(config.Provider)
            ? AiDefaults.Provider
            : config.Provider.Trim().ToLowerInvariant();
        config.BaseUrl = (config.BaseUrl ?? "").Trim().TrimEnd('/');
        config.Model = (config.Model ?? "").Trim();
        config.ApiKey = (config.ApiKey ?? "").Trim();
        double temperature = double.IsFinite(config.Temperature) ? config.Temperature : AiDefaults.Temperature;
        config.Temperature = Math.Clamp(temperature, 0, 1.5);
        return config;
    }

    private static AiConfig Clone(AiConfig config) => new()
    {
        Provider = config.Provider,
        BaseUrl = config.BaseUrl,
        ApiKey = config.ApiKey,
        Model = config.Model,
        Temperature = config.Temperature,
    };

    private AiConfig Load()
    {
        try
        {
            if (!File.Exists(_file))
                return new AiConfig();
            AiConfig? loaded = JsonSerializer.Deserialize<AiConfig>(File.ReadAllText(_file), JsonOptions);
            return loaded is null ? new AiConfig() : Normalize(loaded);
        }
        catch
        {
            return new AiConfig();
        }
    }

    private void Save()
    {
        try
        {
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_config, JsonOptions));
        }
        catch
        {
            // 持久化失败不影响当前会话
        }
    }

    private static string Env(string name) => (Environment.GetEnvironmentVariable(name) ?? "").Trim();
}
