using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Identity's EF Core storage for the one account store (ADRs 0011, 0013), connected as the
/// restricted role through <see cref="AccountsDbContext"/>. Identity's way of finding an
/// account by name is the one change: the name is stored once, in lowercase, with no
/// separate normalized copy, and <see cref="UsernameNormalizer"/> gives that same form.
/// </summary>
internal sealed class AccountStore(AccountsDbContext context, IdentityErrorDescriber? describer = null)
    : UserOnlyStore<Account, AccountsDbContext, long>(context, describer)
{
    public override Task<Account?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return Users.FirstOrDefaultAsync(account => account.UserName == normalizedUserName, cancellationToken);
    }
}

/// <summary>ASP.NET Core Identity, set up for the account store (ADR 0010).</summary>
internal static class AccountsIdentity
{
    public static void AddAccountsIdentity(IServiceCollection services)
    {
        // Read when a context is made, so the setting is the one in force at that moment.
        services.AddDbContext<AccountsDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<IConfiguration>()[AccountsDatabase.AppConnectionSetting]));

        services.AddIdentityCore<Account>(options =>
            {
                // Decision 11: 12 to 128 characters and no required character types. These
                // options are not checked: PasswordRuleValidator replaces Identity's validator.
                options.Password.RequiredLength = Password.MinimumLength;
                options.Password.RequiredUniqueChars = 1;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;

                // The Username rule, in the form the name is stored in (BRD 3.1).
                options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyz0123456789_";
                options.User.RequireUniqueEmail = false;
            })
            .AddUserStore<AccountStore>();

        // Identity's own validator refuses a password of only white space, which decision 11
        // allows, so the one rule in Password is the only check.
        services.RemoveAll<IPasswordValidator<Account>>();
        services.AddScoped<IPasswordValidator<Account>, PasswordRuleValidator>();

        services.AddSingleton<ILookupNormalizer, UsernameNormalizer>();
        services.AddScoped<HolderSignUp>();
        services.AddScoped<SessionStore>();
        services.AddScoped<AccountSignIn>();
        services.AddSingleton<IAuthenticatorSecretProtector, AuthenticatorSecretProtector>();
        services.AddScoped<AuthenticatorEnrolment>();
        services.AddScoped<AuthenticatorChange>();
        services.AddScoped<OperatorFirstPassword>();
        services.AddScoped<CurrentCredentials>();
        services.AddScoped<PasswordChange>();
        services.AddScoped<HolderDisplayName>();
    }
}

/// <summary>
/// Identity's password check, made the rule in <see cref="Password"/> (decision 11): 12 to 128
/// characters and no required character types, so a password of only spaces is allowed.
/// </summary>
internal sealed class PasswordRuleValidator : IPasswordValidator<Account>
{
    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user, string? password) =>
        Task.FromResult(Password.IsValid(password is null ? null : new SensitiveValue(password))
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordInvalid",
                Description = $"A password has {Password.MinimumLength} to {Password.MaximumLength} characters.",
            }));
}
