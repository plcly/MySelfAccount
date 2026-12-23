using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AvaSlefAccount.Models;
using AvaSlefAccount.Services;

namespace AvaSlefAccount.Sync;

/// <summary>Outcome of one manual sync run.</summary>
public sealed record SyncResult(bool success, int pushed, int pulled, int conflictCopies, string message);

/// <summary>
/// Record-level offline-first sync client for SelfAccountAPI (see SelfAccountAPI/PROTOCOL.md).
/// The API only ever receives the encrypted local row fields and the plaintext category.
/// Manual sync runs are serialized; a vaultId change while linked aborts before local data is
/// merged. Configuration and links are persisted beside the local database by SyncStateStore.
/// </summary>
public sealed class SyncService : IDisposable
{
    private readonly AccountService _accountService;
    private readonly SyncStateStore _stateStore;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TimeSpan _requestTimeout;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private bool _disposed;

    public SyncService()
        : this(AccountService.Instance, new SyncStateStore())
    {
    }

    public SyncService(SyncStateStore stateStore)
        : this(AccountService.Instance, stateStore)
    {
    }

    /// <summary>Uses an isolated HttpClient built around the supplied handler (for tests or custom transports).</summary>
    public SyncService(
        AccountService accountService,
        SyncStateStore stateStore,
        HttpMessageHandler? handler = null,
        TimeSpan? requestTimeout = null)
        : this(
            accountService,
            stateStore,
            new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan },
            ownsHttpClient: true,
            requestTimeout)
    {
    }

    /// <summary>Uses a caller-owned HttpClient (not disposed by this service).</summary>
    public SyncService(
        AccountService accountService,
        SyncStateStore stateStore,
        HttpClient httpClient,
        TimeSpan? requestTimeout = null)
        : this(accountService, stateStore, httpClient, ownsHttpClient: false, requestTimeout)
    {
    }

    private SyncService(
        AccountService accountService,
        SyncStateStore stateStore,
        HttpClient httpClient,
        bool ownsHttpClient,
        TimeSpan? requestTimeout)
    {
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _ownsHttpClient = ownsHttpClient;
        _requestTimeout = requestTimeout ?? SyncDefaults.DefaultRequestTimeout;
        if (_requestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }
    }

    // ---- Configuration / state ----

    /// <summary>Loads the persisted state (sidecar JSON next to the local DB).</summary>
    public SyncState LoadState()
    {
        return _stateStore.Load();
    }

    /// <summary>Loads the current URL/token values for the sync panel (not validated).</summary>
    public SyncConfig LoadConfig()
    {
        var state = _stateStore.Load();
        return new SyncConfig(
            string.IsNullOrWhiteSpace(state.ApiBaseUrl) ? SyncDefaults.DefaultApiBaseUrl : state.ApiBaseUrl,
            state.SyncToken ?? string.Empty);
    }

    /// <summary>
    /// Persists URL + token, keeping the existing clientId/serverVaultId/links. Returns the
    /// normalized configuration that was saved. Throws ArgumentException with a friendly
    /// message when the configuration is invalid; in that case nothing is written.
    /// </summary>
    public SyncConfig SaveConfig(SyncConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!TryCreateConfig(config.ApiBaseUrl, config.SyncToken, out var normalized, out var error))
        {
            throw new ArgumentException(error, nameof(config));
        }

        var state = _stateStore.Load();
        state.ApiBaseUrl = normalized.ApiBaseUrl;
        state.SyncToken = normalized.SyncToken;
        if (string.IsNullOrWhiteSpace(state.ClientId))
        {
            state.ClientId = Guid.NewGuid().ToString("D");
        }

        _stateStore.Save(state);
        return normalized;
    }

    /// <summary>
    /// Clears the server vault id and every record link while keeping URL/token/clientId.
    /// No local account rows and no server data are touched; the next sync treats local rows
    /// as new (content-hash matching may link identical server records).
    /// </summary>
    public void ResetVaultLink()
    {
        var state = _stateStore.Load();
        state.ServerVaultId = null;
        state.Links = new List<SyncLink>();
        _stateStore.Save(state);
    }

    /// <summary>Validates and normalizes the URL/token pair. No disk or network access.</summary>
    public static bool TryCreateConfig(string? apiBaseUrl, string? syncToken, out SyncConfig config, out string error)
    {
        config = null!;
        if (!TryNormalizeBaseUrl(apiBaseUrl, out var normalizedUrl, out error))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(syncToken))
        {
            error = "请输入 Sync Token。Token 在 API 启动时打印，并保存在 API 数据目录的 api-token.txt 中。";
            return false;
        }

        var token = syncToken.Trim();
        if (token.Length > SyncDefaults.MaxTokenLength)
        {
            error = "Sync Token 过长，请检查是否粘贴了多余内容。";
            return false;
        }

        foreach (var c in token)
        {
            if (char.IsControl(c))
            {
                error = "Sync Token 不能包含换行或控制字符。";
                return false;
            }
        }

        config = new SyncConfig(normalizedUrl, token);
        error = string.Empty;
        return true;
    }

    /// <summary>Accepts an absolute http/https base URL (no query/fragment/userinfo) and removes trailing slashes.</summary>
    public static bool TryNormalizeBaseUrl(string? apiBaseUrl, out string normalizedUrl, out string error)
    {
        normalizedUrl = string.Empty;
        error = string.Empty;
        var text = apiBaseUrl?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            error = "请输入 API Base URL，例如 http://127.0.0.1:5185。";
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "API Base URL 需为 http:// 或 https:// 开头的完整地址，例如 http://127.0.0.1:5185。";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "API Base URL 不能包含 ? 查询参数或 # 片段。";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "API Base URL 不应包含用户名或密码。";
            return false;
        }

        normalizedUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    // ---- Sync ----

    /// <summary>
    /// Runs one manual sync (up to 3 pull/apply/push rounds). Concurrent calls are queued and
    /// executed one after another. User-facing failures are returned as success=false with a
    /// Chinese message instead of throwing; the local account data is preserved.
    /// </summary>
    public async Task<SyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SyncResult(false, 0, 0, 0, "同步已取消。");
        }

        try
        {
            var state = _stateStore.Load();
            if (!TryCreateConfig(state.ApiBaseUrl, state.SyncToken, out var config, out var configError))
            {
                return new SyncResult(false, 0, 0, 0, configError);
            }

            state.ApiBaseUrl = config.ApiBaseUrl;
            state.SyncToken = config.SyncToken;
            if (string.IsNullOrWhiteSpace(state.ClientId))
            {
                state.ClientId = Guid.NewGuid().ToString("D");
            }

            var run = new SyncRun(this, _accountService, _stateStore, state, cancellationToken);
            run.LoadRows();
            return await run.ExecuteAsync().ConfigureAwait(false);
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        _syncGate.Dispose();
    }

    // ---- HTTP ----

    private async Task<SyncResponse> PostAsync(SyncState state, SyncRequest request, CancellationToken ct)
    {
        var baseUrl = state.ApiBaseUrl.TrimEnd('/');
        var endpoint = baseUrl + SyncDefaults.SyncEndpointPath;
        var payload = JsonSerializer.Serialize(request, SyncProtocol.JsonOptions);

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        message.Headers.TryAddWithoutValidation(SyncDefaults.TokenHeaderName, state.SyncToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_requestTimeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await _httpClient
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return InterpretResponse(response, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var seconds = _requestTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
            throw new SyncAbortException(
                $"连接同步服务超时（{seconds} 秒）。请确认已先启动 SelfAccountAPI，并检查 API Base URL 与网络是否可达。");
        }
        catch (HttpRequestException)
        {
            throw new SyncAbortException(
                $"无法连接同步服务（{baseUrl}）。请确认已先启动 SelfAccountAPI，并检查 API Base URL 与网络是否可达。");
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static SyncResponse InterpretResponse(HttpResponseMessage response, string body)
    {
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            throw new SyncAbortException(
                "同步令牌无效或未被接受（HTTP 401）。请核对 API 启动时打印、并保存在 API 数据目录 api-token.txt 中的 Sync Token 后重试。");
        }

        if (status == 400)
        {
            var detail = TryReadError(body);
            throw new SyncAbortException(
                detail.Length == 0
                    ? "同步请求被服务端拒绝（HTTP 400）。"
                    : $"同步请求被服务端拒绝（HTTP 400）：{detail}");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new SyncAbortException($"同步服务返回了 HTTP {status}，请稍后重试。");
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<SyncResponse>(body, SyncProtocol.JsonOptions);
            if (parsed is null)
            {
                throw new SyncAbortException("同步服务返回了空响应，请稍后重试。");
            }

            return parsed;
        }
        catch (JsonException)
        {
            throw new SyncAbortException("同步服务返回了无法解析的响应（不是有效的协议 JSON）。");
        }
    }

    private static string TryReadError(string body)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<SyncErrorResponse>(body, SyncProtocol.JsonOptions);
            var error = parsed?.Error;
            if (string.IsNullOrWhiteSpace(error))
            {
                return string.Empty;
            }

            var singleLine = error.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return singleLine.Length > 200 ? singleLine[..200] + "…" : singleLine;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private sealed class SyncAbortException : Exception
    {
        public SyncAbortException(string message)
            : base(message)
        {
        }
    }

    private sealed record PendingMutation(string Kind, string RecordId, int LocalAccountId, string ContentHash);

    /// <summary>Mutable state for a single sync run: local encrypted snapshot + link index + counters.</summary>
    private sealed class SyncRun
    {
        private readonly SyncService _owner;
        private readonly AccountService _account;
        private readonly SyncStateStore _store;
        private readonly CancellationToken _ct;
        private readonly Dictionary<int, Account> _rows = new();
        private readonly Dictionary<string, SyncLink> _linksByRecordId = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _linkedLocalIds = new();
        private readonly Dictionary<string, PendingMutation> _pending = new(StringComparer.Ordinal);
        private string? _runVaultId;
        private bool _dirty;

        public SyncRun(
            SyncService owner,
            AccountService account,
            SyncStateStore store,
            SyncState state,
            CancellationToken ct)
        {
            _owner = owner;
            _account = account;
            _store = store;
            State = state;
            _ct = ct;
        }

        public SyncState State { get; }
        public int Pushed { get; private set; }
        public int Pulled { get; private set; }
        public int ConflictCopies { get; private set; }

        public void LoadRows()
        {
            _rows.Clear();
            foreach (var row in _account.GetAllEncryptedAccounts())
            {
                _rows[row.Id] = row;
            }

            _linksByRecordId.Clear();
            _linkedLocalIds.Clear();
            var keptLinks = new List<SyncLink>();
            foreach (var link in State.Links)
            {
                if (_linksByRecordId.TryAdd(link.RecordId, link) && _linkedLocalIds.Add(link.LocalAccountId))
                {
                    keptLinks.Add(link);
                }
                else
                {
                    _dirty = true;
                }
            }

            State.Links = keptLinks;
        }

        public async Task<SyncResult> ExecuteAsync()
        {
            try
            {
                var completed = false;
                for (var round = 1; round <= SyncDefaults.MaxSyncRounds && !completed; round++)
                {
                    _ct.ThrowIfCancellationRequested();

                    // 1. Pull everything (empty mutations) and verify the vault first.
                    var pull = await PostAndValidateVaultAsync(new SyncRequest
                    {
                        ClientId = State.ClientId,
                        Mutations = new List<SyncMutation>(),
                    }).ConfigureAwait(false);
                    Persist();

                    ValidateRemoteRecords(pull.Records);

                    // 2. Apply remote records (alive rows + tombstones).
                    await ApplyPullAsync(pull.Records!).ConfigureAwait(false);
                    Persist();

                    // 3. Build local mutations (updates, deletes, creates) for at most 500 records.
                    var mutations = BuildMutations(out var totalPending);
                    if (mutations.Count == 0)
                    {
                        completed = true;
                        break;
                    }

                    // 4. Push, apply results.
                    var push = await PostAndValidateVaultAsync(new SyncRequest
                    {
                        ClientId = State.ClientId,
                        Mutations = mutations,
                    }).ConfigureAwait(false);
                    Persist();

                    var rejection = await ApplyPushResultsAsync(mutations, push).ConfigureAwait(false);
                    Persist();
                    if (rejection is not null)
                    {
                        return new SyncResult(false, Pushed, Pulled, ConflictCopies, rejection);
                    }

                    // 5. Continue: the next round starts with a fresh full pull.
                    _ = totalPending;
                }

                var remaining = completed ? 0 : CountPendingMutations();
                var message = remaining == 0
                    ? Pushed == 0 && Pulled == 0 && ConflictCopies == 0
                        ? "同步完成：本地与同步服务已一致，没有需要同步的变更。"
                        : $"同步完成：推送 {Pushed} 条，拉取 {Pulled} 条，生成冲突副本 {ConflictCopies} 个。"
                    : $"已同步本轮变更：推送 {Pushed} 条，拉取 {Pulled} 条，生成冲突副本 {ConflictCopies} 个；仍有 {remaining} 条本地变更待同步，请再次点击“立即同步”。";
                return new SyncResult(true, Pushed, Pulled, ConflictCopies, message);
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                TryPersistQuietly();
                return new SyncResult(false, Pushed, Pulled, ConflictCopies, "同步已取消，已完成的部分会保留。");
            }
            catch (SyncAbortException ex)
            {
                TryPersistQuietly();
                return new SyncResult(false, Pushed, Pulled, ConflictCopies, ex.Message);
            }
            catch (Exception ex)
            {
                TryPersistQuietly();
                return new SyncResult(false, Pushed, Pulled, ConflictCopies, "同步失败：" + ex.Message);
            }
        }

        private async Task<SyncResponse> PostAndValidateVaultAsync(SyncRequest request)
        {
            var response = await _owner.PostAsync(State, request, _ct).ConfigureAwait(false);
            EnsureVault(response.VaultId);
            return response;
        }

        private void EnsureVault(string? vaultId)
        {
            if (string.IsNullOrWhiteSpace(vaultId))
            {
                throw new SyncAbortException("同步服务没有返回服务端同步库标识（vaultId），已中止同步。");
            }

            if (_runVaultId is not null && !string.Equals(_runVaultId, vaultId, StringComparison.Ordinal))
            {
                throw new SyncAbortException("同步过程中服务端同步库标识发生变化，已中止同步。请稍后重试。");
            }

            if (!string.IsNullOrEmpty(State.ServerVaultId)
                && !string.Equals(State.ServerVaultId, vaultId, StringComparison.Ordinal)
                && State.Links.Count > 0)
            {
                throw new SyncAbortException(
                    "检测到服务端同步库标识（vaultId）已变化：API 数据可能被重建，或连接到了另一个 SelfAccountAPI。同步已中止，本地账户数据已保留，未合并本次服务端记录。请核对 API 地址与数据目录后重试；若确认要改用新的服务端，可在同步面板中“重置同步关联”。");
            }

            if (!string.Equals(State.ServerVaultId, vaultId, StringComparison.Ordinal))
            {
                State.ServerVaultId = vaultId;
                _dirty = true;
            }

            _runVaultId = vaultId;
        }

        private void Persist()
        {
            if (!_dirty)
            {
                return;
            }

            try
            {
                _store.Save(State);
                _dirty = false;
            }
            catch (Exception ex)
            {
                throw new SyncAbortException("无法写入本地同步状态文件：" + ex.Message);
            }
        }

        private void TryPersistQuietly()
        {
            if (!_dirty)
            {
                return;
            }

            try
            {
                _store.Save(State);
                _dirty = false;
            }
            catch (Exception)
            {
                // Best effort only: the sync result already carries the primary failure message.
            }
        }

        // ---- Validation ----

        private void ValidateRemoteRecords(List<SyncRecord>? records)
        {
            if (records is null)
            {
                throw new SyncAbortException("同步服务返回的数据不完整（缺少 records 数组），已中止同步。");
            }

            var seenRecordIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var anyRollback = false;
            foreach (var remote in records)
            {
                if (remote is null || string.IsNullOrWhiteSpace(remote.RecordId) || !Guid.TryParse(remote.RecordId, out _))
                {
                    throw new SyncAbortException("同步服务返回了无效的记录标识（recordId），已中止同步。");
                }

                if (!seenRecordIds.Add(remote.RecordId))
                {
                    throw new SyncAbortException("同步服务返回了重复的记录，已中止同步。");
                }

                if (remote.Version < 0)
                {
                    throw new SyncAbortException("同步服务返回了无效的记录版本号，已中止同步。");
                }

                if (_linksByRecordId.TryGetValue(remote.RecordId, out var link) && remote.Version < link.Version)
                {
                    anyRollback = true;
                }

                if (remote.Deleted)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(remote.AccountCategory)
                    || string.IsNullOrEmpty(remote.AccountName)
                    || string.IsNullOrEmpty(remote.AccountKey)
                    || string.IsNullOrEmpty(remote.AccountValue))
                {
                    throw new SyncAbortException("同步服务返回了缺少必要账户字段的记录，已中止同步，本地数据未改动。");
                }

                var probe = ToLocalEncryptedRow(remote, 0);
                if (!_account.CanDecryptEncryptedAccount(probe))
                {
                    throw new SyncAbortException(
                        "同步服务返回了无法用当前 Key/IV 解密的账户数据，已中止同步，本批服务端记录未写入本地。请确认各设备使用相同的 Key 与 IV。");
                }
            }

            if (anyRollback)
            {
                throw new SyncAbortException(
                    "同步服务返回的记录版本低于本地已同步的版本（疑似服务端回滚），已中止同步，本地数据未改动。");
            }
        }

        // ---- Pull / reconcile ----

        private async Task ApplyPullAsync(List<SyncRecord> records)
        {
            foreach (var remote in records)
            {
                _ct.ThrowIfCancellationRequested();
                if (_linksByRecordId.TryGetValue(remote.RecordId, out var link))
                {
                    if (remote.Version == link.Version)
                    {
                        continue;
                    }

                    if (remote.Version < link.Version)
                    {
                        throw new SyncAbortException("同步服务返回的记录版本低于本地已同步的版本（疑似服务端回滚），已中止同步。");
                    }

                    var localExists = _rows.TryGetValue(link.LocalAccountId, out var localRow);
                    var localHash = localExists ? SyncProtocol.ComputeContentHash(localRow!) : null;
                    var localUnmodified = localExists
                        && string.Equals(localHash, link.ContentHash, StringComparison.Ordinal);
                    if (localUnmodified)
                    {
                        await AdoptServerRecordAsync(link, remote, preserveLocalCopy: false).ConfigureAwait(false);
                    }
                    else if (localExists && !remote.Deleted
                        && string.Equals(localHash, SyncProtocol.ComputeContentHash(remote), StringComparison.Ordinal))
                    {
                        // The local edit converged to exactly the server's new ciphertext: just advance the link.
                        link.Version = remote.Version;
                        link.ContentHash = localHash!;
                        _dirty = true;
                    }
                    else
                    {
                        // Local row has unsynced changes (or was deleted): keep a surviving local row as a copy.
                        await AdoptServerRecordAsync(link, remote, preserveLocalCopy: localExists).ConfigureAwait(false);
                    }
                }
                else
                {
                    if (remote.Deleted)
                    {
                        // Unlinked tombstone: ignore.
                        continue;
                    }

                    var remoteHash = SyncProtocol.ComputeContentHash(remote);
                    Account? candidate = null;
                    foreach (var row in _rows.Values)
                    {
                        if (_linkedLocalIds.Contains(row.Id))
                        {
                            continue;
                        }

                        if (string.Equals(SyncProtocol.ComputeContentHash(row), remoteHash, StringComparison.Ordinal))
                        {
                            candidate = row;
                            break;
                        }
                    }

                    if (candidate is not null)
                    {
                        // Same ciphertext already exists locally and is unmapped: link it, do not duplicate.
                        AddLink(new SyncLink
                        {
                            RecordId = remote.RecordId,
                            LocalAccountId = candidate.Id,
                            Version = remote.Version,
                            ContentHash = remoteHash,
                        });
                    }
                    else
                    {
                        var newLocalId = await _account
                            .InsertEncryptedAccountAsync(ToLocalEncryptedRow(remote, 0))
                            .ConfigureAwait(false);
                        _rows[newLocalId] = ToLocalEncryptedRow(remote, newLocalId);
                        AddLink(new SyncLink
                        {
                            RecordId = remote.RecordId,
                            LocalAccountId = newLocalId,
                            Version = remote.Version,
                            ContentHash = remoteHash,
                        });
                        Pulled++;
                        _dirty = true;
                    }
                }
            }
        }

        /// <summary>
        /// Makes the linked local row match the server record (or removes it for a tombstone/null),
        /// optionally preserving the previous local plaintext as an unmapped conflict copy first.
        /// </summary>
        private async Task AdoptServerRecordAsync(SyncLink link, SyncRecord? remote, bool preserveLocalCopy)
        {
            var localExists = _rows.TryGetValue(link.LocalAccountId, out var localRow);
            if (preserveLocalCopy && localExists)
            {
                await CreateConflictCopyAsync(localRow!.Id).ConfigureAwait(false);
            }

            if (remote is null || remote.Deleted)
            {
                if (localExists)
                {
                    await _account.DeleteAccountAsync(link.LocalAccountId).ConfigureAwait(false);
                    _rows.Remove(link.LocalAccountId);
                    Pulled++;
                    _dirty = true;
                }

                RemoveLink(link);
                return;
            }

            var remoteRow = ToLocalEncryptedRow(remote, link.LocalAccountId);
            if (localExists)
            {
                await _account.UpdateEncryptedAccountAsync(remoteRow).ConfigureAwait(false);
            }
            else
            {
                // Local row was deleted while the server record is alive: restore it under the same local Id.
                await _account.UpsertEncryptedAccountAsync(remoteRow).ConfigureAwait(false);
            }

            _rows[link.LocalAccountId] = remoteRow;
            link.Version = remote.Version;
            link.ContentHash = SyncProtocol.ComputeContentHash(remote);
            Pulled++;
            _dirty = true;
        }

        private async Task CreateConflictCopyAsync(int localAccountId)
        {
            var plain = _account.GetAccountById(localAccountId);
            if (plain is null)
            {
                return;
            }

            var suffix = " (冲突副本 "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + ")";
            var copy = new Account
            {
                Id = 0,
                AccountCategory = plain.AccountCategory,
                AccountName = plain.AccountName + suffix,
                AccountKey = plain.AccountKey,
                AccountValue = plain.AccountValue,
            };

            Account stored;
            try
            {
                stored = await _account.InsertPlaintextAccountAsync(copy).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new SyncAbortException("创建冲突副本失败：" + ex.Message);
            }

            _rows[stored.Id] = stored;
            ConflictCopies++;
            _dirty = true;
        }

        // ---- Mutation building ----

        private List<SyncMutation> BuildMutations(out int totalPending)
        {
            var all = new List<SyncMutation>();
            _pending.Clear();

            foreach (var link in State.Links)
            {
                if (!_rows.TryGetValue(link.LocalAccountId, out var row))
                {
                    var delete = new SyncMutation
                    {
                        MutationId = Guid.NewGuid().ToString("D"),
                        RecordId = link.RecordId,
                        BaseVersion = link.Version,
                        Deleted = true,
                    };
                    all.Add(delete);
                    _pending[delete.MutationId] = new PendingMutation("delete", link.RecordId, link.LocalAccountId, link.ContentHash);
                    continue;
                }

                var hash = SyncProtocol.ComputeContentHash(row);
                if (string.Equals(hash, link.ContentHash, StringComparison.Ordinal))
                {
                    continue;
                }

                var update = new SyncMutation
                {
                    MutationId = Guid.NewGuid().ToString("D"),
                    RecordId = link.RecordId,
                    BaseVersion = link.Version,
                    Deleted = false,
                    AccountCategory = row.AccountCategory,
                    AccountName = row.AccountName,
                    AccountKey = row.AccountKey,
                    AccountValue = row.AccountValue,
                };
                all.Add(update);
                _pending[update.MutationId] = new PendingMutation("update", link.RecordId, link.LocalAccountId, hash);
            }

            foreach (var row in _rows.Values)
            {
                if (_linkedLocalIds.Contains(row.Id))
                {
                    continue;
                }

                var create = new SyncMutation
                {
                    MutationId = Guid.NewGuid().ToString("D"),
                    RecordId = Guid.NewGuid().ToString("D"),
                    BaseVersion = 0,
                    Deleted = false,
                    AccountCategory = row.AccountCategory,
                    AccountName = row.AccountName,
                    AccountKey = row.AccountKey,
                    AccountValue = row.AccountValue,
                };
                all.Add(create);
                _pending[create.MutationId] = new PendingMutation("create", create.RecordId, row.Id, SyncProtocol.ComputeContentHash(row));
            }

            totalPending = all.Count;
            if (all.Count <= SyncDefaults.MaxMutationsPerRequest)
            {
                return all;
            }

            // The protocol allows at most 500 mutations per request; the rest are picked up next round/run.
            var limited = all.Take(SyncDefaults.MaxMutationsPerRequest).ToList();
            var keptIds = new HashSet<string>(limited.Select(m => m.MutationId), StringComparer.Ordinal);
            foreach (var key in _pending.Keys.Where(k => !keptIds.Contains(k)).ToList())
            {
                _pending.Remove(key);
            }

            return limited;
        }

        private int CountPendingMutations()
        {
            // Rebuilds only for counting; generated recordIds are discarded and nothing is persisted here.
            var mutations = BuildMutations(out var total);
            _ = mutations;
            return total;
        }

        // ---- Push result handling ----

        private async Task<string?> ApplyPushResultsAsync(List<SyncMutation> mutations, SyncResponse response)
        {
            if (response.Results is null)
            {
                throw new SyncAbortException("同步服务返回的数据不完整（缺少 results 数组），已中止同步。");
            }

            var resultsByMutationId = new Dictionary<string, SyncMutationResult>(StringComparer.Ordinal);
            foreach (var result in response.Results)
            {
                if (result is null || string.IsNullOrWhiteSpace(result.MutationId))
                {
                    throw new SyncAbortException("同步服务返回了无效的处理结果，已中止同步。");
                }

                if (!resultsByMutationId.TryAdd(result.MutationId, result))
                {
                    throw new SyncAbortException("同步服务返回了重复的处理结果，已中止同步。");
                }
            }

            foreach (var mutation in mutations)
            {
                _ct.ThrowIfCancellationRequested();
                if (!resultsByMutationId.TryGetValue(mutation.MutationId, out var result))
                {
                    throw new SyncAbortException("同步服务返回的处理结果不完整（缺少部分 mutationId），已中止同步。");
                }

                if (!string.IsNullOrEmpty(result.RecordId)
                    && !string.Equals(result.RecordId, mutation.RecordId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new SyncAbortException("同步服务返回的处理结果与提交的记录不匹配，已中止同步。");
                }

                if (!_pending.TryGetValue(mutation.MutationId, out var pending))
                {
                    throw new SyncAbortException("内部同步状态不一致，已中止同步。");
                }

                switch (result.Status?.Trim().ToLowerInvariant())
                {
                    case "accepted":
                        ApplyAccepted(mutation, pending, result.Record);
                        Pushed++;
                        break;
                    case "conflict":
                        await ApplyConflictAsync(mutation, pending, result.Record).ConfigureAwait(false);
                        break;
                    case "rejected":
                        var detail = string.IsNullOrWhiteSpace(result.Message)
                            ? "服务端未给出原因。"
                            : result.Message.Trim().Replace('\r', ' ').Replace('\n', ' ');
                        if (detail.Length > 300)
                        {
                            detail = detail[..300] + "…";
                        }

                        return $"服务端拒绝了 1 条本地变更（记录 {mutation.RecordId}）：{detail} 已停止本次同步。请根据提示修正后重试（本地数据未删除）。";
                    default:
                        throw new SyncAbortException(
                            $"同步服务返回了未知的处理状态“{result.Status}”，已中止同步。");
                }
            }

            return null;
        }

        private void ApplyAccepted(SyncMutation mutation, PendingMutation pending, SyncRecord? record)
        {
            if (mutation.Deleted)
            {
                if (_linksByRecordId.TryGetValue(mutation.RecordId, out var link))
                {
                    RemoveLink(link);
                }

                return;
            }

            var version = record is not null ? record.Version : mutation.BaseVersion + 1;
            var hash = record is not null && !record.Deleted
                ? SyncProtocol.ComputeContentHash(record)
                : pending.ContentHash;

            if (_linksByRecordId.TryGetValue(mutation.RecordId, out var existing))
            {
                existing.LocalAccountId = pending.LocalAccountId;
                existing.Version = Math.Max(existing.Version, version);
                existing.ContentHash = hash;
                if (!State.Links.Contains(existing))
                {
                    State.Links.Add(existing);
                }

                _linkedLocalIds.Add(pending.LocalAccountId);
                _dirty = true;
                return;
            }

            AddLink(new SyncLink
            {
                RecordId = mutation.RecordId,
                LocalAccountId = pending.LocalAccountId,
                Version = version,
                ContentHash = hash,
            });
        }

        private async Task ApplyConflictAsync(SyncMutation mutation, PendingMutation pending, SyncRecord? record)
        {
            if (_linksByRecordId.TryGetValue(mutation.RecordId, out var link))
            {
                var localExists = _rows.TryGetValue(link.LocalAccountId, out var localRow);
                var localHash = localExists ? SyncProtocol.ComputeContentHash(localRow!) : null;
                var localModified = !localExists
                    || !string.Equals(localHash, link.ContentHash, StringComparison.Ordinal);
                var sameAsServer = localExists && record is not null && !record.Deleted
                    && string.Equals(localHash, SyncProtocol.ComputeContentHash(record), StringComparison.Ordinal);

                if (sameAsServer && record is not null)
                {
                    link.Version = record.Version;
                    link.ContentHash = localHash!;
                    _dirty = true;
                }
                else if (!localModified)
                {
                    await AdoptServerRecordAsync(link, record, preserveLocalCopy: false).ConfigureAwait(false);
                }
                else
                {
                    await AdoptServerRecordAsync(link, record, preserveLocalCopy: localExists).ConfigureAwait(false);
                }

                return;
            }

            // A create mutation whose fresh recordId was already occupied by another change.
            if (pending.Kind != "create")
            {
                throw new SyncAbortException("同步服务返回了无法归属的冲突结果，已中止同步。");
            }

            if (record is null)
            {
                throw new SyncAbortException("同步服务返回了缺少服务端记录的冲突结果，已中止同步。");
            }

            var createLocalExists = _rows.TryGetValue(pending.LocalAccountId, out var createLocalRow);
            var createLocalHash = createLocalExists
                ? SyncProtocol.ComputeContentHash(createLocalRow!)
                : null;
            if (createLocalExists && !record.Deleted
                && string.Equals(createLocalHash, SyncProtocol.ComputeContentHash(record), StringComparison.Ordinal))
            {
                AddLink(new SyncLink
                {
                    RecordId = mutation.RecordId,
                    LocalAccountId = pending.LocalAccountId,
                    Version = record.Version,
                    ContentHash = createLocalHash!,
                });
                return;
            }

            if (createLocalExists)
            {
                await CreateConflictCopyAsync(pending.LocalAccountId).ConfigureAwait(false);
            }

            if (record.Deleted)
            {
                if (createLocalExists)
                {
                    await _account.DeleteAccountAsync(pending.LocalAccountId).ConfigureAwait(false);
                    _rows.Remove(pending.LocalAccountId);
                    Pulled++;
                    _dirty = true;
                }

                // No link for a tombstone: the preserved copy (if any) is uploaded as a new record next round.
                return;
            }

            var remoteRow = ToLocalEncryptedRow(record, pending.LocalAccountId);
            if (createLocalExists)
            {
                await _account.UpdateEncryptedAccountAsync(remoteRow).ConfigureAwait(false);
            }
            else
            {
                await _account.UpsertEncryptedAccountAsync(remoteRow).ConfigureAwait(false);
            }

            _rows[pending.LocalAccountId] = remoteRow;
            AddLink(new SyncLink
            {
                RecordId = mutation.RecordId,
                LocalAccountId = pending.LocalAccountId,
                Version = record.Version,
                ContentHash = SyncProtocol.ComputeContentHash(record),
            });
            Pulled++;
            _dirty = true;
        }

        // ---- Link bookkeeping ----

        private void AddLink(SyncLink link)
        {
            if (_linksByRecordId.TryGetValue(link.RecordId, out var existingRecordLink) && !ReferenceEquals(existingRecordLink, link))
            {
                if (existingRecordLink.LocalAccountId != link.LocalAccountId)
                {
                    RemoveLink(existingRecordLink);
                }
                else
                {
                    existingRecordLink.Version = link.Version;
                    existingRecordLink.ContentHash = link.ContentHash;
                    _dirty = true;
                    return;
                }
            }

            var existingLocalLink = State.Links.FirstOrDefault(l =>
                l.LocalAccountId == link.LocalAccountId && !ReferenceEquals(l, link));
            if (existingLocalLink is not null)
            {
                RemoveLink(existingLocalLink);
            }

            if (!State.Links.Contains(link))
            {
                State.Links.Add(link);
            }

            _linksByRecordId[link.RecordId] = link;
            _linkedLocalIds.Add(link.LocalAccountId);
            _dirty = true;
        }

        private void RemoveLink(SyncLink link)
        {
            if (!State.Links.Remove(link))
            {
                return;
            }

            if (_linksByRecordId.TryGetValue(link.RecordId, out var existing) && ReferenceEquals(existing, link))
            {
                _linksByRecordId.Remove(link.RecordId);
            }

            if (!State.Links.Any(l => l.LocalAccountId == link.LocalAccountId))
            {
                _linkedLocalIds.Remove(link.LocalAccountId);
            }

            _dirty = true;
        }

        private static Account ToLocalEncryptedRow(SyncRecord record, int localId)
        {
            return new Account
            {
                Id = localId,
                AccountCategory = record.AccountCategory ?? string.Empty,
                AccountName = record.AccountName ?? string.Empty,
                AccountKey = record.AccountKey ?? string.Empty,
                AccountValue = record.AccountValue ?? string.Empty,
            };
        }
    }
}
