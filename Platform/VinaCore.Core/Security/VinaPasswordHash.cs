using System.Security.Cryptography;
using System.Text;

namespace VinaCore.Core.Security;

/// <summary>
/// Constant-time PBKDF2-SHA256 password hashing and verification utility (100,000+ iterations).
/// Never stores or logs plaintext passwords.
/// </summary>
public static class VinaPasswordHash
{
    public const string SchemePrefix = "$vc-pbkdf2$";
    public const int DefaultIterations = 100_000;
    public const int MinimumIterations = 100_000;
    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;

    public static string HashPassword(string password, int iterations = DefaultIterations)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("Password cannot be empty.", nameof(password));
        }
        if (iterations < MinimumIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                $"Iterations must be at least {MinimumIterations}.");
        }

        Span<byte> salt = stackalloc byte[SaltSizeBytes];
        RandomNumberGenerator.Fill(salt);

        Span<byte> derived = stackalloc byte[HashSizeBytes];
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            derived,
            iterations,
            HashAlgorithmName.SHA256);

        return $"{SchemePrefix}{iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public static bool VerifyPassword(string? password, string? encodedHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(encodedHash))
        {
            return false;
        }

        if (!encodedHash.StartsWith(SchemePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = encodedHash.Split('$', StringSplitOptions.RemoveEmptyEntries);
        // Expected parts: ["vc-pbkdf2", "<iterations>", "<saltB64>", "<hashB64>"]
        if (parts.Length != 4 || !string.Equals(parts[0], "vc-pbkdf2", StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out var iterations) || iterations < MinimumIterations || iterations > 2_000_000)
        {
            return false;
        }

        byte[] salt;
        byte[] expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expectedHash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length < 16 || expectedHash.Length != HashSizeBytes)
        {
            return false;
        }

        Span<byte> actualHash = stackalloc byte[HashSizeBytes];
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            actualHash,
            iterations,
            HashAlgorithmName.SHA256);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    public static bool IsValidHashFormat(string? encodedHash)
    {
        if (string.IsNullOrWhiteSpace(encodedHash)) return false;
        var trimmed = encodedHash.Trim();
        if (trimmed.StartsWith(SchemePrefix, StringComparison.Ordinal))
        {
            var parts = trimmed.Split('$', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4) return false;
            if (!int.TryParse(parts[1], out var iter) || iter < MinimumIterations) return false;
            try
            {
                return Convert.FromBase64String(parts[2]).Length >= 16 &&
                       Convert.FromBase64String(parts[3]).Length >= 32;
            }
            catch
            {
                return false;
            }
        }

        return trimmed.StartsWith("$2a$", StringComparison.Ordinal) ||
               trimmed.StartsWith("$2b$", StringComparison.Ordinal) ||
               trimmed.StartsWith("$argon2id$", StringComparison.Ordinal) ||
               (trimmed.StartsWith("AQAAAA", StringComparison.Ordinal) && trimmed.Length >= 40);
    }
}
