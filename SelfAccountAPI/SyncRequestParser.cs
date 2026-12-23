using System.Text.Json;

namespace SelfAccountAPI;

internal static class SyncRequestParser
{
    private const int MaxClientIdLength = 128;
    private const int MaxMutationIdLength = 128;
    private const int MaxMutations = 500;
    private const int MaxAccountCategoryLength = 512;
    private const int MaxCiphertextLength = 65536;

    public static bool TryParse(
        JsonElement root,
        out SyncRequest? request,
        out string? error)
    {
        request = null;
        error = null;

        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "Request body must be a JSON object.";
            return false;
        }

        if (!root.TryGetProperty("clientId", out var clientIdElement)
            || clientIdElement.ValueKind != JsonValueKind.String)
        {
            error = "clientId must be a string.";
            return false;
        }

        var clientId = clientIdElement.GetString()!;
        if (clientId.Length == 0 || clientId.Length > MaxClientIdLength)
        {
            error = $"clientId must be non-empty and at most {MaxClientIdLength} characters.";
            return false;
        }

        if (!root.TryGetProperty("mutations", out var mutationsElement)
            || mutationsElement.ValueKind != JsonValueKind.Array)
        {
            error = "mutations must be an array.";
            return false;
        }

        var mutationCount = mutationsElement.GetArrayLength();
        if (mutationCount > MaxMutations)
        {
            error = $"mutations must contain at most {MaxMutations} items.";
            return false;
        }

        var parsedMutations = new List<ParsedMutation>(mutationCount);
        var mutationIds = new HashSet<string>(StringComparer.Ordinal);
        var recordIds = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;

        foreach (var mutationElement in mutationsElement.EnumerateArray())
        {
            if (mutationElement.ValueKind != JsonValueKind.Object)
            {
                error = $"mutations[{index}] must be an object.";
                return false;
            }

            if (!mutationElement.TryGetProperty("mutationId", out var mutationIdElement)
                || mutationIdElement.ValueKind != JsonValueKind.String)
            {
                error = $"mutations[{index}].mutationId must be a string.";
                return false;
            }

            var mutationId = mutationIdElement.GetString()!;

            if (!mutationElement.TryGetProperty("recordId", out var recordIdElement)
                || recordIdElement.ValueKind != JsonValueKind.String)
            {
                error = $"mutations[{index}].recordId must be a string.";
                return false;
            }

            var rawRecordId = recordIdElement.GetString()!;
            Guid? parsedRecordId = Guid.TryParse(rawRecordId, out var guid) ? guid : null;
            var duplicateRecordIdKey = parsedRecordId?.ToString("D") ?? rawRecordId;

            if (!mutationIds.Add(mutationId))
            {
                error = "mutationId values must be unique within a request.";
                return false;
            }

            if (!recordIds.Add(duplicateRecordIdKey))
            {
                error = "recordId values must be unique within a request.";
                return false;
            }

            long? baseVersion = null;
            if (mutationElement.TryGetProperty("baseVersion", out var baseVersionElement)
                && baseVersionElement.ValueKind == JsonValueKind.Number
                && baseVersionElement.TryGetInt64(out var parsedBaseVersion)
                && parsedBaseVersion >= 0)
            {
                baseVersion = parsedBaseVersion;
            }

            bool? deleted = null;
            if (mutationElement.TryGetProperty("deleted", out var deletedElement))
            {
                if (deletedElement.ValueKind == JsonValueKind.True)
                {
                    deleted = true;
                }
                else if (deletedElement.ValueKind == JsonValueKind.False)
                {
                    deleted = false;
                }
            }

            var category = ReadOptionalString(mutationElement, "accountCategory", out var categoryIsString);
            var name = ReadOptionalString(mutationElement, "accountName", out var nameIsString);
            var key = ReadOptionalString(mutationElement, "accountKey", out var keyIsString);
            var value = ReadOptionalString(mutationElement, "accountValue", out var valueIsString);

            string? validationError = GetValidationError(
                mutationId,
                parsedRecordId,
                baseVersion,
                deleted,
                category,
                name,
                key,
                value,
                categoryIsString && nameIsString && keyIsString && valueIsString);

            parsedMutations.Add(new ParsedMutation
            {
                MutationId = mutationId,
                RawRecordId = rawRecordId,
                RecordId = parsedRecordId,
                BaseVersion = baseVersion,
                Deleted = deleted,
                AccountCategory = category,
                AccountName = name,
                AccountKey = key,
                AccountValue = value,
                ValidationError = validationError,
            });

            index++;
        }

        request = new SyncRequest(clientId, parsedMutations);
        return true;
    }

    private static string? ReadOptionalString(
        JsonElement mutation,
        string propertyName,
        out bool isStringOrNull)
    {
        isStringOrNull = true;

        if (!mutation.TryGetProperty(propertyName, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            isStringOrNull = false;
            return null;
        }

        return element.GetString();
    }

    private static string? GetValidationError(
        string mutationId,
        Guid? recordId,
        long? baseVersion,
        bool? deleted,
        string? category,
        string? name,
        string? key,
        string? value,
        bool accountFieldsAreStringsOrNull)
    {
        if (mutationId.Length == 0 || mutationId.Length > MaxMutationIdLength)
        {
            return $"mutationId must be non-empty and at most {MaxMutationIdLength} characters.";
        }

        if (recordId is null)
        {
            return "recordId must be a valid GUID string.";
        }

        if (baseVersion is null)
        {
            return "baseVersion must be a non-negative integer.";
        }

        if (deleted is null)
        {
            return "deleted must be a boolean.";
        }

        if (!accountFieldsAreStringsOrNull)
        {
            return "Account fields must be strings or null.";
        }

        if (deleted == true)
        {
            // Deleted mutations may omit/clear the account fields; the server
            // always stores "" for those four fields in a tombstone.
            return null;
        }

        if (string.IsNullOrEmpty(category) || category.Length > MaxAccountCategoryLength)
        {
            return $"accountCategory must be non-empty and at most {MaxAccountCategoryLength} characters.";
        }

        if (string.IsNullOrEmpty(name) || name.Length > MaxCiphertextLength)
        {
            return $"accountName must be non-empty and at most {MaxCiphertextLength} characters.";
        }

        if (string.IsNullOrEmpty(key) || key.Length > MaxCiphertextLength)
        {
            return $"accountKey must be non-empty and at most {MaxCiphertextLength} characters.";
        }

        if (string.IsNullOrEmpty(value) || value.Length > MaxCiphertextLength)
        {
            return $"accountValue must be non-empty and at most {MaxCiphertextLength} characters.";
        }

        return null;
    }
}
