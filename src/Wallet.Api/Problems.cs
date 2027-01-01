namespace Wallet.Api;

/// <summary>
/// The stable reason codes a Rejection carries in <c>code</c> (ADR 0012). Each is defined
/// here once; an endpoint names one of these, never a string of its own.
/// </summary>
public static class RejectionCode
{
    /// <summary>Sign-up: another account already has this username.</summary>
    public const string UsernameTaken = "username-taken";

    /// <summary>Sign-up: the username does not follow the username rules.</summary>
    public const string UsernameInvalid = "username-invalid";

    /// <summary>Sign-up and changing it: the Display Name does not follow the Display Name rules.</summary>
    public const string DisplayNameInvalid = "display-name-invalid";

    /// <summary>Sign-up, an Operator's first password, or changing it: the password does not follow the password rules.</summary>
    public const string PasswordInvalid = "password-invalid";

    /// <summary>
    /// The password or the authenticator code or recovery code given is wrong, a second factor
    /// is missing or both were given, or the account is locked after too many wrong tries.
    /// </summary>
    public const string CurrentCredentialsInvalid = "current-credentials-invalid";

    /// <summary>Every code above. A code that is not here is not a Rejection.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        UsernameTaken,
        UsernameInvalid,
        DisplayNameInvalid,
        PasswordInvalid,
        CurrentCredentialsInvalid,
    };
}

/// <summary>
/// A Rejection: the request was understood and refused by a rule (ADR 0012). It answers
/// status 422 in problem-details format, with its reason in <c>code</c> and the request's
/// correlation ID in <c>correlationId</c>.
/// </summary>
public static class Rejection
{
    /// <summary>The problem-details field that carries the reason code.</summary>
    public const string CodeField = "code";

    /// <summary>The status every Rejection answers.</summary>
    public const int Status = StatusCodes.Status422UnprocessableEntity;

    /// <summary>The answer to a request Rejected for the reason <paramref name="code"/>.</summary>
    /// <param name="code">One of the <see cref="RejectionCode"/> values.</param>
    public static IResult Answer(string code)
    {
        if (!RejectionCode.All.Contains(code))
        {
            throw new ArgumentException($"'{code}' is not a RejectionCode.", nameof(code));
        }

        return Results.Problem(
            statusCode: Status,
            extensions: new Dictionary<string, object?> { [CodeField] = code });
    }
}

/// <summary>
/// One shape for every error answer (ADRs 0012, 0017): problem-details format carrying the
/// request's correlation ID in <c>correlationId</c>. Only a Rejection carries a <c>code</c>;
/// every other error, such as a Failure, a 401 or a 403, never does. An unexpected error
/// answers 500 as a Failure that reveals nothing about it.
/// </summary>
internal static class Problems
{
    /// <summary>The problem-details field that carries the correlation ID.</summary>
    public const string CorrelationIdField = "correlationId";

    public static void AddProblems(IServiceCollection services) =>
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            problem.Extensions[CorrelationIdField] = RequestLogging.CorrelationIdOf(context.HttpContext);

            // A Failure reveals nothing of why: that stays on the server, in the log.
            if (problem.Status >= StatusCodes.Status500InternalServerError)
            {
                problem.Detail = null;
            }

            if (problem.Status != Rejection.Status)
            {
                problem.Extensions.Remove(Rejection.CodeField);
            }
        });

    /// <summary>
    /// An unexpected error answers 500 as a Failure, and an error status with no body of its
    /// own (such as a 401 or 403 from the areas) gets one in problem-details format.
    /// </summary>
    public static void UseProblems(WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
    }
}
