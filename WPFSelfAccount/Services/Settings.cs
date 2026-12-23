using System.IO;

namespace AvaSlefAccount.Services;

public class Settings
{
    public const string DatabasePathEnvironmentVariable = "SELFACCOUNT_DB_PATH";

    private const string LegacyDatabasePath = @"C:\z\acSqlite.db";
    private const string LegacyDatabaseDirectory = @"C:\z";

    private static readonly Settings _instance = new();
    private Settings() { }

    public static Settings Instance => _instance;

    public string DbPath { get; set; } = ResolveDatabasePath();
    public bool HasPathAuthority { get; set; } = true;

    /// <summary>
    /// Keeps the original desktop database location when it is available.
    /// Otherwise uses a per-user data directory. SELFACCOUNT_DB_PATH overrides both.
    /// </summary>
    public static string ResolveDatabasePath()
    {
        var overridePath = Environment.GetEnvironmentVariable(DatabasePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath.Trim());
        }

        if (File.Exists(LegacyDatabasePath) || Directory.Exists(LegacyDatabaseDirectory))
        {
            return LegacyDatabasePath;
        }

        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AvaSlefAccount");
        Directory.CreateDirectory(dataDirectory);
        return Path.Combine(dataDirectory, "acSqlite.db");
    }
}
