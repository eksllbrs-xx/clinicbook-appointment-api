using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ClinicBook.Domain.Users;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicBook.Api.Infrastructure.Auth;

public sealed record AccessToken(string Value, DateTime ExpiresUtc);

public sealed record NewRefreshToken(string Value, string Hash, DateTime ExpiresUtc);

/// <summary>Creates signed JWT access tokens and random refresh tokens.</summary>
public sealed class TokenService(IOptions<JwtOptions> options, TimeProvider time)
{
    public const string RoleClaim = "role";
    public const string NameClaim = "name";

    private readonly JwtOptions _options = options.Value;
    private readonly JsonWebTokenHandler _handler = new();

    public static SymmetricSecurityKey CreateSigningKey(string key) => new(Encoding.UTF8.GetBytes(key));

    public AccessToken CreateAccessToken(User user)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_options.AccessTokenMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(NameClaim, user.FullName),
                new Claim(RoleClaim, user.Role.ToString()),
            ]),
            SigningCredentials = new SigningCredentials(
                CreateSigningKey(_options.SigningKey), SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(_handler.CreateToken(descriptor), expires);
    }

    /// <summary>
    /// 256 bits of randomness, URL-safe. The caller stores only <see cref="NewRefreshToken.Hash"/>.
    /// </summary>
    public NewRefreshToken CreateRefreshToken()
    {
        var value = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var expires = time.GetUtcNow().UtcDateTime.AddDays(_options.RefreshTokenDays);
        return new NewRefreshToken(value, HashRefreshToken(value), expires);
    }

    /// <summary>
    /// A fast hash is fine here (unlike passwords): the input is already 256 random bits,
    /// so it cannot be brute-forced.
    /// </summary>
    public static string HashRefreshToken(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
