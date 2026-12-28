using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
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
                // Decision 11: 12 to 128 characters and no required character types. Password
                // checks the upper limit, which Identity has none of.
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

        services.AddSingleton<ILookupNormalizer, UsernameNormalizer>();
        services.AddScoped<HolderSignUp>();
    }
}
