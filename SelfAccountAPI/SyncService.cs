using System.Data;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SelfAccountAPI;

internal sealed class SyncService
{
    private const string RecordColumns =
        "record_id, version, deleted, account_category, account_name, account_key, " +
        "account_value, updated_at_utc, updated_by_client_id, last_mutation_id";

    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SyncService(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 10,
        }.ToString();
    }

    public string VaultId { get; private set; } = string.Empty;

    public void Initialize()
    {
        using var connection = OpenConnection();

        using (var walCommand = connection.CreateCommand())
        {
            walCommand.CommandText = "PRAGMA journal_mode = WAL;";
            walCommand.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction(
            IsolationLevel.Serializable,
            deferred: false);

        using (var metadataCommand = connection.CreateCommand())
        {
            metadataCommand.Transaction = transaction;
            metadataCommand.CommandText =
                """
                CREATE TABLE IF NOT EXISTS metadata (
                    key TEXT NOT NULL PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """;
            metadataCommand.ExecuteNonQuery();
        }

        using (var recordsCommand = connection.CreateCommand())
        {
            recordsCommand.Transaction = transaction;
            recordsCommand.CommandText =
                """
                CREATE TABLE IF NOT EXISTS records (
                    record_id TEXT NOT NULL PRIMARY KEY,
                    version INTEGER NOT NULL CHECK (version >= 1),
                    deleted INTEGER NOT NULL CHECK (deleted IN (0, 1)),
                    account_category TEXT NOT NULL,
                    account_name TEXT NOT NULL,
                    account_key TEXT NOT NULL,
                    account_value TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL,
                    updated_by_client_id TEXT NOT NULL,
                    last_mutation_id TEXT NOT NULL
                );
                """;
            recordsCommand.ExecuteNonQuery();
        }

        using (var insertCommand = connection.CreateCommand())
        {
            insertCommand.Transaction = transaction;
            insertCommand.CommandText =
                "INSERT OR IGNORE INTO metadata (key, value) VALUES ('vaultId', $vaultId);";
            insertCommand.Parameters.AddWithValue("$vaultId", Guid.NewGuid().ToString("D"));
            insertCommand.ExecuteNonQuery();
        }

        using (var selectCommand = connection.CreateCommand())
        {
            selectCommand.Transaction = transaction;
            selectCommand.CommandText = "SELECT value FROM metadata WHERE key = 'vaultId';";
            VaultId = selectCommand.ExecuteScalar() as string
                ?? throw new InvalidOperationException("The database does not contain a vaultId.");
        }

        transaction.Commit();
    }

    public async Task<SyncResponse> ProcessAsync(
        SyncRequest request,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ProcessSerialized(request);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SyncResponse ProcessSerialized(SyncRequest request)
    {
        var serverTimeUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(
            IsolationLevel.Serializable,
            deferred: false);

        var results = new List<SyncResult>(request.Mutations.Count);
        foreach (var mutation in request.Mutations)
        {
            results.Add(ApplyMutation(
                connection,
                transaction,
                request.ClientId,
                mutation,
                serverTimeUtc));
        }

        var records = ReadAllRecords(connection, transaction);
        transaction.Commit();

        return new SyncResponse(VaultId, serverTimeUtc, results, records);
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                PRAGMA foreign_keys = ON;
                PRAGMA busy_timeout = 10000;
                PRAGMA synchronous = FULL;
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SyncResult ApplyMutation(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string clientId,
        ParsedMutation mutation,
        string serverTimeUtc)
    {
        var canonicalRecordId = mutation.RecordId?.ToString("D");
        var existing = canonicalRecordId is null
            ? null
            : FindRecord(connection, transaction, canonicalRecordId);

        // Idempotency takes precedence over field validation. A retry of an
        // already-applied delete, for example, can omit all four account fields.
        if (existing is not null
            && string.Equals(
                existing.LastMutationId,
                mutation.MutationId,
                StringComparison.Ordinal))
        {
            return new SyncResult(
                mutation.MutationId,
                existing.RecordId,
                "accepted",
                null,
                existing.ToResponse());
        }

        if (mutation.ValidationError is not null)
        {
            return new SyncResult(
                mutation.MutationId,
                mutation.ResultRecordId,
                "rejected",
                mutation.ValidationError,
                existing?.ToResponse());
        }

        var recordId = mutation.RecordId!.Value.ToString("D");
        var baseVersion = mutation.BaseVersion!.Value;
        var deleted = mutation.Deleted!.Value;

        if (existing is null)
        {
            if (baseVersion != 0)
            {
                return Conflict(mutation, null);
            }

            var created = deleted
                ? new StoredRecord(
                    recordId,
                    1,
                    true,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    serverTimeUtc,
                    clientId,
                    mutation.MutationId)
                : new StoredRecord(
                    recordId,
                    1,
                    false,
                    mutation.AccountCategory!,
                    mutation.AccountName!,
                    mutation.AccountKey!,
                    mutation.AccountValue!,
                    serverTimeUtc,
                    clientId,
                    mutation.MutationId);

            InsertRecord(connection, transaction, created);
            return new SyncResult(
                mutation.MutationId,
                created.RecordId,
                "accepted",
                null,
                created.ToResponse());
        }

        if (baseVersion != existing.Version)
        {
            return Conflict(mutation, existing);
        }

        var updatedVersion = checked(existing.Version + 1);
        var updated = deleted
            ? new StoredRecord(
                existing.RecordId,
                updatedVersion,
                true,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                serverTimeUtc,
                clientId,
                mutation.MutationId)
            : new StoredRecord(
                existing.RecordId,
                updatedVersion,
                false,
                mutation.AccountCategory!,
                mutation.AccountName!,
                mutation.AccountKey!,
                mutation.AccountValue!,
                serverTimeUtc,
                clientId,
                mutation.MutationId);

        UpdateRecord(connection, transaction, updated);
        return new SyncResult(
            mutation.MutationId,
            updated.RecordId,
            "accepted",
            null,
            updated.ToResponse());
    }

    private static SyncResult Conflict(ParsedMutation mutation, StoredRecord? existing)
    {
        return new SyncResult(
            mutation.MutationId,
            existing?.RecordId ?? mutation.ResultRecordId,
            "conflict",
            null,
            existing?.ToResponse());
    }

    private static StoredRecord? FindRecord(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string recordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {RecordColumns} FROM records WHERE record_id = $recordId;";
        command.Parameters.AddWithValue("$recordId", recordId);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredRecord(reader) : null;
    }

    private static List<RecordResponse> ReadAllRecords(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {RecordColumns} FROM records ORDER BY record_id COLLATE BINARY ASC;";

        using var reader = command.ExecuteReader();
        var records = new List<RecordResponse>();
        while (reader.Read())
        {
            records.Add(ReadStoredRecord(reader).ToResponse());
        }

        return records;
    }

    private static StoredRecord ReadStoredRecord(SqliteDataReader reader)
    {
        return new StoredRecord(
            reader.GetString(0),
            reader.GetInt64(1),
            reader.GetInt64(2) != 0,
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9));
    }

    private static void InsertRecord(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO records (
                record_id, version, deleted, account_category, account_name,
                account_key, account_value, updated_at_utc, updated_by_client_id,
                last_mutation_id)
            VALUES (
                $recordId, $version, $deleted, $accountCategory, $accountName,
                $accountKey, $accountValue, $updatedAtUtc, $updatedByClientId,
                $lastMutationId);
            """;
        BindRecord(command, record);
        command.ExecuteNonQuery();
    }

    private static void UpdateRecord(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StoredRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE records
            SET version = $version,
                deleted = $deleted,
                account_category = $accountCategory,
                account_name = $accountName,
                account_key = $accountKey,
                account_value = $accountValue,
                updated_at_utc = $updatedAtUtc,
                updated_by_client_id = $updatedByClientId,
                last_mutation_id = $lastMutationId
            WHERE record_id = $recordId;
            """;
        BindRecord(command, record);
        command.ExecuteNonQuery();
    }

    private static void BindRecord(SqliteCommand command, StoredRecord record)
    {
        command.Parameters.AddWithValue("$recordId", record.RecordId);
        command.Parameters.AddWithValue("$version", record.Version);
        command.Parameters.AddWithValue("$deleted", record.Deleted ? 1 : 0);
        command.Parameters.AddWithValue("$accountCategory", record.AccountCategory);
        command.Parameters.AddWithValue("$accountName", record.AccountName);
        command.Parameters.AddWithValue("$accountKey", record.AccountKey);
        command.Parameters.AddWithValue("$accountValue", record.AccountValue);
        command.Parameters.AddWithValue("$updatedAtUtc", record.UpdatedAtUtc);
        command.Parameters.AddWithValue("$updatedByClientId", record.UpdatedByClientId);
        command.Parameters.AddWithValue("$lastMutationId", record.LastMutationId);
    }

    private sealed record StoredRecord(
        string RecordId,
        long Version,
        bool Deleted,
        string AccountCategory,
        string AccountName,
        string AccountKey,
        string AccountValue,
        string UpdatedAtUtc,
        string UpdatedByClientId,
        string LastMutationId)
    {
        public RecordResponse ToResponse()
        {
            return new RecordResponse(
                RecordId,
                Version,
                Deleted,
                AccountCategory,
                AccountName,
                AccountKey,
                AccountValue,
                UpdatedAtUtc,
                UpdatedByClientId);
        }
    }
}
