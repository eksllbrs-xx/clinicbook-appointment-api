using ClinicBook.Domain.Users;

namespace ClinicBook.UnitTests.Users;

public class RefreshTokenTests
{
    private static readonly DateTime Created = new(2027, 1, 15, 9, 0, 0, DateTimeKind.Utc);

    private static RefreshToken NewToken() =>
        new(Guid.NewGuid(), "hash", Guid.NewGuid(), Created, Created.AddDays(14));

    [Fact]
    public void New_token_is_active_until_it_expires()
    {
        var token = NewToken();

        Assert.True(token.IsActive(Created));
        Assert.True(token.IsActive(Created.AddDays(14).AddTicks(-1)));
        Assert.False(token.IsActive(Created.AddDays(14)));
        Assert.True(token.IsExpired(Created.AddDays(14)));
    }

    [Fact]
    public void Constructor_rejects_expiry_before_creation()
    {
        Assert.Throws<ArgumentException>(() =>
            new RefreshToken(Guid.NewGuid(), "hash", Guid.NewGuid(), Created, Created));
    }
}
