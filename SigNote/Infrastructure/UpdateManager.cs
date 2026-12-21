using System.Diagnostics;
using System.IO;
using System.Net.Http;
using SigNote.Core.Updates.Models;
using SigNote.Core.Updates.Services;

namespace SigNote.Host.Infrastructure;

/// <summary>宿主侧自动更新协调：检查 → 下载（SHA256）→ 启动内嵌更新器替换并重启。</summary>
internal sealed class UpdateManager
{
    private readonly UpdateService _service = new(VersionInfo.Version);

    public string CurrentVersion => VersionInfo.Version;

    public bool HasBackup => Updater.HasBackup();

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        UpdateInfo? info = await _service.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        return new UpdateCheckResult
        {
            CurrentVersion = VersionInfo.Version,
            Available = info is not null,
            Version = info?.Version,
            DownloadUrl = info?.DownloadUrl,
            Sha256 = info?.Sha256,
            HasBackup = HasBackup,
        };
    }

    public async Task<UpdateInstallResult> InstallAsync(
        string? expectedVersion,
        Action<int>? onProgress,
        CancellationToken ct = default)
    {
        UpdateInfo? info = await _service.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        if (info is null)
            throw new InvalidOperationException($"当前已是最新版本 v{VersionInfo.Version}");
        if (!string.IsNullOrWhiteSpace(expectedVersion)
            && !string.Equals(expectedVersion.Trim(), info.Version, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"更新清单已变化（期望 v{expectedVersion.Trim()}，最新 v{info.Version}），请重新检查更新");
        }

        var progress = onProgress is null ? null : new ActionProgress(onProgress);
        string staged = await _service.DownloadAsync(info, progress, ct).ConfigureAwait(false);
        ApplyAndRestart(staged, info.Version);
        return new UpdateInstallResult
        {
            Ok = true,
            Version = info.Version,
            Restarting = true,
        };
    }

    public void ApplyAndRestart(string stagedPath, string newVersion)
    {
        string exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位当前程序路径");
        string args = $"--updater apply --newExe \"{stagedPath}\" --pid {Environment.ProcessId} " +
                      $"--to {newVersion} --from {VersionInfo.Version}";
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
    }

    public bool RollbackAndRestart()
    {
        if (!Updater.HasBackup())
            return false;
        string exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法定位当前程序路径");
        string args = $"--updater rollback --pid {Environment.ProcessId}";
        Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        return true;
    }
}

public sealed class UpdateCheckResult
{
    public string CurrentVersion { get; init; } = "";
    public bool Available { get; init; }
    public string? Version { get; init; }
    public string? DownloadUrl { get; init; }
    public string? Sha256 { get; init; }
    public bool HasBackup { get; init; }
}

public sealed class UpdateInstallResult
{
    public bool Ok { get; init; }
    public string Version { get; init; } = "";
    public bool Restarting { get; init; }
}

/// <summary>同步转发的进度回调：保持进度事件按顺序推送，不依赖线程池调度。</summary>
internal sealed class ActionProgress : IProgress<int>
{
    private readonly Action<int> _report;

    public ActionProgress(Action<int> report)
    {
        _report = report;
    }

    public void Report(int value) => _report(value);
}
