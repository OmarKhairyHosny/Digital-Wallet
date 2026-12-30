using System.Buffers.Text;
using Wallet.Accounts;
using Wallet.UnitTests.Api;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// An Operator's one-time password is made like a session token, prints as <c>[redacted]</c>,
/// and is kept only as the hash Identity's password hasher makes ("Decisions for M2" on #1).
/// </summary>
public sealed class OneTimePasswordTests
{
    private static readonly TestClock Clock = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_one_time_password_is_32_random_bytes_as_base64url_text_and_prints_redacted()
    {
        var password = OneTimePassword.Create();

        Assert.Equal(32, Base64Url.DecodeFromChars(password.Reveal()).Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", password.Reveal());
        Assert.Equal(SensitiveValue.Redacted, password.ToString());
        Assert.NotEqual(password.Reveal(), OneTimePassword.Create().Reveal());
    }

    [Fact]
    public void A_one_time_password_is_valid_for_24_hours()
    {
        Assert.Equal(TimeSpan.FromHours(24), OneTimePassword.Validity);
    }

    [Fact]
    public void The_hash_does_not_hold_the_password_and_is_salted_each_time()
    {
        var account = Account.CreateOperator("operator_one", Clock);
        var password = OneTimePassword.Create();

        var hash = OneTimePassword.Hash(account, password);

        Assert.DoesNotContain(password.Reveal(), hash, StringComparison.Ordinal);
        Assert.NotEqual(hash, OneTimePassword.Hash(account, password));
    }

    [Fact]
    public void An_account_with_no_password_matches_nothing()
    {
        var account = Account.CreateOperator("operator_one", Clock);

        Assert.False(OneTimePassword.Matches(account, OneTimePassword.Create()));
        Assert.Null(account.PasswordHash);
        Assert.False(account.MustChangePassword);
        Assert.False(account.IsRemoved);
    }
}
