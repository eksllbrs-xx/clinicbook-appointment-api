using System.ComponentModel.DataAnnotations;
using ClinicBook.Domain.Users;

namespace ClinicBook.Api.Features.Auth;

/// <summary>
/// Passwords: 10–128 characters, no forced character classes. Length matters more than
/// complexity rules (NIST SP 800-63B guidance).
/// </summary>
public sealed record RegisterRequest(
    [property: Required, EmailAddress, StringLength(User.EmailMaxLength)] string Email,
    [property: Required, StringLength(128, MinimumLength = 10)] string Password,
    [property: Required, StringLength(User.FullNameMaxLength, MinimumLength = 2)] string FullName);

public sealed record LoginRequest(
    [property: Required, EmailAddress] string Email,
    [property: Required] string Password);

public sealed record RefreshRequest([property: Required] string RefreshToken);

public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresUtc,
    string TokenType = "Bearer");

public sealed record UserResponse(Guid Id, string Email, string FullName, string Role, DateTime CreatedUtc)
{
    public static UserResponse From(User user) =>
        new(user.Id, user.Email, user.FullName, user.Role.ToString(), user.CreatedUtc);
}
