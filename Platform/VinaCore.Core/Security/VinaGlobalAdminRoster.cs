namespace VinaCore.Core.Security;

/// <summary>
/// Pre-hashed Global Admin account descriptor. Strictly rejects plaintext passwords at construction.
/// </summary>
public sealed record VinaGlobalAdminSeed
{
    public VinaGlobalAdminSeed(
        string email,
        string fullName,
        string role,
        string passwordHash,
        string? tenantId = null,
        bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            throw new ArgumentException("Valid admin email is required.", nameof(email));
        }
        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new ArgumentException("FullName is required.", nameof(fullName));
        }
        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("Role is required.", nameof(role));
        }
        if (!VinaPasswordHash.IsValidHashFormat(passwordHash))
        {
            throw new ArgumentException(
                "PasswordHash must be a valid precomputed salted cryptographic hash (plaintext passwords are prohibited).",
                nameof(passwordHash));
        }

        Email = email.Trim().ToLowerInvariant();
        FullName = fullName.Trim();
        Role = role.Trim();
        PasswordHash = passwordHash.Trim();
        TenantId = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId.Trim();
        IsActive = isActive;
    }

    public string Email { get; }
    public string FullName { get; }
    public string Role { get; }
    public string PasswordHash { get; }
    public string? TenantId { get; }
    public bool IsActive { get; }
}

/// <summary>
/// Constant-time global admin roster authenticator using precomputed salted PBKDF2-SHA256 hashes.
/// </summary>
public sealed class VinaGlobalAdminRoster
{
    private static readonly string DummyTimingHash = VinaPasswordHash.HashPassword(Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, VinaGlobalAdminSeed> _seedsByEmail;

    public VinaGlobalAdminRoster(IEnumerable<VinaGlobalAdminSeed> seeds)
    {
        _seedsByEmail = new Dictionary<string, VinaGlobalAdminSeed>(StringComparer.OrdinalIgnoreCase);
        foreach (var seed in seeds)
        {
            _seedsByEmail[seed.Email] = seed;
        }
    }

    public IReadOnlyCollection<VinaGlobalAdminSeed> Entries => _seedsByEmail.Values;

    public VinaGlobalAdminSeed? Authenticate(string? email, string? password)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (!_seedsByEmail.TryGetValue(normalizedEmail, out var seed) || !seed.IsActive)
        {
            // Equalize timing to mitigate user-enumeration side channels
            _ = VinaPasswordHash.VerifyPassword(password, DummyTimingHash);
            return null;
        }

        return VinaPasswordHash.VerifyPassword(password, seed.PasswordHash) ? seed : null;
    }
}
