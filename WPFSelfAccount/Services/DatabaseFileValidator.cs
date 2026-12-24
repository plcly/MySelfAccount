using System.IO;
using System.Text;

namespace AvaSlefAccount.Services;

/// <summary>
/// Validates a user-picked database file before the app switches to it:
/// it must be a non-empty plaintext SQLite file and be readable. A file that
/// does not exist yet is accepted as a brand-new database: the switch ignores
/// the missing file and it is created (with schema) on the first login.
/// Write permission, directory access and locks are intentionally NOT probed here;
/// the real SQLite open decides those (SQLite Error 14) so pre-checks can never block
/// a database that the app is actually able to use.
/// </summary>
public static class DatabaseFileValidator
{
    private static readonly byte[] SqlitePlainHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private const int SqliteHeaderSize = 16;

    public static bool TryValidate(string? path, out string normalizedPath, out string error)
    {
        normalizedPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "请选择一个数据库文件。";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"数据库路径无效：{path}";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            // The database does not exist yet: ignore the missing file for now.
            // The first login (AccountService.Init -> EnsureCreated) creates it.
            normalizedPath = fullPath;
            return true;
        }

        byte[] header;
        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length == 0)
            {
                error = $"数据库文件为空：{fullPath}";
                return false;
            }

            // Read-only open: only peek at the SQLite header. Do NOT request write access here.
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            header = new byte[SqliteHeaderSize];
            var read = 0;
            while (read < header.Length)
            {
                var n = stream.Read(header, read, header.Length - read);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            if (read < header.Length)
            {
                error = $"读取数据库文件失败（文件内容不完整）：{fullPath}";
                return false;
            }
        }
        catch (UnauthorizedAccessException)
        {
            error = $"没有读取权限：{fullPath}。请确认当前用户可读取该数据库文件后重试。";
            return false;
        }
        catch (IOException ex)
        {
            error = $"无法读取数据库文件：{fullPath}（{ex.Message}）。请确认文件未被其他程序独占占用。";
            return false;
        }

        if (!HeaderEqualsSqlite(header))
        {
            error = $"{fullPath} 不是明文的 SQLite 数据库文件（文件头不匹配），请选择本应用使用的 .db 文件。";
            return false;
        }

        normalizedPath = fullPath;
        return true;
    }

    private static bool HeaderEqualsSqlite(byte[] header)
    {
        if (header.Length < SqlitePlainHeader.Length)
        {
            return false;
        }

        for (var i = 0; i < SqlitePlainHeader.Length; i++)
        {
            if (header[i] != SqlitePlainHeader[i])
            {
                return false;
            }
        }

        return true;
    }
}
