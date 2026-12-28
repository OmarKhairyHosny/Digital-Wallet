using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// The password rule (decision 11): 12 to 128 characters, with no required character types.
/// </summary>
public sealed class PasswordTests
{
    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void Twelve_to_128_characters_is_valid(int length, bool valid)
    {
        Assert.Equal(valid, Password.IsValid(new SensitiveValue(new string('a', length))));
    }

    [Theory]
    [InlineData("aaaaaaaaaaaa")]
    [InlineData("123456789012")]
    [InlineData("            ")]
    [InlineData("كلمة مرور طويلة")]
    public void No_character_type_is_required(string password)
    {
        Assert.True(Password.IsValid(new SensitiveValue(password)));
    }

    [Fact]
    public void Characters_are_counted_as_code_points_not_as_UTF_16_units()
    {
        // Each emoji is one character but two UTF-16 units.
        Assert.False(Password.IsValid(new SensitiveValue(string.Concat(Enumerable.Repeat("🙂", 11)))));
        Assert.True(Password.IsValid(new SensitiveValue(string.Concat(Enumerable.Repeat("🙂", 128)))));
        Assert.False(Password.IsValid(new SensitiveValue(string.Concat(Enumerable.Repeat("🙂", 129)))));
    }

    [Fact]
    public void No_password_is_not_valid()
    {
        Assert.False(Password.IsValid(null));
    }
}
