using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>Identity looks an account up by the name as stored, in lowercase.</summary>
public sealed class UsernameNormalizerTests
{
    [Theory]
    [InlineData("Omar_1", "omar_1")]
    [InlineData("omar_1", "omar_1")]
    [InlineData("OMAR", "omar")]
    public void A_name_that_follows_the_Username_rule_becomes_its_stored_form(string name, string stored)
    {
        Assert.Equal(stored, new UsernameNormalizer().NormalizeName(name));
    }

    [Fact]
    public void A_name_that_breaks_the_rule_is_left_as_it_is()
    {
        // The Kelvin sign is not a "k", so it finds no account.
        Assert.Equal("\u212Aelvin", new UsernameNormalizer().NormalizeName("\u212Aelvin"));
    }
}
