using Wallet.Accounts;
using Wallet.UnitTests.Api;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// Creating an account: a Holder or an Operator, with its name in lowercase and its time
/// from the app's clock (ADRs 0011, 0014).
/// </summary>
public sealed class AccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(Now);

    [Fact]
    public void A_Holder_has_its_Username_in_lowercase_its_Display_Name_and_the_clock_s_time()
    {
        var holder = Account.CreateHolder("Omar_1", "Omar Khairy", _clock);

        Assert.Equal(AccountKind.Holder, holder.Kind);
        Assert.Equal("omar_1", holder.UserName);
        Assert.Equal("Omar Khairy", holder.DisplayName);
        Assert.Equal(Now, holder.CreatedAt);
    }

    [Fact]
    public void An_Operator_has_its_sign_in_name_in_lowercase_and_no_Display_Name()
    {
        var @operator = Account.CreateOperator("Support_1", _clock);

        Assert.Equal(AccountKind.Operator, @operator.Kind);
        Assert.Equal("support_1", @operator.UserName);
        Assert.Null(@operator.DisplayName);
        Assert.Equal(Now, @operator.CreatedAt);
    }

    [Theory]
    [InlineData("om")]
    [InlineData("omar-1")]
    public void A_name_that_breaks_the_rule_is_refused(string name)
    {
        Assert.Throws<ArgumentException>("username", () => Account.CreateHolder(name, "Omar", _clock));
        Assert.Throws<ArgumentException>("signInName", () => Account.CreateOperator(name, _clock));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Omar\nKhairy")]
    public void A_Holder_without_a_valid_Display_Name_is_refused(string displayName)
    {
        Assert.Throws<ArgumentException>("displayName", () => Account.CreateHolder("omar_1", displayName, _clock));
    }

    [Fact]
    public void There_are_two_kinds_and_no_third()
    {
        Assert.Equal([AccountKind.Holder, AccountKind.Operator], Enum.GetValues<AccountKind>());
    }
}
