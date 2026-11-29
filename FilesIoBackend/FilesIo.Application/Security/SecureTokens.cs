using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace FilesIo.Application.Security;

/// <summary>High-entropy opaque identifiers and capabilities.</summary>
public static class SecureTokens
{
    /// <summary>32 random bytes, base64url without padding.</summary>
    public const int TokenLength = 43;

    /// <summary>16 random bytes, base64url without padding.</summary>
    public const int IdLength = 22;

    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string NewId() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    public static byte[] Hash(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    public static bool Matches(string? candidate, byte[] expectedHash)
    {
        ArgumentNullException.ThrowIfNull(expectedHash);
        if (candidate is null || candidate.Length != TokenLength)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Hash(candidate), expectedHash);
    }

    public static bool IsWellFormedToken(string? value) => IsBase64Url(value, TokenLength);

    public static bool IsWellFormedId(string? value) => IsBase64Url(value, IdLength);

    /// <summary>
    /// Object key derived from the share token. A one-way hash, so storage listings and logs
    /// never reveal a usable token, while lookups after an API restart stay deterministic.
    /// </summary>
    public static string ObjectKeyForShareToken(string shareToken) =>
        "files/" + Convert.ToHexStringLower(Hash(shareToken));

    private static bool IsBase64Url(string? value, int length)
    {
        if (value is null || value.Length != length)
        {
            return false;
        }

        foreach (var c in value)
        {
            var valid = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }
}
