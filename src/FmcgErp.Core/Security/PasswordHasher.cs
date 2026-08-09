using System.Security.Cryptography;

namespace FmcgErp.Core.Security;

/// <summary>PBKDF2-HMAC-SHA256 hashing for both passwords and quick-login PINs.</summary>
public static class PasswordHasher
{
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int Iterations = 100_000;

    public static (string Hash, string Salt) Hash(string plainText)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(plainText, salt);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    public static bool Verify(string plainText, string hash, string salt)
    {
        if (string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(salt)) return false;

        try
        {
            var expected = Convert.FromBase64String(hash);
            var actual = Derive(plainText, Convert.FromBase64String(salt));
            // Constant-time compare so a wrong PIN cannot be brute-forced by timing.
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] Derive(string plainText, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(plainText, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
}
