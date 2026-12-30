using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// Recovery codes (ADR 0010): 10 different codes in Identity's form, kept as SHA-256 hashes.
/// </summary>
public sealed class RecoveryCodesTests
{
    [Fact]
    public void An_enrolment_gives_10_different_codes_in_Identitys_form()
    {
        var codes = RecoveryCodes.Create().Select(c => c.Reveal()).ToList();

        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.Matches("^[23456789BCDFGHJKMNPQRTVWXY]{5}-[23456789BCDFGHJKMNPQRTVWXY]{5}$", code));
    }

    [Fact]
    public void A_code_is_kept_as_its_32_byte_hash_whatever_its_capitals()
    {
        var hash = RecoveryCodes.Hash(new SensitiveValue("BCDFG-23456"));

        Assert.Equal(RecoveryCodes.HashLength, hash.Length);
        Assert.Equal(hash, RecoveryCodes.Hash(new SensitiveValue("bcdfg-23456")));
        Assert.NotEqual(hash, RecoveryCodes.Hash(new SensitiveValue("BCDFG-23457")));
    }
}
