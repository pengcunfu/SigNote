using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SigNote.Core.Settings.Services;

/// <summary>用户设置（settings.json）。字段缺省时取默认值。</summary>
public sealed class AppSettings
{
    /// <summary>light | dark</summary>
    public string Theme { get; set; } = "light";
    public bool SidebarVisible { get; set; } = true;
    public double SidebarWidth { get; set; } = 260;
    /// <summary>编辑器正文字号（px）。</summary>
    public double FontSize { get; set; } = 16;
    /// <summary>编辑区正文最大宽度（px）。</summary>
    public double LineWidth { get; set; } = 760;
    public bool AutoSave { get; set; } = true;
    /// <summary>wysiwyg | source</summary>
    public string DefaultMode { get; set; } = "wysiwyg";
    /// <summary>启动时自动检查更新（仅正式版生效）。</summary>
    public bool AutoCheckUpdates { get; set; } = true;
}

public sealed class SettingsService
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
    private AppSettings _settings;

    public SettingsService(string? file = null)
    {
        _file = file ?? AppPaths.SettingsFile;
        _settings = Load();
    }

    public AppSettings Get()
    {
        lock (_gate)
            return Clone(_settings);
    }

    /// <summary>用补丁更新设置：只覆盖 patch 中出现的字段，返回归一化后的完整设置。</summary>
    public AppSettings Update(AppSettings patch)
    {
        lock (_gate)
        {
            _settings = Normalize(new AppSettings
            {
                Theme = patch.Theme,
                SidebarVisible = patch.SidebarVisible,
                SidebarWidth = patch.SidebarWidth,
                FontSize = patch.FontSize,
                LineWidth = patch.LineWidth,
                AutoSave = patch.AutoSave,
                DefaultMode = patch.DefaultMode,
                AutoCheckUpdates = patch.AutoCheckUpdates,
            });
            Save();
            return Clone(_settings);
        }
    }

    private static AppSettings Normalize(AppSettings s)
    {
        s.Theme = s.Theme == "dark" ? "dark" : "light";
        s.SidebarWidth = Math.Clamp(double.IsFinite(s.SidebarWidth) ? s.SidebarWidth : 260, 180, 520);
        s.FontSize = Math.Clamp(double.IsFinite(s.FontSize) ? s.FontSize : 16, 12, 32);
        s.LineWidth = Math.Clamp(double.IsFinite(s.LineWidth) ? s.LineWidth : 760, 480, 1400);
        s.DefaultMode = s.DefaultMode == "source" ? "source" : "wysiwyg";
        return s;
    }

    private static AppSettings Clone(AppSettings s) => new()
    {
        Theme = s.Theme,
        SidebarVisible = s.SidebarVisible,
        SidebarWidth = s.SidebarWidth,
        FontSize = s.FontSize,
        LineWidth = s.LineWidth,
        AutoSave = s.AutoSave,
        DefaultMode = s.DefaultMode,
        AutoCheckUpdates = s.AutoCheckUpdates,
    };

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_file))
                return new AppSettings();
            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file), JsonOptions);
            return loaded is null ? new AppSettings() : Normalize(loaded);
        }
        catch
        {
            return new AppSettings();
        }
    }

    private void Save()
    {
        try
        {
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_settings, JsonOptions));
        }
        catch
        {
            // 持久化失败不影响当前会话
        }
    }
}
