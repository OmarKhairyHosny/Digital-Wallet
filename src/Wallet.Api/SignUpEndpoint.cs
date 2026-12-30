using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Sign-up (BRD 3.1, ADR 0011): a person becomes a Holder. It is outside both areas, since
/// the person has no session yet, and it gives none.
/// </summary>
internal static class SignUpEndpoint
{
    public const string Path = "/sign-up";

    public static async Task<IResult> AnswerAsync(SignUpRequest request, HolderSignUp signUp)
    {
        var result = await signUp.SignUpAsync(request.Username, request.DisplayName, request.Password);
        if (result.Holder is { } holder)
        {
            return Results.Json(
                new SignUpAnswer(holder.UserName!, holder.DisplayName!),
                statusCode: StatusCodes.Status201Created);
        }

        return Rejection.Answer(result.Rejection switch
        {
            SignUpRejection.UsernameInvalid => RejectionCode.UsernameInvalid,
            SignUpRejection.DisplayNameInvalid => RejectionCode.DisplayNameInvalid,
            SignUpRejection.PasswordInvalid => RejectionCode.PasswordInvalid,
            SignUpRejection.UsernameTaken => RejectionCode.UsernameTaken,
            _ => throw new InvalidOperationException($"A sign-up came to nothing: {result}."),
        });
    }
}

/// <summary>What a person sends to sign up. A missing field breaks its rule.</summary>
internal sealed record SignUpRequest(string? Username, string? DisplayName, SensitiveValue? Password);

/// <summary>The new Holder: the Username as stored, in lowercase, and the Display Name.</summary>
internal sealed record SignUpAnswer(string Username, string DisplayName);
