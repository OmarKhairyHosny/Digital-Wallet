using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Sign-in (BRD 3.1, ADRs 0010, 0011): a Holder or an Operator gives the name, the password
/// (an Operator's one-time password at the first sign-in) and, once enrolled, one code from
/// the authenticator app or one recovery code, and gets a session token. It is outside both
/// areas, since the person has no session yet. Every refusal is the same 401, whatever its
/// reason.
/// </summary>
internal static class SignInEndpoint
{
    public const string Path = "/sign-in";

    public static async Task<IResult> AnswerAsync(SignInRequest request, AccountSignIn signIn, CancellationToken cancellationToken)
    {
        var result = await signIn.SignInAsync(request.Username, request.Password, request.Code, request.RecoveryCode, cancellationToken);
        if (result.Session is not { } session)
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        }

        // The one place the token leaves the wallet: in this answer, once.
        return Results.Json(new SignInAnswer(session.Token.Reveal(), result.EnrolmentRequired));
    }
}

/// <summary>
/// What a Holder or an Operator sends to sign in. The name matches in any mix of capitals.
/// Someone who has enrolled sends one of <see cref="Code"/> and <see cref="RecoveryCode"/>, never both.
/// </summary>
internal sealed record SignInRequest(string? Username, SensitiveValue? Password, SensitiveValue? Code, SensitiveValue? RecoveryCode);

/// <summary>The session's token, and whether the session can only enrol an authenticator app.</summary>
internal sealed record SignInAnswer(string Token, bool EnrolmentRequired);
