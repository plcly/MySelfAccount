using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AvaSlefAccount.Services;

public class Settings
{
    public const string DatabasePathEnvironmentVariable = "SELFACCOUNT_DB_PATH";

    public const string LegacyDatabasePath = @"C:\z\acSqlite.db";
    private const string LegacySyncSuffix = ".sync.json";
    private const string DefaultDatabaseFileName = "ac.db";
    private const string SettingsFileName = "settings.json";
    private const string SyncStateFileName = "sync.json";

    private static readonly Settings _instance = new();

    private Settings()
    {
        DbPath = ResolveDatabasePath();
    }

    public static Settings Instance => _instance;

    public string DbPath { get; set; } = string.Empty;

    /// <summary>
    /// True when SELFACCOUNT_DB_PATH pins the database; in that case in-app selection is disabled.
    /// </summary>
    public static bool IsEnvironmentOverrideActive =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DatabasePathEnvironmentVariable));

    /// <summary>True when the current database is the built-in default (no external selection).</summary>
    public bool IsDefault =>
        !IsEnvironmentOverrideActive
        && string.Equals(
            Path.GetFullPath(DbPath),
            Path.GetFullPath(DefaultDatabasePath),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Display name (file name only) of the current database.</summary>
    public string DisplayName => Path.GetFileName(DbPath);

    /// <summary>
    /// Built-in default location: ac.db next to the application executable.
    /// SELFACCOUNT_DB_PATH is not applied here.
    /// </summary>
    public static string DefaultDatabasePath => Path.Combine(AppContext.BaseDirectory, DefaultDatabaseFileName);

    /// <summary>settings.json lives next to the application executable (portable, not in AppData).</summary>
    public static string SettingsFilePath => Path.Combine(AppContext.BaseDirectory, SettingsFileName);

    /// <summary>Sync configuration/state (URL, token, clientId, vaultId, links) lives next to the executable too.</summary>
    public static string SyncStateFilePath => Path.Combine(AppContext.BaseDirectory, SyncStateFileName);

    /// <summary>
    /// Resolves the effective database path in priority order:
    /// SELFACCOUNT_DB_PATH environment variable > saved in-app selection > default ac.db in the
    /// application directory. A saved selection whose file no longer exists is ignored so the
    /// app still starts.
    /// </summary>
    public static string ResolveDatabasePath()
    {
        var overridePath = Environment.GetEnvironmentVariable(DatabasePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath.Trim());
        }

        var saved = ReadSavedDatabasePath();
        if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved))
        {
            return saved;
        }

        var defaultPath = DefaultDatabasePath;
        TryImportLegacyDatabase(defaultPath);
        return defaultPath;
    }

    /// <summary>
    /// First-run migration: when the program-directory ac.db does not exist yet but the original
    /// desktop database C:\z\acSqlite.db does, copy a consistent snapshot into ac.db (and its
    /// sidecar sync state) so existing accounts remain available. The legacy file is left untouched;
    /// any failure is ignored and a fresh database is created instead.
    /// </summary>
    private static void TryImportLegacyDatabase(string defaultPath)
    {
        try
        {
            if (File.Exists(defaultPath) || !File.Exists(LegacyDatabasePath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(defaultPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = defaultPath + ".importing-" + Guid.NewGuid().ToString("N");
            try
            {
                var sourceConnectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = LegacyDatabasePath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString();
                var targetConnectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = tempPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                }.ToString();

                using (var source = new SqliteConnection(sourceConnectionString))
                using (var target = new SqliteConnection(targetConnectionString))
                {
                    source.Open();
                    target.Open();
                    source.BackupDatabase(target);
                }

                if (!File.Exists(defaultPath))
                {
                    File.Move(tempPath, defaultPath);
                }

                var legacySyncPath = LegacyDatabasePath + LegacySyncSuffix;
                var targetSyncPath = SyncStateFilePath;
                if (File.Exists(legacySyncPath) && !File.Exists(targetSyncPath))
                {
                    File.Copy(legacySyncPath, targetSyncPath, overwrite: false);
                }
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
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of the partial import file.
                }
            }
        }
        catch (Exception)
        {
            // Importing is a convenience; never block startup if the legacy file is unreadable.
        }
    }

    /// <summary>Reads the persisted in-app selection; returns null when absent or unreadable.</summary>
    public static string? ReadSavedDatabasePath()
    {
        try
        {
            var path = SettingsFilePath;
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("DbPath", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var saved = value.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(saved))
                {
                    return Path.GetFullPath(saved);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            // A damaged settings file must never block startup; fall back to the default database.
        }

        return null;
    }

    /// <summary>
    /// Validates and switches to another plaintext SQLite database file.
    /// The file is opened in place (never copied); a file that does not exist yet is
    /// accepted and created on the first login. Persists the choice on success.
    /// </summary>
    public bool TrySelectDatabase(string path, out string error)
    {
        error = string.Empty;
        if (IsEnvironmentOverrideActive)
        {
            error = $"已通过环境变量 {DatabasePathEnvironmentVariable} 指定数据库，无法在界面中切换。";
            return false;
        }

        if (!DatabaseFileValidator.TryValidate(path, out var normalizedPath, out error))
        {
            return false;
        }

        try
        {
            SaveSelectedDatabasePath(normalizedPath);
        }
        catch (Exception ex)
        {
            error = $"保存数据库选择失败：{ex.Message}";
            return false;
        }

        DbPath = normalizedPath;
        return true;
    }

    /// <summary>Clears the saved selection and returns to the built-in default database.</summary>
    public bool TryResetToDefault(out string error)
    {
        error = string.Empty;
        if (IsEnvironmentOverrideActive)
        {
            error = $"已通过环境变量 {DatabasePathEnvironmentVariable} 指定数据库，无法在界面中切换。";
            return false;
        }

        try
        {
            ClearSavedDatabasePath();
        }
        catch (Exception ex)
        {
            error = $"恢复默认数据库失败：{ex.Message}";
            return false;
        }

        DbPath = DefaultDatabasePath;
        return true;
    }

    private static void SaveSelectedDatabasePath(string path)
    {
        var directory = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var target = SettingsFilePath;
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        var json = JsonSerializer.Serialize(new SettingsDocument { DbPath = path });
        try
        {
            File.WriteAllText(temp, json);
            File.Move(temp, target, overwrite: true);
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
                // Best-effort temp cleanup; the original settings file is untouched.
            }
        }
    }

    private static void ClearSavedDatabasePath()
    {
        var target = SettingsFilePath;
        if (File.Exists(target))
        {
            File.Delete(target);
        }
    }

    private sealed class SettingsDocument
    {
        public string DbPath { get; set; } = string.Empty;
    }
}
