using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Ariri.Core.Admin;

/// <summary>
/// Password hashing with PBKDF2-HMAC-SHA256. Parameters are stored next to each hash so they can be
/// raised later without invalidating existing users.
/// </summary>
public static class PasswordHasher
{
    public const int DefaultIterations = 210_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public readonly record struct HashedPassword(string Hash, string Salt, int Iterations);

    public static HashedPassword Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (iterations < 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations), "Iteration count is too low.");
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var derived = Derive(password, salt, iterations);
        return new HashedPassword(Convert.ToBase64String(derived), Convert.ToBase64String(salt), iterations);
    }

    /// <summary>Constant-time verification. Returns false for malformed stored values.</summary>
    public static bool Verify(string password, string storedHash, string storedSalt, int iterations)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(storedHash) || string.IsNullOrEmpty(storedSalt))
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(storedSalt);
            expected = Convert.FromBase64String(storedHash);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expected.Length != HashBytes || iterations < 1)
        {
            return false;
        }

        var actual = Derive(password, salt, iterations);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashBytes);
}

/// <summary>Password policy for the control plane (spec: at least 8 characters, not trivial).</summary>
public static class PasswordPolicy
{
    public const int MinimumLength = 8;
    public const string DefaultUserName = "admin";
    public const string DefaultPassword = "root";

    public static bool TryValidate(string? userName, string? password, out string error)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            error = "密碼不可為空。";
            return false;
        }

        if (password.Length < MinimumLength)
        {
            error = $"密碼長度至少需 {MinimumLength} 個字元。";
            return false;
        }

        if (string.Equals(password, DefaultPassword, StringComparison.Ordinal))
        {
            error = "不可使用預設密碼。";
            return false;
        }

        if (userName is not null && string.Equals(password, userName, StringComparison.OrdinalIgnoreCase))
        {
            error = "密碼不可與帳號相同。";
            return false;
        }

        if (password.All(char.IsDigit))
        {
            error = "密碼不可全部為數字。";
            return false;
        }

        error = string.Empty;
        return true;
    }
}

/// <summary>Shared secret masking helper for the UI and audit log.</summary>
public static class SecretMask
{
    /// <summary>
    /// Masks a secret for display. Short values are fully masked (a 6-character value like "no2don"
    /// would otherwise be almost entirely readable), longer ones keep a short prefix and suffix so an
    /// operator can tell which value is in place without being able to reconstruct it.
    /// </summary>
    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "<unset>";
        }

        if (value.Length <= 8)
        {
            return new string('*', Math.Max(4, value.Length));
        }

        if (value.Length <= 14)
        {
            return string.Concat(value.AsSpan(0, 2), new string('*', 4), value.AsSpan(value.Length - 2));
        }

        return string.Concat(value.AsSpan(0, 4), new string('*', 5), value.AsSpan(value.Length - 3));
    }
}
