using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Enrolling an authenticator app (BRD 3.1, ADR 0010), open to an enrol-only session, and
/// changing it with a full session (story 30). The same two endpoints are in the Holder area
/// and, under <c>/operator</c>, in the Operator area (ADR 0011). Enrolment takes no fields. An
/// account that has enrolled changes its app: the start takes the current password and
/// exactly one of <c>code</c> or <c>recoveryCode</c>, and the confirmation ends every other
/// session. A start with no request body, or a confirmation with no change started, is
/// refused with 403, as is an Operator who has not yet replaced the one-time password. A
/// wrong password or code is the Rejection <see cref="RejectionCode.CurrentCredentialsInvalid"/>.
/// </summary>
internal static class AuthenticatorEndpoints
{
    public const string StartPath = "/authenticator";

    public const string ConfirmPath = "/authenticator/confirm";

    public const string OperatorStartPath = "/operator" + StartPath;

    public const string OperatorConfirmPath = "/operator" + ConfirmPath;

    public static async Task<IResult> StartAsync(
        StartRequest? request,
        ClaimsPrincipal user,
        AuthenticatorEnrolment enrolment,
        AuthenticatorChange change,
        CancellationToken cancellationToken)
    {
        var accountId = SessionAuthentication.AccountIdOf(user);
        if (request is not null && !IsEnrolOnly(user))
        {
            var changed = await change.StartAsync(
                accountId, request.CurrentPassword, request.Code, request.RecoveryCode, cancellationToken);
            switch (changed.Outcome)
            {
                case AuthenticatorChangeOutcome.Done:
                    return Results.Json(new StartAnswer(changed.Secret!.Reveal(), changed.OtpauthUri!.Reveal()));
                case AuthenticatorChangeOutcome.CurrentCredentialsInvalid:
                    return Rejection.Answer(RejectionCode.CurrentCredentialsInvalid);
                default:
                    // Not enrolled yet: this is enrolment, as before.
                    break;
            }
        }

        var started = await enrolment.StartAsync(accountId, cancellationToken);
        return started.Outcome switch
        {
            EnrolmentOutcome.Done => Results.Json(new StartAnswer(started.Secret!.Reveal(), started.OtpauthUri!.Reveal())),
            _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden),
        };
    }

    public static async Task<IResult> ConfirmAsync(
        ConfirmRequest request,
        ClaimsPrincipal user,
        AuthenticatorEnrolment enrolment,
        AuthenticatorChange change,
        CancellationToken cancellationToken)
    {
        var accountId = SessionAuthentication.AccountIdOf(user);
        if (!IsEnrolOnly(user))
        {
            var changed = await change.ConfirmAsync(accountId, SessionAuthentication.SessionIdOf(user), request.Code, cancellationToken);
            switch (changed.Outcome)
            {
                case AuthenticatorChangeOutcome.Done:
                    // The one place the new recovery codes leave the wallet: in this answer, once.
                    return Results.Json(new ConfirmAnswer(changed.RecoveryCodes.Select(c => c.Reveal()).ToList()));
                case AuthenticatorChangeOutcome.CurrentCredentialsInvalid:
                    return Rejection.Answer(RejectionCode.CurrentCredentialsInvalid);
                default:
                    // No change started: this is enrolment, as before.
                    break;
            }
        }

        var confirmed = await enrolment.ConfirmAsync(accountId, request.Code, cancellationToken);
        return confirmed.Outcome switch
        {
            // The one place the recovery codes leave the wallet: in this answer, once.
            EnrolmentOutcome.Done => Results.Json(new ConfirmAnswer(confirmed.RecoveryCodes.Select(c => c.Reveal()).ToList())),
            EnrolmentOutcome.WrongCode => Rejection.Answer(RejectionCode.CurrentCredentialsInvalid),
            _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden),
        };
    }

    private static bool IsEnrolOnly(ClaimsPrincipal user) => user.HasClaim(EnrolOnlyClaim.Type, EnrolOnlyClaim.Yes);
}

/// <summary>
/// What a full session sends to start a change of app: the current password and one of
/// <see cref="Code"/> and <see cref="RecoveryCode"/>, never both. Enrolment sends no body.
/// </summary>
internal sealed record StartRequest(SensitiveValue? CurrentPassword, SensitiveValue? Code, SensitiveValue? RecoveryCode);

/// <summary>The code the authenticator app shows: the new app's, when changing it.</summary>
internal sealed record ConfirmRequest(SensitiveValue? Code);

/// <summary>The new secret, and the URI an authenticator app reads it from.</summary>
internal sealed record StartAnswer(string Secret, string OtpauthUri);

/// <summary>The recovery codes, given this once.</summary>
internal sealed record ConfirmAnswer(IReadOnlyList<string> RecoveryCodes);

/// <summary>
/// Encrypts authenticator secrets with ASP.NET Core Data Protection (ADR 0010), whose keys
/// <see cref="DataProtectionKeys"/> keeps across restarts.
/// </summary>
internal sealed class AuthenticatorSecretProtector(IDataProtectionProvider provider) : IAuthenticatorSecretProtector
{
    /// <summary>The Data Protection purpose, fixed so a stored secret stays readable.</summary>
    public const string Purpose = "Wallet.Accounts.AuthenticatorSecret";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(SensitiveValue secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return _protector.Protect(secret.Reveal());
    }

    public SensitiveValue Unprotect(string protectedSecret) => new(_protector.Unprotect(protectedSecret));
}
