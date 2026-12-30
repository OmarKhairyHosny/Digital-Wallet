using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// The signed-in Holder's own profile, in the Holder area (ADR 0011): the Username and the
/// Display Name. An enrol-only session is refused, as everywhere in the area.
/// </summary>
internal static class ProfileEndpoint
{
    public const string Path = "/profile";

    public static async Task<IResult> AnswerAsync(ClaimsPrincipal user, AccountsDbContext accounts, CancellationToken cancellationToken)
    {
        var accountId = SessionAuthentication.AccountIdOf(user);
        var profile = await accounts.Accounts
            .AsNoTracking()
            .Where(a => a.Id == accountId)
            .Select(a => new ProfileAnswer(a.UserName!, a.DisplayName!))
            .SingleAsync(cancellationToken);
        return Results.Json(profile);
    }
}

/// <summary>The Holder's Username, as stored in lowercase, and Display Name.</summary>
internal sealed record ProfileAnswer(string Username, string DisplayName);
