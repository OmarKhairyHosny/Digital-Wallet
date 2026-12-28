using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>
/// A session token is 32 random bytes as text safe in an <c>Authorization: Bearer</c>
/// header, prints as <c>[redacted]</c>, and is kept only as its SHA-256 hash (ADR 0010).
/// </summary>
public sealed class SessionTokenTests
{
    [Fact]
    public void A_token_is_32_bytes_as_base64url_text_without_padding()
    {
        var token = SessionToken.Create().Reveal();

        Assert.Equal(32, Base64Url.DecodeFromChars(token).Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
    }

    [Fact]
    public void Each_token_is_new()
    {
        var tokens = Enumerable.Range(0, 100).Select(_ => SessionToken.Create().Reveal()).ToHashSet();

        Assert.Equal(100, tokens.Count);
    }

    [Fact]
    public void A_token_prints_as_redacted()
    {
        var token = SessionToken.Create();

        Assert.Equal(SensitiveValue.Redacted, token.ToString());
        Assert.Equal(SensitiveValue.Redacted, $"{token}");
    }

    [Fact]
    public void The_hash_is_the_SHA_256_of_the_token_s_text()
    {
        var token = SessionToken.Create();

        var hash = SessionToken.Hash(token);

        Assert.Equal(SessionToken.HashLength, hash.Length);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token.Reveal())), hash);
        Assert.Equal(hash, SessionToken.Hash(new SensitiveValue(token.Reveal())));
    }
}
