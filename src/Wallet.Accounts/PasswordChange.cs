using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>How changing a password ended.</summary>
public enum PasswordChangeOutcome
{
    /// <summary>The new password is set and every other session of the account has ended.</summary>
    Done,

    /// <summary>The new password breaks the password rule: nothing changed.</summary>
    PasswordInvalid,

    /// <summary>
    /// The current password or the second factor is wrong or missing, both second factors
    /// were given, or the account is locked: nothing changed but the count of wrong tries.
    /// </summary>
    CurrentCredentialsInvalid,
}

/// <summary>
/// A signed-in Holder or Operator changes their password (story 30, ADR 0010). They give the
/// current password and one second factor, checked by <see cref="CurrentCredentials"/>, and a
/// new password that follows the rule of sign-up (<see cref="Password"/>). The new password is
/// set and every other session of the account ends in the same transaction; the session the
/// request came with stays. An Operator's first password is <see cref="OperatorFirstPassword"/>.
/// </summary>
public sealed class PasswordChange(
    AccountsDbContext context, IPasswordHasher<Account> hasher, CurrentCredentials credentials, SessionStore sessions)
{
    /// <param name="keptSessionId">The session the request came with: the one that stays.</param>
    public async Task<PasswordChangeOutcome> ChangeAsync(
        long accountId,
        long keptSessionId,
        SensitiveValue? currentPassword,
        SensitiveValue? newPassword,
        SensitiveValue? code,
        SensitiveValue? recoveryCode,
        CancellationToken cancellationToken)
    {
        if (!Password.IsValid(newPassword))
        {
            return PasswordChangeOutcome.PasswordInvalid;
        }

        // Hashed before the transaction begins, so the account's row is not held meanwhile.
        var newHash = hasher.HashPassword(null!, newPassword!.Reveal());
        var done = await credentials.ChangeWithAsync(
            accountId,
            currentPassword,
            code,
            recoveryCode,
            async (checkedHash, token) =>
            {
                var changed = await context.Accounts
                    .Where(a => a.Id == accountId
                        && a.PasswordHash == checkedHash
                        && a.RemovedAt == null
                        && !a.MustChangePassword)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.PasswordHash, newHash), token);
                if (changed != 1)
                {
                    return false;
                }

                await sessions.EndAllExceptAsync(accountId, keptSessionId, token);
                return true;
            },
            cancellationToken);
        return done ? PasswordChangeOutcome.Done : PasswordChangeOutcome.CurrentCredentialsInvalid;
    }
}
