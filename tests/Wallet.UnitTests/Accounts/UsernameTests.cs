using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// The Username rule (BRD 3.1), which an Operator's sign-in name follows too (ADR 0011).
/// </summary>
public sealed class UsernameTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("abcdefghij0123456789")]
    [InlineData("omar_1")]
    [InlineData("___")]
    [InlineData("007")]
    public void A_name_that_follows_the_rule_is_accepted_as_it_is(string name)
    {
        Assert.True(Username.TryNormalize(name, out var username));
        Assert.Equal(name, username);
    }

    [Fact]
    public void Three_characters_is_the_shortest()
    {
        Assert.False(Username.TryNormalize("ab", out _));
        Assert.True(Username.TryNormalize("abc", out _));
    }

    [Fact]
    public void Twenty_characters_is_the_longest()
    {
        Assert.True(Username.TryNormalize(new string('a', 20), out _));
        Assert.False(Username.TryNormalize(new string('a', 21), out _));
    }

    [Theory]
    [InlineData("Omar_1", "omar_1")]
    [InlineData("OMAR_1", "omar_1")]
    [InlineData("ABCDEFGHIJKLMNOPQRST", "abcdefghijklmnopqrst")]
    [InlineData("UVWXYZ", "uvwxyz")]
    public void Capital_letters_become_lowercase(string name, string expected)
    {
        Assert.True(Username.TryNormalize(name, out var username));
        Assert.Equal(expected, username);
    }

    [Fact]
    public void Two_names_that_differ_only_in_capitals_are_the_same_Username()
    {
        Assert.True(Username.TryNormalize("Omar_1", out var first));
        Assert.True(Username.TryNormalize("omar_1", out var second));
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("omar 1")]
    [InlineData(" omar")]
    [InlineData("omar-1")]
    [InlineData("omar.1")]
    [InlineData("josé")]
    [InlineData("JOSÉ")]
    [InlineData("عمر_1")]
    [InlineData("omarع")]
    [InlineData("omar١")] // An Arabic-Indic digit one.
    [InlineData("\u212Aelvin")] // The Kelvin sign, which culture rules would lower to "k".
    [InlineData("\u0130stanbul")] // A capital I with a dot, which culture rules would lower to "i".
    [InlineData("omar\n")]
    public void A_name_with_a_character_outside_the_rule_is_refused(string name)
    {
        Assert.False(Username.TryNormalize(name, out var username));
        Assert.Null(username);
    }

    [Fact]
    public void No_name_is_refused()
    {
        Assert.False(Username.TryNormalize(null, out _));
    }
}
