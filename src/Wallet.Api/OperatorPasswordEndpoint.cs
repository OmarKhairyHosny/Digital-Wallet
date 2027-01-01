using System.Security.Claims;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// An Operator's password, in the Operator area and open to an enrol-only session. With an
/// enrol-only session it sets the first password (stories 33 and 34), without a code; the
/// session stays usable for enrolment next and every other session of the Operator ends. An
/// Operator who has already set a first password and has not enrolled yet is refused with 403.
/// With a full session it changes the password as a Holder does (story 30,
/// <see cref="PasswordEndpoint"/>). The new password breaking the rule of sign-up is the
/// Rejection <see cref="RejectionCode.PasswordInvalid"/>; a wrong current password is
/// <see cref="RejectionCode.CurrentCredentialsInvalid"/>.
/// </summary>
internal static class OperatorPasswordEndpoint
{
    public const string Path = "/operator/password";

    public static async Task<IResult> AnswerAsync(
        PasswordRequest request,
        ClaimsPrincipal user,
        OperatorFirstPassword firstPassword,
        PasswordChange passwordChange,
        CancellationToken cancellationToken)
    {
        if (!user.HasClaim(EnrolOnlyClaim.Type, EnrolOnlyClaim.Yes))
        {
            return await PasswordEndpoint.ChangeAsync(request, user, passwordChange, cancellationToken);
        }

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

