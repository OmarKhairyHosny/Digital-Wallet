using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Enrolling an authenticator app (BRD 3.1, ADR 0010), open to an enrol-only session. The
/// same two endpoints are in the Holder area and, under <c>/operator</c>, in the Operator
/// area (ADR 0011). An account that has already enrolled is refused with 403: changing the
/// app is a later ticket. So is an Operator who has not yet replaced the one-time password. A wrong code is the Rejection
/// <see cref="RejectionCode.CurrentCredentialsInvalid"/>.
/// </summary>
internal static class AuthenticatorEndpoints
{
    public const string StartPath = "/authenticator";

    public const string ConfirmPath = "/authenticator/confirm";

    public const string OperatorStartPath = "/operator" + StartPath;

    public const string OperatorConfirmPath = "/operator" + ConfirmPath;

    public static async Task<IResult> StartAsync(ClaimsPrincipal user, AuthenticatorEnrolment enrolment, CancellationToken cancellationToken)
    {
        var started = await enrolment.StartAsync(SessionAuthentication.AccountIdOf(user), cancellationToken);
        return started.Outcome switch
        {
            EnrolmentOutcome.Done => Results.Json(new StartAnswer(started.Secret!.Reveal(), started.OtpauthUri!.Reveal())),
            _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden),
        };
    }

    public static async Task<IResult> ConfirmAsync(
        ConfirmRequest request, ClaimsPrincipal user, AuthenticatorEnrolment enrolment, CancellationToken cancellationToken)
    {
        var confirmed = await enrolment.ConfirmAsync(SessionAuthentication.AccountIdOf(user), request.Code, cancellationToken);
        return confirmed.Outcome switch
        {
            // The one place the recovery codes leave the wallet: in this answer, once.
            EnrolmentOutcome.Done => Results.Json(new ConfirmAnswer(confirmed.RecoveryCodes.Select(c => c.Reveal()).ToList())),
            EnrolmentOutcome.WrongCode => Rejection.Answer(RejectionCode.CurrentCredentialsInvalid),
            _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden),
        };
    }
}

/// <summary>The code the authenticator app shows.</summary>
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
