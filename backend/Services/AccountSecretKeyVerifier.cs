using System.Security.Cryptography;
using System.Text;

namespace SafePassage.Api.Services;

public static class AccountSecretKeyVerifier
{
    public static bool Matches(string? storedHash, string? secretKey)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || string.IsNullOrWhiteSpace(secretKey))
            return false;

        try
        {
            var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(secretKey));
            var expectedHash = Convert.FromHexString(storedHash);
            return expectedHash.Length == actualHash.Length
                && CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
