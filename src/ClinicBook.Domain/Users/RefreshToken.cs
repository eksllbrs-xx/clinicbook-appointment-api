namespace ClinicBook.Domain.Users;

/// <summary>
/// A long-lived, single-use token for getting a new access token.
/// Only a SHA-256 hash of the token is stored, so a database leak does not leak usable tokens.
/// Tokens issued from the same login share a <see cref="FamilyId"/>: if an already-used token
/// is presented again (a sign of theft), the whole family is revoked.
/// </summary>
public sealed class RefreshToken
{
    // Required by EF Core.
    private RefreshToken()
    {
    }

    public RefreshToken(Guid userId, string tokenHash, Guid familyId, DateTime createdUtc, DateTime expiresUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        if (expiresUtc <= createdUtc)
        {
            throw new ArgumentException("Expiry must be after creation.", nameof(expiresUtc));
        }

        Id = Guid.CreateVersion7(createdUtc);
        UserId = userId;
        TokenHash = tokenHash;
        FamilyId = familyId;
        CreatedUtc = createdUtc;
        ExpiresUtc = expiresUtc;
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public Guid FamilyId { get; private set; }

    public DateTime CreatedUtc { get; private set; }

    public DateTime ExpiresUtc { get; private set; }

    public DateTime? UsedUtc { get; private set; }

    public DateTime? RevokedUtc { get; private set; }

    public bool IsExpired(DateTime nowUtc) => nowUtc >= ExpiresUtc;

    public bool IsActive(DateTime nowUtc) => UsedUtc is null && RevokedUtc is null && !IsExpired(nowUtc);
}
