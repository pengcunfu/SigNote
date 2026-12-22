using System.Collections.Concurrent;
using System.IO;
using SigNote.Core.Files.Services;
using SigNote.Core.Sync.Models;

namespace SigNote.Core.Sync.Services;

/// <summary>
/// 同步协调器：账号登录、空间绑定、本地扫描与冲突处理。
/// 同步协议：客户端带着上次游标与本地变更请求 /api/spaces/{id}/sync，
/// 服务端按版本号接受变更并返回游标之后的全部变更；同一文件双方都改过时保留服务端版本，
/// 客户端把本地版本另存为「冲突副本」并在下一轮上传，确保不丢数据。
/// </summary>
public sealed class SyncService : IDisposable
{
    private const int BatchSize = 200;
    private const int MaxRounds = 4;
    private const int AutoSyncDebounceMs = 800;
    private const int PollIntervalMs = 5000;

    private readonly SyncConfigStore _store;
    private readonly SyncClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _timerLock = new();
    private readonly object _activeLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _timers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _syncing = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _pollCts = new();
    private string? _activeWorkspaceId;
    private string? _activeWorkspacePath;
    private Task? _pollTask;
    private bool _disposed;

    /// <summary>同步状态变化（开始 / 完成 / 失败），参数包含工作区 Id。</summary>
    public event Action<SyncStatus>? StatusChanged;

    public SyncService(SyncConfigStore? store = null, SyncClient? client = null)
    {
        _store = store ?? new SyncConfigStore();
        _client = client ?? new SyncClient();
    }

    /// <summary>由 .env / 环境变量配置的云端备份服务器地址（SIGNOTE_SYNC_SERVER_URL，兼容 SIGNOTE_SERVER_URL）。</summary>
    public static string GetConfiguredServerUrl()
    {
        string? url = Environment.GetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL");
        if (string.IsNullOrWhiteSpace(url))
            url = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_URL");
        return (url ?? "").Trim();
    }

    public SyncStatus GetStatus(string? workspaceId)
    {
        SyncConfig config = _store.Get();
        SyncBinding? binding = workspaceId is not null && config.Workspaces.TryGetValue(workspaceId, out SyncBinding? b) ? b : null;
        return new SyncStatus
        {
            WorkspaceId = workspaceId,
            LoggedIn = !string.IsNullOrEmpty(config.Token),
            ServerUrl = config.ServerUrl,
            ConfiguredServerUrl = GetConfiguredServerUrl(),
            Username = config.Username,
            AutoSync = config.AutoSync,
            Bound = binding is not null && !string.IsNullOrEmpty(binding.SpaceId),
            SpaceId = binding?.SpaceId,
            SpaceName = binding?.SpaceName,
            Cursor = binding?.Cursor ?? 0,
            LastSyncAt = binding?.LastSyncAt,
            LastError = binding?.LastError,
            LastSummary = binding?.LastSummary,
            Syncing = workspaceId is not null && _syncing.ContainsKey(workspaceId),
        };
    }

    // ------------------------------------------------------------------ 账号

    public Task<SyncAuthResult> LoginAsync(string serverUrl, string username, string password, CancellationToken ct = default) =>
        AuthenticateAsync(serverUrl, username, password, register: false, ct);

    public Task<SyncAuthResult> RegisterAsync(string serverUrl, string username, string password, CancellationToken ct = default) =>
        AuthenticateAsync(serverUrl, username, password, register: true, ct);

    private async Task<SyncAuthResult> AuthenticateAsync(
        string serverUrl, string username, string password, bool register, CancellationToken ct)
    {
        string rawUrl = string.IsNullOrWhiteSpace(serverUrl) ? GetConfiguredServerUrl() : serverUrl;
        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new SyncApiException("invalid_url", "未配置服务器地址，请在 .env 中设置 SIGNOTE_SYNC_SERVER_URL");
        string normalized = SyncClient.NormalizeServerUrl(rawUrl);
        username = (username ?? "").Trim();
        if (username.Length == 0)
            throw new SyncApiException("invalid_username", "请输入用户名");
        if (string.IsNullOrEmpty(password))
            throw new SyncApiException("invalid_password", "请输入密码");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SyncAuthResponseDto auth = register
                ? await _client.RegisterAsync(normalized, username, password, ct).ConfigureAwait(false)
                : await _client.LoginAsync(normalized, username, password, ct).ConfigureAwait(false);

            List<SyncSpaceDto> spaces;
            try
            {
                spaces = await _client.ListSpacesAsync(normalized, auth.Token, ct).ConfigureAwait(false);
            }
            catch
            {
                spaces = [];
            }

            _store.Update(config =>
            {
                bool accountChanged =
                    !string.Equals(config.ServerUrl, normalized, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(config.Username, auth.Username, StringComparison.OrdinalIgnoreCase);
                config.ServerUrl = normalized;
                config.Username = auth.Username;
                config.Token = auth.Token;
                if (accountChanged)
                    config.Workspaces.Clear();
            });

            return new SyncAuthResult
            {
                ServerUrl = normalized,
                Username = auth.Username,
                Spaces = spaces.Select(ToSpaceInfo).ToList(),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        SyncConfig config = _store.Get();
        if (!string.IsNullOrEmpty(config.Token) && !string.IsNullOrEmpty(config.ServerUrl))
        {
            try
            {
                await _client.LogoutAsync(config.ServerUrl, config.Token, ct).ConfigureAwait(false);
            }
            catch
            {
                // 服务端不可达时也允许本地退出
            }
        }
        _store.Update(c =>
        {
            c.Token = "";
            c.Username = "";
            c.Workspaces.Clear();
        });
        RaiseAllStatus();
    }

    public void SetAutoSync(bool enabled)
    {
        _store.Update(c => c.AutoSync = enabled);
    }

    // ------------------------------------------------------------------ 空间

    public async Task<List<SyncSpaceInfo>> ListSpacesAsync(CancellationToken ct = default)
    {
        SyncConfig config = _store.Get();
        RequireLogin(config);
        List<SyncSpaceDto> spaces = await _client.ListSpacesAsync(config.ServerUrl, config.Token, ct).ConfigureAwait(false);
        return spaces.Select(ToSpaceInfo).ToList();
    }

    public async Task<SyncSpaceInfo> CreateSpaceAsync(string name, CancellationToken ct = default)
    {
        SyncConfig config = _store.Get();
        RequireLogin(config);
        SyncSpaceDto space = await _client.CreateSpaceAsync(config.ServerUrl, config.Token, (name ?? "").Trim(), ct).ConfigureAwait(false);
        return ToSpaceInfo(space);
    }

    public void BindSpace(string workspaceId, SyncSpaceInfo space)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            throw new SyncApiException("invalid_workspace", "请先打开文件夹");
        if (space is null || string.IsNullOrWhiteSpace(space.Id))
            throw new SyncApiException("invalid_space", "请选择同步空间");
        _store.Update(c =>
        {
            c.Workspaces[workspaceId] = new SyncBinding
            {
                SpaceId = space.Id,
                SpaceName = space.Name ?? "",
            };
        });
        RaiseStatus(workspaceId);
    }

    public void UnbindSpace(string workspaceId)
    {
        _store.Update(c => c.Workspaces.Remove(workspaceId));
        RaiseStatus(workspaceId);
    }

    // ------------------------------------------------------------------ 同步

    /// <summary>
    /// 自动备份入口：已登录且开启自动备份时，如果当前文件夹还没有绑定备份空间，
    /// 优先复用云端已有空间（同名空间、唯一空间，或本地为空时文件最多的空间，适配新设备登录），
    /// 云端还没有任何空间时才新建，然后立即排队同步拉取云端数据。
    /// </summary>
    public async Task EnsureAutoBackupAsync(string workspaceId, string workspacePath, string workspaceName, CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(workspacePath))
            return;
        SetActiveWorkspace(workspaceId, workspacePath);
        SyncConfig config = _store.Get();
        if (!config.AutoSync || string.IsNullOrEmpty(config.Token) || string.IsNullOrEmpty(config.ServerUrl))
            return;
        if (config.Workspaces.TryGetValue(workspaceId, out SyncBinding? binding) && !string.IsNullOrEmpty(binding.SpaceId))
        {
            ScheduleSync(workspaceId, workspacePath);
            return;
        }
        string name = string.IsNullOrWhiteSpace(workspaceName) ? "我的笔记" : workspaceName.Trim();
        try
        {
            List<SyncSpaceInfo> spaces = await ListSpacesAsync(ct).ConfigureAwait(false);
            SyncSpaceInfo? target = spaces.FirstOrDefault(
                s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target is null && spaces.Count == 1)
                target = spaces[0];
            if (target is null && spaces.Count > 1 && IsLocalWorkspaceEmpty(workspacePath))
                target = spaces.OrderByDescending(s => s.FileCount).First();
            if (target is null)
            {
                // 云端有多个空间且本地已有文件时不自动猜测，避免绑定错空间或重复建空间
                if (spaces.Count > 0)
                    return;
                target = await CreateSpaceAsync(name, ct).ConfigureAwait(false);
            }
            BindSpace(workspaceId, target);
            ScheduleSync(workspaceId, workspacePath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 自动绑定失败时不影响本地使用，下次打开文件夹或保存时重试
        }
    }

    private static bool IsLocalWorkspaceEmpty(string workspacePath)
    {
        try
        {
            return SyncScanner.Scan(workspacePath).Count == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>记录当前活动工作区，并启动定时轮询拉取云端变更，实现自动双向同步。</summary>
    public void SetActiveWorkspace(string workspaceId, string workspacePath)
    {
        if (_disposed)
            return;
        lock (_activeLock)
        {
            _activeWorkspaceId = workspaceId;
            _activeWorkspacePath = workspacePath;
        }
        StartPolling();
    }

    /// <summary>关闭工作区后停止定时轮询。</summary>
    public void ClearActiveWorkspace()
    {
        lock (_activeLock)
        {
            _activeWorkspaceId = null;
            _activeWorkspacePath = null;
        }
    }

    private void StartPolling()
    {
        lock (_activeLock)
        {
            if (_pollTask is not null || _disposed)
                return;
            _pollTask = Task.Run(() => PollLoopAsync(_pollCts.Token));
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed)
        {
            try
            {
                await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            string? workspaceId;
            string? workspacePath;
            lock (_activeLock)
            {
                workspaceId = _activeWorkspaceId;
                workspacePath = _activeWorkspacePath;
            }
            if (string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(workspacePath))
                continue;
            if (_syncing.ContainsKey(workspaceId))
                continue;
            SyncConfig config = _store.Get();
            if (!config.AutoSync || string.IsNullOrEmpty(config.Token) || string.IsNullOrEmpty(config.ServerUrl))
                continue;
            if (!config.Workspaces.TryGetValue(workspaceId, out SyncBinding? binding) || string.IsNullOrEmpty(binding.SpaceId))
                continue;
            if (!Directory.Exists(workspacePath))
                continue;
            try
            {
                await SyncNowAsync(workspaceId, workspacePath, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 错误已记录在绑定状态里，由状态事件通知界面
            }
        }
    }

    /// <summary>延迟触发一次自动同步（防抖）：连续保存只在最后一次变更后同步。</summary>
    public void ScheduleSync(string workspaceId, string workspacePath)
    {
        if (_disposed)
            return;
        SetActiveWorkspace(workspaceId, workspacePath);
        SyncConfig config = _store.Get();
        if (!config.AutoSync || string.IsNullOrEmpty(config.Token))
            return;
        if (!config.Workspaces.TryGetValue(workspaceId, out SyncBinding? binding) || string.IsNullOrEmpty(binding.SpaceId))
            return;

        CancellationTokenSource cts;
        lock (_timerLock)
        {
            if (_timers.TryGetValue(workspaceId, out CancellationTokenSource? old))
            {
                old.Cancel();
                old.Dispose();
            }
            cts = new CancellationTokenSource();
            _timers[workspaceId] = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AutoSyncDebounceMs, cts.Token).ConfigureAwait(false);
                await SyncNowAsync(workspaceId, workspacePath, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 被更新的变更取消或服务已释放
            }
            catch
            {
                // 错误已记录在绑定状态里，由状态事件通知界面
            }
        });
    }

    public async Task<SyncSummary> SyncNowAsync(string workspaceId, string workspacePath, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SyncConfig config = _store.Get();
            RequireLogin(config);
            if (!config.Workspaces.TryGetValue(workspaceId, out SyncBinding? binding) || string.IsNullOrEmpty(binding.SpaceId))
                throw new SyncApiException("not_bound", "当前文件夹尚未绑定同步空间");

            _syncing.TryAdd(workspaceId, 0);
            RaiseStatus(workspaceId);
            try
            {
                SyncSummary summary = await SyncCoreAsync(workspacePath, config, binding, ct).ConfigureAwait(false);
                summary.SyncedAt = DateTimeOffset.UtcNow.ToString("O");
                summary.Cursor = binding.Cursor;
                binding.LastError = null;
                binding.LastSyncAt = summary.SyncedAt;
                binding.LastSummary = summary;
                _store.Update(c =>
                {
                    if (c.Workspaces.TryGetValue(workspaceId, out SyncBinding? saved))
                    {
                        saved.Cursor = binding.Cursor;
                        saved.Files = new Dictionary<string, string>(binding.Files, StringComparer.Ordinal);
                        saved.LastError = null;
                        saved.LastSyncAt = binding.LastSyncAt;
                        saved.LastSummary = summary;
                    }
                });
                return summary;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                string message = ex is SyncApiException ? ex.Message : $"同步失败：{ex.Message}";
                _store.Update(c =>
                {
                    if (c.Workspaces.TryGetValue(workspaceId, out SyncBinding? saved))
                        saved.LastError = message;
                });
                if (ex is SyncApiException api)
                    throw new SyncApiException(api.Code, message);
                throw new SyncApiException("sync_failed", message);
            }
            finally
            {
                _syncing.TryRemove(workspaceId, out _);
                RaiseStatus(workspaceId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SyncSummary> SyncCoreAsync(
        string workspacePath, SyncConfig config, SyncBinding binding, CancellationToken ct)
    {
        var summary = new SyncSummary();
        var manifest = new Dictionary<string, string>(binding.Files, StringComparer.Ordinal);
        long cursor = binding.Cursor;

        for (int round = 0; round < MaxRounds; round++)
        {
            // 扫描与哈希放到线程池，避免在界面线程上读大量文件
            List<LocalSyncFile> local = await Task.Run(() => SyncScanner.Scan(workspacePath), ct).ConfigureAwait(false);
            var localMap = new Dictionary<string, LocalSyncFile>(StringComparer.Ordinal);
            foreach (LocalSyncFile file in local)
                localMap[file.Path] = file;

            // 本地新增 / 修改：与上次同步清单的哈希对比，变化的读取内容并上传
            var changes = new List<SyncChangeDto>();
            foreach (LocalSyncFile file in local)
            {
                if (manifest.TryGetValue(file.Path, out string? known)
                    && string.Equals(known, file.Hash, StringComparison.Ordinal))
                    continue;
                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file.FullPath);
                }
                catch
                {
                    continue;
                }
                string hash = SyncScanner.Sha256Hex(bytes);
                if (manifest.TryGetValue(file.Path, out string? latest) && string.Equals(latest, hash, StringComparison.Ordinal))
                    continue;
                changes.Add(new SyncChangeDto
                {
                    Path = file.Path,
                    Hash = hash,
                    MtimeMs = file.MtimeMs,
                    Deleted = false,
                    ContentBase64 = Convert.ToBase64String(bytes),
                });
            }

            // 本地删除：上次同步清单里有、现在磁盘上没有的文件
            foreach (string path in manifest.Keys.ToList())
            {
                if (!localMap.ContainsKey(path))
                    changes.Add(new SyncChangeDto { Path = path, Hash = "", MtimeMs = 0, Deleted = true });
            }

            int batchCount = Math.Max(1, (changes.Count + BatchSize - 1) / BatchSize);
            var conflictPaths = new HashSet<string>(StringComparer.Ordinal);
            for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
            {
                List<SyncChangeDto> batch = changes.Skip(batchIndex * BatchSize).Take(BatchSize).ToList();
                SyncResponseDto response = await _client.SyncAsync(
                    config.ServerUrl,
                    config.Token,
                    binding.SpaceId,
                    new SyncRequestDto { Cursor = cursor, Changes = batch },
                    ct).ConfigureAwait(false);

                summary.Uploaded += response.AcceptedUploads?.Count ?? 0;
                summary.DeletedRemote += response.AcceptedDeletes?.Count ?? 0;

                // 先按本次提交的变更更新本地清单，再由冲突与拉取结果覆盖
                foreach (SyncChangeDto change in batch)
                {
                    if (change.Deleted)
                        manifest.Remove(change.Path);
                    else
                        manifest[change.Path] = change.Hash;
                }

                foreach (SyncConflictDto conflict in response.Conflicts ?? [])
                {
                    conflictPaths.Add(conflict.Path);
                    ApplyConflict(workspacePath, conflict, manifest, summary);
                }

                foreach (SyncFileDto file in response.Files ?? [])
                {
                    if (conflictPaths.Contains(file.Path) && !file.Deleted)
                    {
                        manifest[file.Path] = file.Hash;
                        continue;
                    }
                    if (file.Deleted)
                    {
                        string full = WorkspaceFileService.ResolvePath(workspacePath, file.Path);
                        if (File.Exists(full))
                        {
                            try
                            {
                                File.Delete(full);
                                summary.DeletedLocal++;
                            }
                            catch
                            {
                                // 删除失败时保留清单记录，下次同步继续尝试
                                continue;
                            }
                        }
                        manifest.Remove(file.Path);
                        continue;
                    }

                    byte[]? bytes = DecodeBase64(file.ContentBase64);
                    if (bytes is null)
                        continue;
                    string hash = SyncScanner.Sha256Hex(bytes);
                    string target = WorkspaceFileService.ResolvePath(workspacePath, file.Path);
                    bool needWrite = true;
                    if (File.Exists(target))
                    {
                        try
                        {
                            if (SyncScanner.Sha256Hex(File.ReadAllBytes(target)) == hash)
                                needWrite = false;
                        }
                        catch
                        {
                            // 读取失败按需要写入处理
                        }
                    }
                    if (needWrite)
                    {
                        string? dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        AtomicFile.WriteAllBytes(target, bytes);
                        summary.Downloaded++;
                    }
                    manifest[file.Path] = file.Hash;
                }

                cursor = response.Cursor;
                binding.Cursor = cursor;
                binding.Files = manifest;
            }

            // 产生了冲突副本时再跑一轮，把冲突副本上传到服务器
            if (conflictPaths.Count == 0)
                break;
        }

        binding.Cursor = cursor;
        binding.Files = manifest;
        return summary;
    }

    private static void ApplyConflict(
        string workspacePath, SyncConflictDto conflict, Dictionary<string, string> manifest, SyncSummary summary)
    {
        byte[]? serverBytes = DecodeBase64(conflict.ServerContentBase64);
        string full = WorkspaceFileService.ResolvePath(workspacePath, conflict.Path);
        if (serverBytes is null)
            return;

        if (File.Exists(full))
        {
            try
            {
                byte[] localBytes = File.ReadAllBytes(full);
                string copyRel = MakeConflictCopyPath(workspacePath, conflict.Path);
                string copyFull = WorkspaceFileService.ResolvePath(workspacePath, copyRel);
                AtomicFile.WriteAllBytes(copyFull, localBytes);
                summary.ConflictFiles.Add(copyRel);
            }
            catch
            {
                // 写冲突副本失败时仍然应用服务端版本，避免卡在冲突状态
            }
        }

        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        AtomicFile.WriteAllBytes(full, serverBytes);
        manifest[conflict.Path] = conflict.ServerHash;
        summary.Conflicts++;
    }

    private static string MakeConflictCopyPath(string root, string relPath)
    {
        int slash = relPath.LastIndexOf('/');
        string dir = slash >= 0 ? relPath[..slash] : "";
        string name = slash >= 0 ? relPath[(slash + 1)..] : relPath;
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        string Build(string suffix) =>
            string.IsNullOrEmpty(dir)
                ? $"{stem} (冲突副本 {stamp}{suffix}){ext}"
                : $"{dir}/{stem} (冲突副本 {stamp}{suffix}){ext}";

        string candidate = Build("");
        int counter = 2;
        while (File.Exists(WorkspaceFileService.ResolvePath(root, candidate)))
        {
            candidate = Build($"-{counter}");
            counter++;
        }
        return candidate;
    }

    private static byte[]? DecodeBase64(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
            return null;
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static SyncSpaceInfo ToSpaceInfo(SyncSpaceDto dto) => new()
    {
        Id = dto.Id,
        Name = dto.Name,
        Rev = dto.Rev,
        FileCount = dto.FileCount,
        CreatedAt = dto.CreatedAt,
    };

    private static void RequireLogin(SyncConfig config)
    {
        if (string.IsNullOrEmpty(config.Token) || string.IsNullOrEmpty(config.ServerUrl))
            throw new SyncApiException("not_logged_in", "尚未登录同步账号");
    }

    private void RaiseStatus(string workspaceId)
    {
        try
        {
            StatusChanged?.Invoke(GetStatus(workspaceId));
        }
        catch
        {
            // 监听方异常不影响同步
        }
    }

    private void RaiseAllStatus()
    {
        try
        {
            StatusChanged?.Invoke(GetStatus(null));
        }
        catch
        {
            // 忽略
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _pollCts.Cancel(); } catch { }
        lock (_timerLock)
        {
            foreach (CancellationTokenSource cts in _timers.Values)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
            _timers.Clear();
        }
        _client.Dispose();
        _gate.Dispose();
        _pollCts.Dispose();
    }
}
