using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// Authenticator codes as ASP.NET Core Identity ships them (ADR 0010): RFC 6238 with
/// HMAC-SHA1, 6 digits every 30 seconds, accepted two steps either side, each once.
/// </summary>
public sealed class AuthenticatorCodeTests
{
    // The RFC 6238 test secret, the ASCII text "12345678901234567890", in Base32.
    private static readonly SensitiveValue RfcSecret = new("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    public void Codes_match_the_RFC_6238_test_values(long unixSeconds, string expected)
    {
        var step = AuthenticatorCode.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

        Assert.Equal(expected, AuthenticatorCode.Compute(RfcSecret, step));
    }

    [Fact]
    public void A_secret_is_20_random_bytes_in_Base32()
    {
        var secret = AuthenticatorCode.CreateSecret().Reveal();

        Assert.Matches("^[A-Z2-7]{32}$", secret);
        Assert.Equal(20, AuthenticatorCode.FromBase32(secret).Length);
        Assert.NotEqual(secret, AuthenticatorCode.CreateSecret().Reveal());
    }

    [Fact]
    public void Base32_reads_back_what_it_wrote()
    {
        byte[] bytes = [0, 1, 2, 250, 251, 252, 253, 254, 255, 77];

        Assert.Equal(bytes, AuthenticatorCode.FromBase32(AuthenticatorCode.ToBase32(bytes)));
    }

    [Theory]
    [InlineData(-2, true)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(-3, false)]
    [InlineData(3, false)]
    public void A_code_is_accepted_two_steps_either_side_and_no_further(int offset, bool accepted)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = AuthenticatorCode.StepAt(now) + offset;
        var code = new SensitiveValue(AuthenticatorCode.Compute(RfcSecret, step));

        Assert.Equal(accepted, AuthenticatorCode.TryMatch(RfcSecret, code, now, lastUsedStep: null, out var matched));
        if (accepted)
        {
            Assert.Equal(step, matched);
        }
    }

    [Fact]
    public void A_code_whose_step_was_used_is_not_accepted_again()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = AuthenticatorCode.StepAt(now);
        var code = new SensitiveValue(AuthenticatorCode.Compute(RfcSecret, step));

        Assert.False(AuthenticatorCode.TryMatch(RfcSecret, code, now, lastUsedStep: step, out _));
        Assert.True(AuthenticatorCode.TryMatch(RfcSecret, code, now, lastUsedStep: step - 1, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void A_code_that_is_not_6_digits_is_not_accepted(string? code)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        Assert.False(AuthenticatorCode.TryMatch(
            RfcSecret, code is null ? null : new SensitiveValue(code), now, lastUsedStep: null, out _));
    }
}
