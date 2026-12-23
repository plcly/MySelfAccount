using System.IO;
using System.Security.Cryptography;
using AvaSlefAccount.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AvaSlefAccount.Services;

/// <summary>
/// Local encrypted account store. The storage format matches the original
/// Avalonia implementation: category is plain text and name/key/value are
/// AES-CBC/PKCS7 ciphertext rendered as upper-case hexadecimal.
/// </summary>
public class AccountService
{
    private static readonly Lazy<AccountService> _lazyInstance =
        new(() => new AccountService());

    private AccountService() { }

    public static AccountService Instance => _lazyInstance.Value;

    private AccountDbContext? _context;
    private static readonly CipherMode cipherMode = CipherMode.CBC;
    private static readonly PaddingMode paddingMode = PaddingMode.PKCS7;
    private string _key = string.Empty;
    private string _iv = string.Empty;
    private bool _initialized;

    // The EF Core DbContext is not thread-safe. The sync service may read/write rows while
    // the UI thread also touches the store, so every public operation is serialized through
    // this gate. The gate is only held for the duration of a local DB operation (never
    // across network I/O), so awaiting callers cannot deadlock it.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Unlocks the local account store. Returns false when the key/IV cannot
    /// decrypt the first stored row. An empty database is accepted so a new
    /// installation can create its first account.
    /// </summary>
    public bool Init(string key, string iv)
    {
        if (_initialized)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Key 不能为空。", nameof(key));
        }

        if (iv is null || iv.Length != 16)
        {
            throw new ArgumentException("IV 必须为 16 个字符。", nameof(iv));
        }

        _gate.Wait();
        try
        {
            if (_initialized)
            {
                return true;
            }

            var dbPath = Settings.Instance.DbPath;
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                throw new InvalidOperationException("未配置数据库路径。");
            }

            var directory = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"无法创建数据库目录：{directory}。请检查路径与目录权限。", ex);
                }
            }

            try
            {
                _context ??= new AccountDbContext();
                _context.Database.EnsureCreated();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 14)
            {
                _context?.Dispose();
                _context = null;
                throw new InvalidOperationException(
                    $"无法打开数据库（SQLite 错误 14）：{dbPath}。请确认文件及所在目录可写、未被其他程序独占，并检查磁盘空间后重试。", ex);
            }
            catch
            {
                _context?.Dispose();
                _context = null;
                throw;
            }

            _key = key;
            _iv = iv;
            if (CheckKeyIV())
            {
                _initialized = true;
            }

            return _initialized;
        }
        finally
        {
            _gate.Release();
        }
    }

    private AccountDbContext GetContext()
    {
        if (!_initialized || _context is null)
        {
            throw new InvalidOperationException("账户服务尚未解锁，请先输入正确的 Key 和 IV。");
        }

        return _context;
    }

    private bool CheckKeyIV()
    {
        var context = _context ?? throw new InvalidOperationException("数据库尚未初始化。");
        var first = context.Accounts.AsNoTracking().FirstOrDefault();
        if (first is null)
        {
            // A brand-new database has no ciphertext to validate against.
            return true;
        }

        try
        {
            // Validate every encrypted field. Most importantly, strict UTF-8
            // decoding catches a wrong IV: CBC padding can still be valid when
            // only the IV is wrong because the last block is unaffected.
            var name = EncryptUtils.DecryptStringAES(
                first.AccountName, _key, cipherMode, _iv, paddingMode);
            var key = EncryptUtils.DecryptStringAES(
                first.AccountKey, _key, cipherMode, _iv, paddingMode);
            var value = EncryptUtils.DecryptStringAES(
                first.AccountValue, _key, cipherMode, _iv, paddingMode);
            if (name.Length == 0 || key.Length == 0 || value.Length == 0)
            {
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private Account DecryptAccount(Account account)
    {
        return new Account
        {
            Id = account.Id,
            AccountCategory = account.AccountCategory,
            AccountName = EncryptUtils.DecryptStringAES(
                account.AccountName, _key, cipherMode, _iv, paddingMode),
            AccountKey = EncryptUtils.DecryptStringAES(
                account.AccountKey, _key, cipherMode, _iv, paddingMode),
            AccountValue = EncryptUtils.DecryptStringAES(
                account.AccountValue, _key, cipherMode, _iv, paddingMode)
        };
    }

    private Account EncryptAccount(Account account)
    {
        return new Account
        {
            Id = account.Id,
            AccountCategory = account.AccountCategory,
            AccountName = EncryptUtils.EncryptStringAES(
                account.AccountName, _key, cipherMode, _iv, paddingMode),
            AccountKey = EncryptUtils.EncryptStringAES(
                account.AccountKey, _key, cipherMode, _iv, paddingMode),
            AccountValue = EncryptUtils.EncryptStringAES(
                account.AccountValue, _key, cipherMode, _iv, paddingMode)
        };
    }

    private static Account CloneEncryptedRow(Account source)
    {
        return new Account
        {
            Id = source.Id,
            AccountCategory = source.AccountCategory,
            AccountName = source.AccountName,
            AccountKey = source.AccountKey,
            AccountValue = source.AccountValue
        };
    }

    private static void ApplyEncryptedFields(Account target, Account source)
    {
        target.AccountCategory = source.AccountCategory;
        target.AccountName = source.AccountName;
        target.AccountKey = source.AccountKey;
        target.AccountValue = source.AccountValue;
    }

    private List<Account> ReadAllDecryptedCore()
    {
        var all = GetContext().Accounts.AsNoTracking().ToList();
        var result = new List<Account>(all.Count);
        foreach (var item in all)
        {
            result.Add(DecryptAccount(item));
        }

        return result;
    }

    public async Task<int> AddAccountAsync(Account account)
    {
        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var newAc = EncryptAccount(account);
            context.Accounts.Add(newAc);
            return await context.SaveChangesAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> AddOrUpdateAccountAsync(Account account)
    {
        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var encryptedAc = EncryptAccount(account);
            var dbAc = context.Accounts.FirstOrDefault(p => p.Id == encryptedAc.Id);
            if (dbAc is null)
            {
                context.Accounts.Add(encryptedAc);
            }
            else
            {
                ApplyEncryptedFields(dbAc, encryptedAc);
                context.Accounts.Update(dbAc);
            }

            return await context.SaveChangesAsync() > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAccountAsync(int id)
    {
        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var account = await context.Accounts.FindAsync(id);
            if (account is null)
            {
                return false;
            }

            context.Accounts.Remove(account);
            return await context.SaveChangesAsync() > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public IEnumerable<Account> GetAllAccounts()
    {
        _gate.Wait();
        try
        {
            return ReadAllDecryptedCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    public IEnumerable<Account> SearchAccounts(string? searchText)
    {
        _gate.Wait();
        try
        {
            var all = ReadAllDecryptedCore();
            if (string.IsNullOrWhiteSpace(searchText))
            {
                return all;
            }

            return all.Where(p =>
                p.AccountName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                || p.AccountKey.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                || p.AccountValue.Contains(searchText, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- Sync support (additive; the Accounts table schema is unchanged) ----

    /// <summary>Returns a detached snapshot of every stored row with the encrypted fields still ciphertext.</summary>
    public IReadOnlyList<Account> GetAllEncryptedAccounts()
    {
        _gate.Wait();
        try
        {
            return GetContext().Accounts.AsNoTracking().ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns one decrypted row, or null when the local id no longer exists.</summary>
    public Account? GetAccountById(int id)
    {
        _gate.Wait();
        try
        {
            var row = GetContext().Accounts.AsNoTracking().FirstOrDefault(a => a.Id == id);
            return row is null ? null : DecryptAccount(row);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Encrypts a plaintext account with the current session key/IV, inserts it as a new row
    /// and returns the stored row (ciphertext + generated local Id). Used for conflict copies.
    /// </summary>
    public async Task<Account> InsertPlaintextAccountAsync(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var encrypted = EncryptAccount(account);
            encrypted.Id = 0;
            context.Accounts.Add(encrypted);
            await context.SaveChangesAsync();
            return CloneEncryptedRow(encrypted);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Inserts an already-encrypted row (remote record) ignoring any incoming Id; returns the new local Id.</summary>
    public async Task<int> InsertEncryptedAccountAsync(Account encryptedAccount)
    {
        ArgumentNullException.ThrowIfNull(encryptedAccount);
        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var row = CloneEncryptedRow(encryptedAccount);
            row.Id = 0;
            context.Accounts.Add(row);
            await context.SaveChangesAsync();
            return row.Id;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Overwrites the four stored columns of an existing row. Returns false when the row is missing.</summary>
    public async Task<bool> UpdateEncryptedAccountAsync(Account encryptedAccount)
    {
        ArgumentNullException.ThrowIfNull(encryptedAccount);
        if (encryptedAccount.Id <= 0)
        {
            throw new ArgumentException("本地账户 Id 必须大于 0。", nameof(encryptedAccount));
        }

        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var row = await context.Accounts.FirstOrDefaultAsync(a => a.Id == encryptedAccount.Id);
            if (row is null)
            {
                return false;
            }

            ApplyEncryptedFields(row, encryptedAccount);
            await context.SaveChangesAsync();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Updates the row with the given local Id, or inserts it with that exact Id when it is
    /// missing (used when the local row was deleted while the server still has the record).
    /// </summary>
    public async Task UpsertEncryptedAccountAsync(Account encryptedAccount)
    {
        ArgumentNullException.ThrowIfNull(encryptedAccount);
        if (encryptedAccount.Id <= 0)
        {
            throw new ArgumentException("本地账户 Id 必须大于 0。", nameof(encryptedAccount));
        }

        await _gate.WaitAsync();
        try
        {
            var context = GetContext();
            var row = await context.Accounts.FirstOrDefaultAsync(a => a.Id == encryptedAccount.Id);
            if (row is null)
            {
                row = CloneEncryptedRow(encryptedAccount);
                context.Accounts.Add(row);
            }
            else
            {
                ApplyEncryptedFields(row, encryptedAccount);
            }

            await context.SaveChangesAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// True when the row's encrypted fields can be decrypted with the current session key/IV
    /// into non-empty plaintext fields. Remote rows are validated with this before being merged.
    /// </summary>
    public bool CanDecryptEncryptedAccount(Account encryptedAccount)
    {
        ArgumentNullException.ThrowIfNull(encryptedAccount);
        _gate.Wait();
        try
        {
            if (!_initialized || _context is null)
            {
                throw new InvalidOperationException("账户服务尚未解锁，请先输入正确的 Key 和 IV。");
            }

            try
            {
                var decoded = DecryptAccount(encryptedAccount);
                return decoded.AccountName.Length > 0
                    && decoded.AccountKey.Length > 0
                    && decoded.AccountValue.Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _context?.Dispose();
            _context = null;
            _initialized = false;
            _key = string.Empty;
            _iv = string.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }
}
