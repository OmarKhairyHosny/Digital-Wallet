using System.Security.Claims;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// The signed-in Holder changes their Display Name, in the Holder area (ADR 0011). It takes
/// no ID: whose name changes comes from the session. A name that breaks the rule is Rejected
/// with <see cref="RejectionCode.DisplayNameInvalid"/> and changes nothing.
/// </summary>
internal static class DisplayNameEndpoint
{
    public const string Path = "/profile/display-name";

    public static async Task<IResult> AnswerAsync(
        DisplayNameRequest request,
        ClaimsPrincipal user,
        HolderDisplayName displayNames,
        AccountsDbContext accounts,
        CancellationToken cancellationToken)
    {
        var accountId = SessionAuthentication.AccountIdOf(user);
        if (!await displayNames.ChangeAsync(accountId, request.DisplayName, cancellationToken))
        {
            return Rejection.Answer(RejectionCode.DisplayNameInvalid);
        }

        return await ProfileEndpoint.AnswerAsync(user, accounts, cancellationToken);
    }
}

/// <summary>What a Holder sends to change their Display Name. A missing name breaks the rule.</summary>
internal sealed record DisplayNameRequest(string? DisplayName);
