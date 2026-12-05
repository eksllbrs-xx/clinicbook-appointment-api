namespace ClinicBook.Domain.Users;

public enum UserRole
{
    Patient = 0,
    Practitioner = 1,
    Admin = 2,
}

/// <summary>
/// A person who can sign in. Lockout rules live here so they can be unit-tested
/// without a web server or database.
/// </summary>
public sealed class User
{
    public const int EmailMaxLength = 254;
    public const int FullNameMaxLength = 100;

    // Required by EF Core.
    private User()
    {
    }

    public User(string email, string fullName, UserRole role, DateTime createdUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);

        Id = Guid.CreateVersion7(createdUtc);
        Email = NormalizeEmail(email);
        FullName = fullName.Trim();
        Role = role;
        CreatedUtc = createdUtc;
    }

    public Guid Id { get; private set; }

    /// <summary>Stored lower-case and trimmed so lookups are case-insensitive.</summary>
    public string Email { get; private set; } = string.Empty;

    public string FullName { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    public UserRole Role { get; private set; }

    public int FailedLoginCount { get; private set; }

    public DateTime? LockoutEndUtc { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public void SetPasswordHash(string passwordHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);
        PasswordHash = passwordHash;
    }

    public bool IsLockedOut(DateTime nowUtc) => LockoutEndUtc is { } end && end > nowUtc;

    /// <summary>
    /// Records a failed sign-in. After <paramref name="maxAttempts"/> consecutive failures
    /// the account is locked for <paramref name="lockoutDuration"/> and the counter restarts.
    /// </summary>
    /// <returns><c>true</c> if this failure caused a lockout.</returns>
    public bool RegisterFailedLogin(DateTime nowUtc, int maxAttempts, TimeSpan lockoutDuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        FailedLoginCount++;
        if (FailedLoginCount < maxAttempts)
        {
            return false;
        }

        LockoutEndUtc = nowUtc + lockoutDuration;
        FailedLoginCount = 0;
        return true;
    }

    public void RegisterSuccessfulLogin()
    {
        FailedLoginCount = 0;
        LockoutEndUtc = null;
    }
}
