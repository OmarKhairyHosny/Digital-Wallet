using System.Security.Claims;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// An Operator's first password (stories 33 and 34), in the Operator area and open to an
/// enrol-only session, which stays usable for enrolment next; every other session of the
/// Operator ends. The new password breaking the
/// rule of sign-up is the Rejection <see cref="RejectionCode.PasswordInvalid"/>; a wrong
/// current password is <see cref="RejectionCode.CurrentCredentialsInvalid"/>. An Operator who
/// has already set a password is refused with 403: changing it later is another ticket.
/// </summary>
internal static class OperatorPasswordEndpoint
{
    public const string Path = "/operator/password";

    public static async Task<IResult> AnswerAsync(
        OperatorPasswordRequest request, ClaimsPrincipal user, OperatorFirstPassword firstPassword, CancellationToken cancellationToken)
    {
        var outcome = await firstPassword.SetAsync(
            SessionAuthentication.AccountIdOf(user),
            SessionAuthentication.SessionIdOf(user),
            request.CurrentPassword, request.NewPassword, cancellationToken);
        return outcome switch
        {
            FirstPasswordOutcome.Done => Results.NoContent(),
            FirstPasswordOutcome.PasswordInvalid => Rejection.Answer(RejectionCode.PasswordInvalid),
            FirstPasswordOutcome.WrongCurrentPassword => Rejection.Answer(RejectionCode.CurrentCredentialsInvalid),
            _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden),
        };
    }
}

/// <summary>The one-time password, and the password the Operator picks.</summary>
internal sealed record OperatorPasswordRequest(SensitiveValue? CurrentPassword, SensitiveValue? NewPassword);
