using System.Security.Claims;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// A Holder changes their password (story 30), in the Holder area (ADR 0011) and not open to
/// an enrol-only session. An Operator's full session does the same through
/// <see cref="OperatorPasswordEndpoint"/>. The request takes the current password, the new
/// one and exactly one of <c>code</c> or <c>recoveryCode</c>; every other session of the
/// account ends and the current one stays. A new password that breaks the rule is the
/// Rejection <see cref="RejectionCode.PasswordInvalid"/>; wrong or missing current credentials,
/// or a locked account, are <see cref="RejectionCode.CurrentCredentialsInvalid"/>.
/// </summary>
internal static class PasswordEndpoint
{
    public const string Path = "/password";

    public static Task<IResult> AnswerAsync(
        PasswordRequest request, ClaimsPrincipal user, PasswordChange passwordChange, CancellationToken cancellationToken) =>
        ChangeAsync(request, user, passwordChange, cancellationToken);

    /// <summary>The change itself, for a Holder's or an Operator's full session.</summary>
    public static async Task<IResult> ChangeAsync(
        PasswordRequest request, ClaimsPrincipal user, PasswordChange passwordChange, CancellationToken cancellationToken)
    {
        var outcome = await passwordChange.ChangeAsync(
            SessionAuthentication.AccountIdOf(user),
            SessionAuthentication.SessionIdOf(user),
            request.CurrentPassword,
            request.NewPassword,
            request.Code,
            request.RecoveryCode,
            cancellationToken);
        return outcome switch
        {
            PasswordChangeOutcome.Done => Results.NoContent(),
            PasswordChangeOutcome.PasswordInvalid => Rejection.Answer(RejectionCode.PasswordInvalid),
            _ => Rejection.Answer(RejectionCode.CurrentCredentialsInvalid),
        };
    }
}

/// <summary>
/// What a Holder or an Operator sends to change the password: the current password, the new
/// one, and one of <see cref="Code"/> and <see cref="RecoveryCode"/>, never both. An Operator's
/// first password, with an enrol-only session, sends no code.
/// </summary>
internal sealed record PasswordRequest(
    SensitiveValue? CurrentPassword, SensitiveValue? NewPassword, SensitiveValue? Code, SensitiveValue? RecoveryCode);
