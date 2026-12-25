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
    private readonly Dictionary<string, string> _activeWorkspaces = new(StringComparer.Ordinal);
    private Task? _pollTask;
    private bool _disposed;

    /// <summary>同步状态变化（开始 / 完成 / 失败），参数包含工作区 Id。</summary>
    public event Action<SyncStatus>? StatusChanged;

    public SyncService(SyncConfigStore? store = null, SyncClient? client = null)
    {
        _store = store ?? new SyncConfigStore();
        _client = client ?? new SyncClient();
    }

    /// <summary>在线版默认的云端备份服务器地址（.env / 环境变量未配置时使用）。</summary>
    public const string DefaultServerUrl = "https://notes.sigxor.cn";

    /// <summary>由 .env / 环境变量配置的云端备份服务器地址（SIGNOTE_SYNC_SERVER_URL，兼容 SIGNOTE_SERVER_URL；未配置时回退在线版默认地址）。</summary>
    public static string GetConfiguredServerUrl()
    {
        string? url = Environment.GetEnvironmentVariable("SIGNOTE_SYNC_SERVER_URL");
        if (string.IsNullOrWhiteSpace(url))
            url = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_URL");
        url = (url ?? "").Trim();
        return url.Length > 0 ? url : DefaultServerUrl;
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
            throw new SyncApiException("invalid_workspace", "请先打开工作区");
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
    /// 自动备份入口：已登录且开启自动备份时，如果当前工作区还没有绑定备份空间，
    /// 只复用与工作区同名的云端空间（用于同一工作区在新设备上恢复数据），
    /// 找不到同名空间时新建一个以工作区命名的空间，避免新建工作区被误绑到其他工作区的空间并拉取无关文件。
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
            // 已经绑定到其他本地工作区的空间不能复用，避免两个工作区共用同一份云端数据
            HashSet<string> boundElsewhere = _store.Get().Workspaces
                .Where(pair => !string.Equals(pair.Key, workspaceId, StringComparison.Ordinal))
                .Select(pair => pair.Value.SpaceId)
                .Where(id => !string.IsNullOrEmpty(id))
                .ToHashSet(StringComparer.Ordinal);
            SyncSpaceInfo? target = spaces.FirstOrDefault(
                s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) && !boundElsewhere.Contains(s.Id));
            if (target is null)
                target = await CreateSpaceAsync(name, ct).ConfigureAwait(false);
            BindSpace(workspaceId, target);
            ScheduleSync(workspaceId, workspacePath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 自动绑定失败时不影响本地使用，下次打开工作区或保存时重试
        }
    }

    /// <summary>记录一个活动工作区，并启动定时轮询拉取云端变更，实现多工作区自动双向同步。</summary>
    public void SetActiveWorkspace(string workspaceId, string workspacePath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(workspacePath))
            return;
        lock (_activeLock)
            _activeWorkspaces[workspaceId] = workspacePath;
        StartPolling();
    }

    /// <summary>移除一个活动工作区的轮询（关闭 / 移除工作区时调用）。</summary>
    public void ClearActiveWorkspace(string workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return;
        lock (_activeLock)
            _activeWorkspaces.Remove(workspaceId);
        lock (_timerLock)
        {
            if (_timers.Remove(workspaceId, out CancellationTokenSource? timer))
            {
                try { timer.Cancel(); } catch { }
                try { timer.Dispose(); } catch { }
            }
        }
    }

    /// <summary>清空全部活动工作区并停止定时轮询。</summary>
    public void ClearActiveWorkspace()
    {
        lock (_activeLock)
            _activeWorkspaces.Clear();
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
            List<KeyValuePair<string, string>> active;
            lock (_activeLock)
                active = _activeWorkspaces.ToList();
            foreach (KeyValuePair<string, string> item in active)
            {
                string workspaceId = item.Key;
                string workspacePath = item.Value;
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
            // 工作区目录不存在（如外接盘未挂载、路径失效）时扫描结果为空，
            // 绝不能把它当成「本地文件全部删除」同步到云端
            if (!Directory.Exists(workspacePath))
                throw new SyncApiException("workspace_missing", "工作区文件夹不存在或无法访问，已跳过同步");

            // 扫描与哈希放到线程池，避免在界面线程上读大量文件
            SyncScanResult scan = await Task.Run(() => SyncScanner.Scan(workspacePath), ct).ConfigureAwait(false);
            List<LocalSyncFile> local = scan.Files;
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

            // 本地删除：上次同步清单里有、现在磁盘上确实没有的文件。
            // 扫描时被跳过（过大 / 被占用 / 读失败 / 路径不合法）或所在目录枚举失败的路径不算删除，
            // 磁盘上仍然存在的文件也绝不当作删除，避免把暂时读不到的文件从云端删掉
            foreach (string path in manifest.Keys.ToList())
            {
                if (localMap.ContainsKey(path))
                    continue;
                if (scan.IsUnavailable(path))
                    continue;
                string full;
                try
                {
                    full = WorkspaceFileService.ResolvePath(workspacePath, path);
                }
                catch
                {
                    continue;
                }
                if (File.Exists(full))
                    continue;
                changes.Add(new SyncChangeDto { Path = path, Hash = "", MtimeMs = 0, Deleted = true });
            }

            int batchCount = Math.Max(1, (changes.Count + BatchSize - 1) / BatchSize);
            var conflictPaths = new HashSet<string>(StringComparer.Ordinal);
            bool needsAnotherRound = false;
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
                    needsAnotherRound = true;
                }

                foreach (SyncFileDto file in response.Files ?? [])
                {
                    if (conflictPaths.Contains(file.Path) && !file.Deleted)
                    {
                        // 冲突已在 ApplyConflict 里处理（写入冲突副本、覆盖服务端版本、更新清单），这里不重复写
                        continue;
                    }
                    if (file.Deleted)
                    {
                        string full = WorkspaceFileService.ResolvePath(workspacePath, file.Path);
                        if (File.Exists(full))
                        {
                            // 本地文件存在：先确认它和上次同步时一致，才允许删除。
                            // 如果本地有尚未上传的改动（扫描之后又保存 / 新建），保留本地文件，
                            // 从清单移除后由下一轮重新上传，避免删掉未同步的内容
                            byte[] localBytes;
                            try
                            {
                                localBytes = File.ReadAllBytes(full);
                            }
                            catch (Exception ex)
                            {
                                throw new SyncApiException("local_read_failed", $"无法读取本地文件，已中止同步以保护数据：{file.Path}（{ex.Message}）");
                            }
                            string localHash = SyncScanner.Sha256Hex(localBytes);
                            string? known = manifest.TryGetValue(file.Path, out string? h) ? h : null;
                            if (known is null || !string.Equals(known, localHash, StringComparison.Ordinal))
                            {
                                manifest.Remove(file.Path);
                                needsAnotherRound = true;
                                continue;
                            }
                            try
                            {
                                File.Delete(full);
                                summary.DeletedLocal++;
                            }
                            catch
                            {
                                // 删除失败（文件被占用等）：保留本地文件，移出清单，下次同步重新上传，不丢数据
                                manifest.Remove(file.Path);
                                needsAnotherRound = true;
                                continue;
                            }
                        }
                        manifest.Remove(file.Path);
                        continue;
                    }

                    byte[]? bytes = DecodeBase64(file.ContentBase64);
                    if (bytes is null)
                    {
                        // 服务端缺少该文件内容（blob 丢失 / 损坏）：本地有文件就保留本地并下一轮重新上传修复，
                        // 绝不覆盖本地；本地也没有时跳过，不阻塞其他文件同步
                        string localTarget = WorkspaceFileService.ResolvePath(workspacePath, file.Path);
                        if (File.Exists(localTarget))
                        {
                            manifest.Remove(file.Path);
                            needsAnotherRound = true;
                        }
                        else
                        {
                            // 本地也没有：不把该路径记为已同步，也不主动发删除，等服务端修复后重新拉取
                            manifest.Remove(file.Path);
                        }
                        continue;
                    }
                    string hash = SyncScanner.Sha256Hex(bytes);
                    string target = WorkspaceFileService.ResolvePath(workspacePath, file.Path);
                    bool needWrite = true;
                    if (File.Exists(target))
                    {
                        byte[] localBytes;
                        try
                        {
                            localBytes = File.ReadAllBytes(target);
                        }
                        catch (Exception ex)
                        {
                            throw new SyncApiException("local_read_failed", $"无法读取本地文件，已中止同步以保护数据：{file.Path}（{ex.Message}）");
                        }
                        string localHash = SyncScanner.Sha256Hex(localBytes);
                        if (string.Equals(localHash, hash, StringComparison.Ordinal))
                        {
                            needWrite = false;
                        }
                        else
                        {
                            // 本地文件与上次同步清单不一致：说明扫描之后本地又有未上传的改动，
                            // 覆盖前先另存冲突副本，确保不丢本地内容
                            string? known = manifest.TryGetValue(file.Path, out string? h) ? h : null;
                            if (known is null || !string.Equals(known, localHash, StringComparison.Ordinal))
                            {
                                string copyRel = MakeConflictCopyPath(workspacePath, file.Path);
                                string copyFull = WorkspaceFileService.ResolvePath(workspacePath, copyRel);
                                AtomicFile.WriteAllBytes(copyFull, localBytes);
                                summary.ConflictFiles.Add(copyRel);
                                summary.Conflicts++;
                                needsAnotherRound = true;
                            }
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

            // 产生了冲突副本 / 保留了本地未同步文件时再跑一轮，把它们上传到服务器
            if (!needsAnotherRound)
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
            // 先完整读出本地内容并写出冲突副本；任何一步失败都中止本次同步（游标不落盘，下次重试），
            // 绝不带着风险去覆盖本地文件
            byte[] localBytes;
            try
            {
                localBytes = File.ReadAllBytes(full);
            }
            catch (Exception ex)
            {
                throw new SyncApiException("conflict_failed", $"读取本地文件失败，已中止同步以保护数据：{conflict.Path}（{ex.Message}）");
            }
            string copyRel = MakeConflictCopyPath(workspacePath, conflict.Path);
            string copyFull = WorkspaceFileService.ResolvePath(workspacePath, copyRel);
            try
            {
                AtomicFile.WriteAllBytes(copyFull, localBytes);
            }
            catch (Exception ex)
            {
                throw new SyncApiException("conflict_failed", $"写入冲突副本失败，已中止同步以保护数据：{copyRel}（{ex.Message}）");
            }
            summary.ConflictFiles.Add(copyRel);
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

        string Build(string suffix)
        {
            // 冲突副本文件名同样要满足服务端 120 字符片段限制，超长时截断原文件名
            int maxStem = Math.Max(1, 120 - suffix.Length - ext.Length);
            string fitted = stem.Length > maxStem ? stem[..maxStem] : stem;
            string fileName = $"{fitted}{suffix}{ext}";
            return string.IsNullOrEmpty(dir) ? fileName : $"{dir}/{fileName}";
        }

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
        // 空字符串是合法的 Base64，表示 0 字节文件；只有 null 才表示服务器未返回内容
        if (base64 is null)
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
