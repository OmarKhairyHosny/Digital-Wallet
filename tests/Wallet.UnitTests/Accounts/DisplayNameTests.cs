using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// The Display Name rule (decision 12): 1 to 50 characters with no line breaks or control characters.
/// </summary>
public sealed class DisplayNameTests
{
    [Theory]
    [InlineData("O")]
    [InlineData("Omar Khairy")]
    [InlineData("عمر خيري")]
    [InlineData("José 🙂")]
    public void A_name_that_follows_the_rule_is_valid(string name)
    {
        Assert.True(DisplayName.IsValid(name));
    }

    [Fact]
    public void One_to_fifty_characters_is_valid()
    {
        Assert.False(DisplayName.IsValid(""));
        Assert.True(DisplayName.IsValid("a"));
        Assert.True(DisplayName.IsValid(new string('a', 50)));
        Assert.False(DisplayName.IsValid(new string('a', 51)));
    }

    [Fact]
    public void Characters_are_counted_as_the_database_counts_them_not_as_UTF_16_units()
    {
        // Each emoji is one character but two UTF-16 units.
        Assert.True(DisplayName.IsValid(string.Concat(Enumerable.Repeat("🙂", 50))));
        Assert.False(DisplayName.IsValid(string.Concat(Enumerable.Repeat("🙂", 51))));
    }

    [Theory]
    [InlineData("Omar\nKhairy")]
    [InlineData("Omar\rKhairy")]
    [InlineData("Omar\tKhairy")]
    [InlineData("Omar\u0000")]
    [InlineData("Omar\u007F")]
    [InlineData("Omar\u0085")]
    [InlineData("Omar\u2028Khairy")]
    [InlineData("Omar\u2029Khairy")]
    public void A_name_with_a_line_break_or_a_control_character_is_invalid(string name)
    {
        Assert.False(DisplayName.IsValid(name));
    }

    [Fact]
    public void No_name_is_invalid()
    {
        Assert.False(DisplayName.IsValid(null));
    }
}
