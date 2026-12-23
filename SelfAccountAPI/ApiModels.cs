using System.Text.Json;

namespace SelfAccountAPI;

internal static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

internal sealed record HealthResponse(string Status, string Service, int ProtocolVersion);

internal sealed record ErrorResponse(string Error);

internal sealed record RecordResponse(
    string RecordId,
    long Version,
    bool Deleted,
    string AccountCategory,
    string AccountName,
    string AccountKey,
    string AccountValue,
    string UpdatedAtUtc,
    string UpdatedByClientId);

internal sealed record SyncResult(
    string MutationId,
    string RecordId,
    string Status,
    string? Message,
    RecordResponse? Record);

internal sealed record SyncResponse(
    string VaultId,
    string ServerTimeUtc,
    IReadOnlyList<SyncResult> Results,
    IReadOnlyList<RecordResponse> Records);

internal sealed class SyncRequest(string clientId, IReadOnlyList<ParsedMutation> mutations)
{
    public string ClientId { get; } = clientId;

    public IReadOnlyList<ParsedMutation> Mutations { get; } = mutations;
}

internal sealed class ParsedMutation
{
    public required string MutationId { get; init; }

    public required string RawRecordId { get; init; }

    public Guid? RecordId { get; init; }

    public long? BaseVersion { get; init; }

    public bool? Deleted { get; init; }

    public string? AccountCategory { get; init; }

    public string? AccountName { get; init; }

    public string? AccountKey { get; init; }

    public string? AccountValue { get; init; }

    public string? ValidationError { get; init; }

    public string ResultRecordId => RecordId?.ToString("D") ?? RawRecordId;
}
