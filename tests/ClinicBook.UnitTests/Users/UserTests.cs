using ClinicBook.Domain.Users;

namespace ClinicBook.UnitTests.Users;

public class UserTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    private static User NewUser() => new("  Ana.Cruz@Example.COM ", " Ana Cruz ", UserRole.Patient, Now);

    [Fact]
    public void Constructor_normalizes_email_and_trims_name()
    {
        var user = NewUser();

        Assert.Equal("ana.cruz@example.com", user.Email);
        Assert.Equal("Ana Cruz", user.FullName);
        Assert.Equal(UserRole.Patient, user.Role);
        Assert.NotEqual(Guid.Empty, user.Id);
    }

    [Fact]
    public void Account_is_not_locked_before_reaching_the_limit()
    {
        var user = NewUser();

        for (var i = 0; i < 4; i++)
        {
            Assert.False(user.RegisterFailedLogin(Now, maxAttempts: 5, Lockout));
        }

        Assert.False(user.IsLockedOut(Now));
        Assert.Equal(4, user.FailedLoginCount);
    }

    [Fact]
    public void Account_locks_on_the_fifth_failure_for_the_lockout_duration()
    {
        var user = NewUser();

        for (var i = 0; i < 4; i++)
        {
            user.RegisterFailedLogin(Now, 5, Lockout);
        }

        Assert.True(user.RegisterFailedLogin(Now, 5, Lockout));
        Assert.True(user.IsLockedOut(Now));
        Assert.True(user.IsLockedOut(Now + Lockout - TimeSpan.FromSeconds(1)));
        Assert.False(user.IsLockedOut(Now + Lockout));
        Assert.Equal(0, user.FailedLoginCount);
    }

    [Fact]
    public void Successful_login_resets_failures_and_lockout()
    {
        var user = NewUser();
        user.RegisterFailedLogin(Now, 1, Lockout);

        user.RegisterSuccessfulLogin();

        Assert.False(user.IsLockedOut(Now));
        Assert.Equal(0, user.FailedLoginCount);
    }
}
