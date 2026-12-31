using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// Finds the session of every request (ADR 0010): the token comes in
/// <c>Authorization: Bearer</c>, and <see cref="SessionStore"/> looks it up in the database.
/// A request with no such header has no session. A token that is unknown, malformed or
/// expired is refused, which the areas answer with 401. The token is never logged.
/// </summary>
internal sealed class SessionAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";

    /// <summary>The claim that carries the session's ID.</summary>
    public const string SessionIdClaim = "session_id";

    private const string BearerPrefix = "Bearer ";

    /// <summary>The account ID of the signed-in user, from the claim this scheme puts on it.</summary>
    public static long AccountIdOf(ClaimsPrincipal user) =>
        long.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The ID of the session the request came with, from the claim this scheme puts on it.</summary>
    public static long SessionIdOf(ClaimsPrincipal user) =>
        long.Parse(user.FindFirstValue(SessionIdClaim)!, NumberStyles.None, CultureInfo.InvariantCulture);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(header))
        {
            return AuthenticateResult.NoResult();
        }

        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
            || header.Length == BearerPrefix.Length)
        {
            return AuthenticateResult.Fail("The Authorization header carries no bearer token.");
        }

        // The store is reached only when a token came, so a request without one needs no database.
        var store = Context.RequestServices.GetRequiredService<SessionStore>();
        var owner = await store.FindAsync(new SensitiveValue(header[BearerPrefix.Length..].Trim()), Context.RequestAborted);
        if (owner is null)
        {
            return AuthenticateResult.Fail("The token names no live session.");
        }

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, owner.AccountId.ToString(CultureInfo.InvariantCulture)),
            new(SessionIdClaim, owner.SessionId.ToString(CultureInfo.InvariantCulture)),
            new(AccountKindClaim.Type, owner.Kind switch
            {
                AccountKind.Holder => AccountKindClaim.Holder,
                AccountKind.Operator => AccountKindClaim.Operator,
                _ => throw new InvalidOperationException($"A session of an account of kind {owner.Kind}."),
            }),
        ];
        if (owner.EnrolOnly)
        {
            claims.Add(new Claim(EnrolOnlyClaim.Type, EnrolOnlyClaim.Yes));
        }

        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(user, SchemeName));
    }
}
