using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Wallet.Accounts;

/// <summary>
/// Creates and removes Operators, for the <c>Wallet.Admin</c> commands: there is no Operator
/// sign-up (stories 32, 35 and 36). Each runs in one transaction and locks the account row
/// it changes, so it either changes everything it says or nothing. Every time comes from the
/// app's clock (ADR 0014).
/// </summary>
public sealed class OperatorAccounts(AccountsDbContext context, TimeProvider clock)
{
    /// <summary>
    /// Creates an Operator with a one-time password. For an Operator who has not finished
    /// the first sign-in, gives a new one-time password instead: the old one stops matching
    /// and the Operator's sessions end. Any other account with the name is refused.
    /// </summary>
    public async Task<OperatorCreation> CreateAsync(string name, CancellationToken cancellationToken)
    {
        if (!Username.TryNormalize(name, out var normalized))
        {
            return OperatorCreation.Refused(NameRule(name));
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var account = await LockAsync(normalized, cancellationToken);

        var replaced = account is not null;
        if (account is null)
        {
            account = Account.CreateOperator(normalized, clock);
            context.Accounts.Add(account);
        }
        else if (account.Kind != AccountKind.Operator)
        {
            return OperatorCreation.Refused($"The name {normalized} is a Holder's Username.");
        }
        else if (account.IsRemoved)
        {
            return OperatorCreation.Refused($"The name {normalized} belongs to a removed Operator and stays taken.");
        }
        else if (!account.IsOperatorBeforeFirstSignIn)
        {
            return OperatorCreation.Refused(
                $"The Operator {normalized} has finished the first sign-in, so no one-time password is given.");
        }

        var password = OneTimePassword.Create();
        var expiresAt = clock.GetUtcNow() + OneTimePassword.Validity;
        account.SetOneTimePassword(OneTimePassword.Hash(account, password), expiresAt);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (
            error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another writer took the name between the look-up above and this insert.
            return OperatorCreation.Refused($"The name {normalized} is taken.");
        }

        var sessionsEnded = replaced ? await EndSessionsAsync(account.Id, cancellationToken) : 0;
        await transaction.CommitAsync(cancellationToken);

        return new OperatorCreation(normalized, password, expiresAt, replaced, sessionsEnded, null);
    }

    /// <summary>
    /// Ends all the Operator's sessions and marks the account as removed, so it can never
    /// sign in again. The row stays, so Operator Actions can still name it, and so does its name.
    /// </summary>
    public async Task<OperatorRemoval> RemoveAsync(string name, CancellationToken cancellationToken)
    {
        if (!Username.TryNormalize(name, out var normalized))
        {
            return OperatorRemoval.Refused(NameRule(name));
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var account = await LockAsync(normalized, cancellationToken);
        if (account is null)
        {
            return OperatorRemoval.Refused($"There is no Operator named {normalized}.");
        }

        if (account.Kind != AccountKind.Operator)
        {
            return OperatorRemoval.Refused($"The name {normalized} is a Holder's Username, not an Operator's.");
        }

        if (account.IsRemoved)
        {
            return OperatorRemoval.Refused($"The Operator {normalized} has already been removed.");
        }

        // Marked first, then the sessions end: a session being started at the same moment
        // waits for this row, then sees it removed (the database refuses it).
        account.MarkRemoved(clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken);
        var sessionsEnded = await EndSessionsAsync(account.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new OperatorRemoval(normalized, sessionsEnded, null);
    }

    private static string NameRule(string name) =>
        $"\"{name}\" is not a valid name: it has {Username.MinimumLength} to {Username.MaximumLength} characters, each a letter a to z, a digit or an underscore.";

    // The name is a parameter of the interpolated FromSql, never part of the statement text.
    private Task<Account?> LockAsync(string normalized, CancellationToken cancellationToken) =>
        context.Accounts
            .FromSql($"SELECT * FROM account WHERE user_name = {normalized} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private Task<int> EndSessionsAsync(long accountId, CancellationToken cancellationToken) =>
        context.Sessions
            .Where(s => s.AccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken);
}
