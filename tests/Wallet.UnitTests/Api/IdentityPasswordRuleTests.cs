using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The wallet's Identity checks a password by the same rule as <see cref="Password"/>
/// (decision 11), so a password the rule allows is never refused when the account is stored.
/// </summary>
public sealed class IdentityPasswordRuleTests
{
    [Theory]
    [InlineData("            ")]
    [InlineData("aaaaaaaaaaaa")]
    [InlineData("كلمة مرور طويلة")]
    public async Task A_password_the_rule_allows_passes_Identity(string password)
    {
        Assert.True(Password.IsValid(new SensitiveValue(password)));

        Assert.True(await IdentityAcceptsAsync(password));
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData(null)]
    public async Task A_password_the_rule_refuses_fails_Identity(string? password)
    {
        Assert.False(await IdentityAcceptsAsync(password));
    }

    [Fact]
    public async Task A_password_over_128_characters_fails_Identity()
    {
        Assert.False(await IdentityAcceptsAsync(new string('p', Password.MaximumLength + 1)));
    }

    private static async Task<bool> IdentityAcceptsAsync(string? password)
    {
        await using var app = TestWallet.CreateBuilder().Build();
        using var scope = app.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<UserManager<Account>>();
        var holder = Account.CreateHolder("omar_khairy", "Omar", TimeProvider.System);
        foreach (var validator in accounts.PasswordValidators)
        {
            var result = await validator.ValidateAsync(accounts, holder, password);
            if (!result.Succeeded)
            {
                return false;
            }
        }

        return true;
    }
}
