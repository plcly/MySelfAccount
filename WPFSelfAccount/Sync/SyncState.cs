using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AvaSlefAccount.Services;

namespace AvaSlefAccount.Sync;

/// <summary>Effective configuration entered in the sync panel.</summary>
public sealed record SyncConfig(string ApiBaseUrl, string SyncToken);

/// <summary>Durable local sync state, stored in the application directory as settings-style sync.json.</summary>
public sealed class SyncState
{
    public string ApiBaseUrl { get; set; } = SyncDefaults.DefaultApiBaseUrl;
    public string SyncToken { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string? ServerVaultId { get; set; }
    public List<SyncLink> Links { get; set; } = new();
}

/// <summary>Link between a server record and a local Accounts row (Id).</summary>
public sealed class SyncLink
{
    public string RecordId { get; set; } = string.Empty;
    public int LocalAccountId { get; set; }
    public int Version { get; set; }
    public string ContentHash { get; set; } = string.Empty;
}

/// <summary>
/// Reads/writes the sidecar sync state file. Writes are atomic (temp file + replace in the
/// same directory). A missing file yields a fresh default state; a corrupt file is backed
/// up to "&lt;state&gt;.corrupt-&lt;timestamp&gt;" and a fresh default state is returned so the
/// application can still start and the local account database is never touched.
/// The state contains the sync token; it is never echoed in exception messages or logs.
/// </summary>
public sealed class SyncStateStore
{
    private readonly string? _explicitPath;

    public SyncStateStore(string? statePath = null)
    {
        _explicitPath = string.IsNullOrWhiteSpace(statePath) ? null : Path.GetFullPath(statePath);
    }

    /// <summary>Resolves the state path: explicit path for tests, otherwise sync.json in the application directory.</summary>
    public string StatePath => _explicitPath ?? Settings.SyncStateFilePath;

    /// <summary>Non-null when the last Load recovered from a corrupt/half-written state file.</summary>
    public string? LastLoadWarning { get; private set; }

    public SyncState Load()
    {
        LastLoadWarning = null;
        var path = StatePath;
        TryMigrateLegacyState(path);
        SyncState state;
        if (!File.Exists(path))
        {
            state = CreateDefault();
        }
        else
        {
            try
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<SyncState>(json, SyncProtocol.JsonOptions);
                state = loaded is null ? CreateDefault() : Normalize(loaded);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Never discard the old file: keep a backup next to it, then start with defaults.
                var backup = TryBackupCorruptFile(path);
                LastLoadWarning = backup is null
                    ? "同步配置文件无法读取，已使用默认配置。原文件保持不变。"
                    : $"同步配置文件无法读取，已使用默认配置。原文件已备份为 {Path.GetFileName(backup)}。";
                state = CreateDefault();
            }
        }

        return state;
    }

    public void Save(SyncState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var path = StatePath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(state, SyncProtocol.JsonOptions);
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of the temp file; the original state file is still intact.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Creates an empty state with a new client id (not persisted until Save is called).</summary>
    public static SyncState CreateDefault()
    {
        return new SyncState
        {
            ApiBaseUrl = SyncDefaults.DefaultApiBaseUrl,
            SyncToken = string.Empty,
            ClientId = Guid.NewGuid().ToString("D"),
            ServerVaultId = null,
            Links = new List<SyncLink>(),
        };
    }

    /// <summary>Repairs partial/invalid content (null strings, duplicate links, missing client id) without failing.</summary>
    public static SyncState Normalize(SyncState state)
    {
        state.ApiBaseUrl = string.IsNullOrWhiteSpace(state.ApiBaseUrl)
            ? SyncDefaults.DefaultApiBaseUrl
            : state.ApiBaseUrl.Trim();
        state.SyncToken = state.SyncToken?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(state.ClientId))
        {
            state.ClientId = Guid.NewGuid().ToString("D");
        }

        state.ClientId = state.ClientId.Trim();
        if (state.ClientId.Length > SyncDefaults.MaxClientIdLength)
        {
            state.ClientId = state.ClientId[..SyncDefaults.MaxClientIdLength];
        }

        if (string.IsNullOrWhiteSpace(state.ServerVaultId))
        {
            state.ServerVaultId = null;
        }

        var normalizedLinks = new List<SyncLink>();
        var seenRecordIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenLocalIds = new HashSet<int>();
        foreach (var link in state.Links ?? new List<SyncLink>())
        {
            if (link is null
                || string.IsNullOrWhiteSpace(link.RecordId)
                || link.LocalAccountId <= 0
                || link.Version < 0
                || string.IsNullOrEmpty(link.ContentHash))
            {
                continue;
            }

            if (!seenRecordIds.Add(link.RecordId) || !seenLocalIds.Add(link.LocalAccountId))
            {
                continue;
            }

            normalizedLinks.Add(new SyncLink
            {
                RecordId = link.RecordId,
                LocalAccountId = link.LocalAccountId,
                Version = link.Version,
                ContentHash = link.ContentHash,
            });
        }

        state.Links = normalizedLinks;
        return state;
    }

    /// <summary>
    /// One-time migration: older builds stored sync state beside the database as
    /// &lt;DbPath&gt;.sync.json. When the new program-directory sync.json does not exist yet,
    /// copy the first legacy state file found so URL/token/vault links are preserved.
    /// </summary>
    private static void TryMigrateLegacyState(string targetPath)
    {
        try
        {
            if (File.Exists(targetPath))
            {
                return;
            }

            var candidates = new[]
            {
                Settings.DefaultDatabasePath + ".sync.json",
                Settings.Instance.DbPath + ".sync.json",
                Settings.LegacyDatabasePath + ".sync.json",
            };

            foreach (var candidate in candidates)
            {
                var source = Path.GetFullPath(candidate);
                if (string.Equals(source, Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(source))
                {
                    continue;
                }

                var directory = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var temp = targetPath + ".migrating-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(source, temp, overwrite: true);
                    if (!File.Exists(targetPath))
                    {
                        File.Move(temp, targetPath);
                    }
                }
                finally
                {
                    try
                    {
                        if (File.Exists(temp))
                        {
                            File.Delete(temp);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Migration is best-effort; a fresh default state is used if the old file is unreadable.
        }
    }

    private static string? TryBackupCorruptFile(string path)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backup = path + ".corrupt-" + stamp;
            var suffix = 1;
            while (File.Exists(backup))
            {
                backup = path + ".corrupt-" + stamp + "-" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                suffix++;
            }

            File.Move(path, backup);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
