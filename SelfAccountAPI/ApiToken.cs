using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace SelfAccountAPI;

internal sealed class ApiToken
{
    private readonly byte[] _expected;

    public ApiToken(string value)
    {
        _expected = Encoding.UTF8.GetBytes(value);
    }

    public bool Matches(StringValues values)
    {
        if (values.Count != 1)
        {
            return false;
        }

        var supplied = values[0];
        if (string.IsNullOrEmpty(supplied))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(supplied),
            _expected);
    }
}

internal sealed record TokenLoadResult(string Token, bool Generated, string? FilePath);

internal static class TokenLoader
{
    private const string TokenFileName = "api-token.txt";

    public static TokenLoadResult LoadOrCreate(string dataDirectory)
    {
        var environmentToken = Environment.GetEnvironmentVariable("SELFACCOUNT_SYNC_TOKEN");
        if (!string.IsNullOrWhiteSpace(environmentToken))
        {
            return new TokenLoadResult(environmentToken.Trim(), false, null);
        }

        var tokenPath = Path.Combine(dataDirectory, TokenFileName);
        if (File.Exists(tokenPath))
        {
            var existingToken = File.ReadAllText(tokenPath).Trim();
            if (!string.IsNullOrWhiteSpace(existingToken))
            {
                return new TokenLoadResult(existingToken, false, tokenPath);
            }
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        File.WriteAllText(tokenPath, token + Environment.NewLine, new UTF8Encoding(false));

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return new TokenLoadResult(token, true, tokenPath);
    }
}
