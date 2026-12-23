using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AvaSlefAccount.Sync;

/// <summary>Constants shared with the SelfAccount sync protocol v1.</summary>
public static class SyncDefaults
{
    public const string DefaultApiBaseUrl = "http://127.0.0.1:5185";
    public const string SyncEndpointPath = "/api/sync";
    public const string TokenHeaderName = "X-Sync-Token";
    public const int MaxMutationsPerRequest = 500;
    public const int MaxSyncRounds = 3;
    public const int MaxClientIdLength = 128;
    public const int MaxTokenLength = 4096;
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(20);
}

/// <summary>JSON settings for everything exchanged with SelfAccountAPI (camelCase, protocol v1).</summary>
public static class SyncProtocol
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// contentHash = lowercase hex SHA-256 of
    /// UTF8(accountCategory + "\n" + accountNameCipher + "\n" + accountKeyCipher + "\n" + accountValueCipher).
    /// </summary>
    public static string ComputeContentHash(
        string accountCategory,
        string accountNameCipher,
        string accountKeyCipher,
        string accountValueCipher)
    {
        var input = string.Concat(
            accountCategory ?? string.Empty,
            "\n",
            accountNameCipher ?? string.Empty,
            "\n",
            accountKeyCipher ?? string.Empty,
            "\n",
            accountValueCipher ?? string.Empty);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Hash of an encrypted row (as stored in the local Accounts table / sent as ciphertext).</summary>
    public static string ComputeContentHash(AvaSlefAccount.Models.Account encryptedRow)
    {
        ArgumentNullException.ThrowIfNull(encryptedRow);
        return ComputeContentHash(
            encryptedRow.AccountCategory,
            encryptedRow.AccountName,
            encryptedRow.AccountKey,
            encryptedRow.AccountValue);
    }

    /// <summary>Hash of a server record's category + ciphertext fields (same formula as local rows).</summary>
    public static string ComputeContentHash(SyncRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return ComputeContentHash(
            record.AccountCategory ?? string.Empty,
            record.AccountName ?? string.Empty,
            record.AccountKey ?? string.Empty,
            record.AccountValue ?? string.Empty);
    }
}

public sealed class SyncRequest
{
    public string ClientId { get; set; } = string.Empty;
    public List<SyncMutation> Mutations { get; set; } = new();
}

public sealed class SyncMutation
{
    public string MutationId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public int BaseVersion { get; set; }
    public bool Deleted { get; set; }

    // Delete mutations omit the account fields entirely; the protocol allows null/omitted.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountCategory { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountName { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountKey { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountValue { get; set; }
}

public sealed class SyncRecord
{
    public string RecordId { get; set; } = string.Empty;
    public int Version { get; set; }
    public bool Deleted { get; set; }
    public string? AccountCategory { get; set; }
    public string? AccountName { get; set; }
    public string? AccountKey { get; set; }
    public string? AccountValue { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public string? UpdatedByClientId { get; set; }
}

public sealed class SyncMutationResult
{
    public string MutationId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Message { get; set; }
    public SyncRecord? Record { get; set; }
}

public sealed class SyncResponse
{
    public string VaultId { get; set; } = string.Empty;
    public DateTimeOffset? ServerTimeUtc { get; set; }
    public List<SyncMutationResult> Results { get; set; } = new();
    public List<SyncRecord> Records { get; set; } = new();
}

public sealed class SyncErrorResponse
{
    public string? Error { get; set; }
}
