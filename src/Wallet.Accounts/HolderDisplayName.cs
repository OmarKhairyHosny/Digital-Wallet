using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// A Holder changes their Display Name, at any time (BRD 3.1). The rule is the one sign-up
/// uses, in <see cref="DisplayName"/>; a name that breaks it changes nothing. Only the
/// Holder named changes, and only a Holder: an Operator has no Display Name. The Username
/// never changes.
/// </summary>
public sealed class HolderDisplayName(AccountsDbContext context)
{
    /// <summary>
    /// Changes the Display Name of the Holder <paramref name="accountId"/> to
    /// <paramref name="displayName"/>.
    /// </summary>
    /// <returns>False when the name breaks the rule; nothing changed then.</returns>
    /// <exception cref="InvalidOperationException">No Holder has that ID.</exception>
    public async Task<bool> ChangeAsync(long accountId, string? displayName, CancellationToken cancellationToken)
    {
        if (!DisplayName.IsValid(displayName))
        {
            return false;
        }

        var changed = await context.Accounts
            .Where(a => a.Id == accountId && a.Kind == AccountKind.Holder)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.DisplayName, displayName), cancellationToken);
        if (changed != 1)
        {
            throw new InvalidOperationException($"No Holder has the ID {accountId}.");
        }

        return true;
    }
}
