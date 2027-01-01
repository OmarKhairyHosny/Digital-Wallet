using System.Security.Claims;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// A person's own sessions (ADR 0010): list the live ones, end one, or end them all, the
/// current one included. The same three endpoints are in the Holder area and, under
/// <c>/operator</c>, in the Operator area (ADR 0011). An enrol-only session is refused with
/// 403, as everywhere in the areas. A session ID that is unknown or belongs to someone else
/// answers 404, the same for both. No answer carries a token or a hash, and every time is
/// in UTC (ADR 0012).
/// </summary>
internal static class SessionsEndpoints
{
    public const string Path = "/sessions";

    public const string OnePath = Path + "/{sessionId:long}";

    public const string OperatorPath = "/operator" + Path;

    public const string OperatorOnePath = "/operator" + OnePath;

    public static async Task<IResult> ListAsync(ClaimsPrincipal user, SessionStore sessions, CancellationToken cancellationToken)
    {
        var current = SessionAuthentication.SessionIdOf(user);
        var live = await sessions.ListLiveAsync(SessionAuthentication.AccountIdOf(user), cancellationToken);
        return Results.Json(live
            .Select(s => new SessionAnswer(s.SessionId, s.StartedAt.ToUniversalTime(), s.LastUsedAt.ToUniversalTime(), s.SessionId == current))
            .ToList());
    }

    public static async Task<IResult> EndAsync(long sessionId, ClaimsPrincipal user, SessionStore sessions, CancellationToken cancellationToken) =>
        await sessions.EndAsync(SessionAuthentication.AccountIdOf(user), sessionId, cancellationToken)
            ? Results.NoContent()
            : Results.Problem(statusCode: StatusCodes.Status404NotFound);

    public static async Task<IResult> EndAllAsync(ClaimsPrincipal user, SessionStore sessions, CancellationToken cancellationToken)
    {
        await sessions.EndAllAsync(SessionAuthentication.AccountIdOf(user), cancellationToken);
        return Results.NoContent();
    }
}

/// <summary>One live session: when it started and was last used, in UTC, and whether the request came with it.</summary>
internal sealed record SessionAnswer(long Id, DateTimeOffset StartedAt, DateTimeOffset LastUsedAt, bool Current);
